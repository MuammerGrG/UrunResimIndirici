using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace UrunMotor;

/// <summary>
/// KVKK önlemleri: firma arşivlerinde saklama süresi (varsayılan 15 gün, en fazla 180), süre dolunca kişisel verilerin
/// GERİ DÖNÜŞSÜZ, seçici imhası, imha kaydı ve anonim kopya.
///
/// Kapsam: YALNIZCA uygulamanın kendi firma arşivi klasörleri (Ayarlar → Firmalar\&lt;Firma&gt;\). Müşteri
/// bilgisayarındaki canlı POS veritabanına, teslim klasörüne, ortak resim kütüphanesine ve başka hiçbir yere dokunulmaz.
/// Her silme <see cref="Temizlik.Imha"/> üzerinden geçer (arşiv kökü dışına çıkamaz).
///
/// İmha yöntemi:
///  - SQL dökümü: saklanan tablolar dışındaki tabloların INSERT'leri atılır (CREATE yapısı kalır), saklanan
///    tablolardaki kişisel sütunlar (personel adları) boşaltılır.
///  - SQLite (Pro): PRAGMA secure_delete=ON, saklanmayan tablolarda DELETE, VACUUM, integrity_check; -wal/-shm ve yedekler silinir.
///  - Ardından şifreli asıllar kripto-imha edilir: önce anahtar dosyası, sonra .enc dosyaları.
///  - Firma klasörü tarafsız bir koda çevrilir: firma-&lt;kısa özet&gt;. Kalan dosyalar tarafsız adlar alır (menu-1.sql …).
/// </summary>
public static class Kvkk
{
    public const int VarsayilanGun = 15, EnFazlaGun = 180;
    public const string OnayKelimesi = "IMHA";

    public static int GunSiniri(int gun) => gun <= 0 ? VarsayilanGun : Math.Min(gun, EnFazlaGun);

    // =====================================================================================================
    //  SAKLANACAK TABLOLAR (izin listesi). Burada OLMAYAN her tablonun verisi imha edilir (bilinmeyenler dahil).
    //  Saklananlar: kategoriler, ürünler, fiyatlar, porsiyonlar, opsiyonlar, ürün resimleri, hızlı satış butonları
    //  ve ödeme yöntemi tanımları (tbl_odemetipi / payment_methods: Nakit, Kredi Kartı, yemek kartları ve hangilerinin
    //  açık olduğu). Ödeme yöntemleri kişisel veri değil, işletmenin POS yapılandırmasıdır; kişi / kimlik taşımaz.
    //  Ödeme İŞLEMLERİ (payments, adisyon, kasa) kişisel/ticari geçmiş olduğundan imha edilir.
    //  İmha edilenler (fikstürlerden ve Sql.cs / Satis.cs / Pro.cs'ten):
    //    MySQL  : tbl_ayar (dükkân adı, telefon, adres), tbl_eleman (personel)
    //             ve dökümdeki diğer her tablo (müşteri, sipariş, adisyon, kasa … gerçek dökümlerde bulunanlar).
    //    SQLite : settings (dükkân bilgisi, ayarlar), users (kullanıcı adı + PIN), members / member_adresleri (müşteri,
    //             adres), orders / order_items / payments (sipariş geçmişi), firmalar (e-fatura firmaları), shifts,
    //             sms_history, printers / yazici_eslesme, silinen_kayitlar ve diğer her tablo.
    // =====================================================================================================

    /// <summary>MySQL dökümleri (SiparişMatik .sql ve Satış .sql): saklanan tablo → boşaltılacak kişisel sütunlar.</summary>
    public static readonly Dictionary<string, string[]> SqlSaklanan = new(StringComparer.OrdinalIgnoreCase)
    {
        // Kategoriler. Satış dökümünde kaydı ekleyen / silen personelin adı tutulur → boşaltılır.
        ["tbl_urunkategori"] = new[] { "kategoripersonel", "kategorisilpersonel" },
        // Ürünler (ad, fiyat, resim, barkod). Satış dökümündeki personel adları boşaltılır.
        ["tbl_urun"] = new[] { "urunpersonel", "urunsilpersonel" },
        // Kategori opsiyon / porsiyon tanımları
        ["tbl_urunkategoricarpan"] = Array.Empty<string>(),
        // Ürün porsiyonları / opsiyonları ve fiyat farkları
        ["tbl_uruncarpan"] = Array.Empty<string>(),
        // Hızlı satış butonları (Satış programı) ve butonlardaki ürünler
        ["tbl_hizlikategori"] = new[] { "hizlikategoripersonel", "hizlikategorisilpersonel" },
        ["tbl_hizlikategoriurun"] = new[] { "hizliurunpersonel", "hizliurunsilpersonel" },
        // Ödeme yöntemi tanımları (kod, ad, seçili mi, sıra): işletme yapılandırması, kişisel veri değil
        ["tbl_odemetipi"] = Array.Empty<string>(),
    };

    /// <summary>SiparişMatik Pro (SQLite): saklanan tablolar. Bu tablolarda da kişi adı taşıyan sütun çıkarsa boşaltılır.</summary>
    public static readonly HashSet<string> SqliteSaklanan = new(StringComparer.OrdinalIgnoreCase)
    {
        "categories",          // kategoriler (printer_id / printer_ids imha edilen yazıcılara bağlıdır → boşaltılır)
        "products",            // ürünler, fiyat, porsiyonlar (variants JSON), resim yolu (Windows kullanıcı adı maskelenir)
        "detaylar",            // opsiyon tanımları (Soğanlı, Soğansız …)
        "urun_detaylar",       // ürün ↔ opsiyon bağları
        "kategori_detaylar",   // kategori ↔ opsiyon bağları
        "payment_methods",     // ödeme yöntemi tanımları (ad, açık mı): işletme yapılandırması, kişisel veri değil
    };

    /// <summary>Saklanan tablolarda bile kişi adı / kimlik taşıyan sütun adları.</summary>
    static readonly Regex KisiSutunu = new(@"personel|kullanici|eleman|musteri|garson|kurye|created_by|updated_by|user_?name|operator",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static bool SqlSaklanirMi(string tablo) => SqlSaklanan.ContainsKey(tablo);

    // =====================================================================================================
    //  imha kaydı
    // =====================================================================================================
    static string _kayitYolu;
    /// <summary>Yedek modda yalnızca-ekleme "imha_kaydi" dosyası (VERI_KLASORU ya da %LOCALAPPDATA%\UrunResimIndirici).</summary>
    public static string KayitYolu
    {
        get
        {
            if (_kayitYolu != null) return _kayitYolu;
            var k = Environment.GetEnvironmentVariable("VERI_KLASORU");
            if (string.IsNullOrWhiteSpace(k))
            {
                var yerel = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                if (string.IsNullOrEmpty(yerel)) yerel = Path.GetTempPath();
                k = Path.Combine(yerel, "UrunResimIndirici");
            }
            return _kayitYolu = Path.Combine(k, "imha_kaydi.txt");
        }
        set => _kayitYolu = value;
    }

    public sealed record ImhaRaporu(DateTime Tarih, string FirmaKodu, List<string> Dosyalar, List<(string tablo, int satir)> Tablolar,
        string Yontem, string YeniKlasor);

    static readonly object KayitKilit = new();

    /// <summary>
    /// Kayda bir satır ekler. Kişisel veri içermez: firma adı yerine kod, dosya adları tarafsız.
    /// Veritabanı açıksa yalnızca-ekleme "imha_kaydi" tablosuna (UPDATE / DELETE tetikleyiciyle reddedilir), değilse
    /// (ya da yazılamazsa) imha_kaydi.txt dosyasına; dosyadakiler veritabanı açılınca oraya taşınır.
    /// </summary>
    public static void KayitEkle(ImhaRaporu r)
    {
        var o = new JsonObject
        {
            ["tarih"] = r.Tarih.ToString("yyyy-MM-dd HH:mm:ss", Py.CI),
            ["firma"] = r.FirmaKodu,
            ["dosyalar"] = new JsonArray(r.Dosyalar.Select(x => (JsonNode)x).ToArray()),
            ["tablolar"] = new JsonArray(r.Tablolar.Select(x => (JsonNode)new JsonObject { ["tablo"] = x.tablo, ["satir"] = x.satir }).ToArray()),
            ["yontem"] = r.Yontem,
        };
        var depo = Depo.Etkin;
        try { depo.ImhaEkle(o); }
        catch (Exception e) when (depo != Depo.Dosya)
        {
            Gunluk.Yaz($"Uyarı: imha kaydı veritabanına yazılamadı ({e.GetType().Name}); dosyaya yazıldı.");
            DosyayaEkle(o);
        }
    }

    /// <summary>Taşınmış (veritabanına aktarılmış) imha satırlarının kalıcı yedeği.</summary>
    public static string TasinanYolu => Path.Combine(Path.GetDirectoryName(KayitYolu) ?? ".", "imha_kaydi.tasindi.txt");

    internal static void DosyayaEkle(JsonObject o)
    {
        lock (KayitKilit)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(KayitYolu));
            using var f = new FileStream(KayitYolu, FileMode.Append, FileAccess.Write, FileShare.Read);
            var b = Encoding.UTF8.GetBytes(o.ToJsonString(Program.Js) + "\n");
            f.Write(b, 0, b.Length);
        }
    }

    /// <summary>Dosyadaki satırlar (önce veritabanına taşınmış yedek, sonra bekleyenler).</summary>
    internal static List<JsonObject> DosyadanOku(bool tasinanlarDahil = true)
    {
        var l = new List<JsonObject>();
        foreach (var yol in tasinanlarDahil ? new[] { TasinanYolu, KayitYolu } : new[] { KayitYolu })
            try
            {
                if (!File.Exists(yol)) continue;
                foreach (var s in File.ReadAllLines(yol, Encoding.UTF8))
                    try { if (JsonNode.Parse(s) is JsonObject o) l.Add(o); } catch { }
            }
            catch { }
        return l;
    }

    public static List<JsonObject> KayitOku()
    {
        try { return Depo.Etkin.ImhaOku(); }
        catch (Exception e) when (Depo.Etkin != Depo.Dosya)
        {
            Gunluk.Yaz($"Uyarı: imha kaydı veritabanından okunamadı ({e.GetType().Name}); dosyadaki gösteriliyor.");
            return DosyadanOku();
        }
    }

    // =====================================================================================================
    //  arşiv kökü ve firma klasörleri
    // =====================================================================================================
    /// <summary>Firmalar kökü güvenli mi? Sürücü kökü, kullanıcı / sistem klasörleri, Pro veri klasörü ya da kütüphane olamaz.</summary>
    public static void KokDenetle(string firmalar, string kutuphane = null)
    {
        if (string.IsNullOrWhiteSpace(firmalar)) throw new HataMesaji("Firmalar klasörü seçilmemiş.");
        var tam = Path.GetFullPath(firmalar).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (tam.Length == 0 || string.Equals(Path.GetPathRoot(tam)?.TrimEnd(Path.DirectorySeparatorChar), tam, StringComparison.OrdinalIgnoreCase))
            throw new HataMesaji("Firmalar klasörü bir sürücü kökü olamaz.");
        foreach (var o in new[]
                 {
                     Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.Desktop,
                     Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData, Environment.SpecialFolder.MyMusic,
                     Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86,
                     Environment.SpecialFolder.Windows, Environment.SpecialFolder.CommonApplicationData,
                 })
        {
            var k = Environment.GetFolderPath(o);
            if (!string.IsNullOrEmpty(k) && string.Equals(Path.GetFullPath(k).TrimEnd(Path.DirectorySeparatorChar), tam, StringComparison.OrdinalIgnoreCase))
                throw new HataMesaji("Firmalar klasörü bir kullanıcı / sistem klasörü olamaz; ona ait bir alt klasör seç.");
        }
        if (tam.ToLowerInvariant().Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar).Contains("siparismatik-pro"))
            throw new HataMesaji("Firmalar klasörü SiparişMatik Pro'nun veri klasörü olamaz.");
        if (!string.IsNullOrWhiteSpace(kutuphane) && (Temizlik.AltindaMi(tam, kutuphane) || Temizlik.AltindaMi(kutuphane, tam)))
            throw new HataMesaji("Firmalar klasörü resim kütüphanesiyle iç içe olamaz.");
    }

    static readonly string[] SqlUz = { ".sql" };
    static readonly string[] DbUz = { ".db", ".sqlite", ".sqlite3", ".db3" };
    static readonly string[] ResimUz = { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp" };
    static readonly string[] YanEk = { "-wal", "-shm", "-journal" };
    static readonly Regex TarafsizAd = new(@"^firma-[0-9a-f]{8}$", RegexOptions.CultureInvariant);

    static bool YedekMi(string ad) => ad.Contains(".yedek", StringComparison.OrdinalIgnoreCase);
    static bool YanMi(string ad) => YanEk.Any(e => ad.EndsWith(e, StringComparison.OrdinalIgnoreCase));
    static string Uz(string ad) => Path.GetExtension(ad).ToLowerInvariant();

    /// <summary>Bu klasör uygulamanın bir firma arşivi mi? (anahtar / meta dosyası ya da üst düzeyde .sql/.db/.enc).</summary>
    public static bool ArsivKlasoruMu(string klasor)
    {
        var ad = Path.GetFileName(klasor);
        if (ad.StartsWith('.') || Temizlik.Korunan(klasor)) return false;
        if (File.Exists(Path.Combine(klasor, Arsiv.AnahtarDosyasi)) || File.Exists(Path.Combine(klasor, Arsiv.MetaDosyasi))
            || File.Exists(Path.Combine(klasor, Arsiv.ImhaIsareti))) return true;
        try
        {
            return Directory.EnumerateFiles(klasor).Select(Path.GetFileName).Any(f =>
                !f.StartsWith('.') && (SqlUz.Contains(Uz(f)) || DbUz.Contains(Uz(f)) || Uz(f) == Arsiv.Uzanti || YedekMi(f)));
        }
        catch { return false; }
    }

    public sealed record FirmaDurum(string Klasor, string Ad, bool ImhaEdildi, DateTime SonIs, int KalanGun, int Sifreli, int Duz);

    public static List<FirmaDurum> Durum(string firmalar, int gun, DateTime simdi)
    {
        var l = new List<FirmaDurum>();
        if (string.IsNullOrWhiteSpace(firmalar) || !Directory.Exists(firmalar)) return l;
        gun = GunSiniri(gun);
        foreach (var k in Directory.GetDirectories(firmalar).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            if (!ArsivKlasoruMu(k)) continue;
            var imha = File.Exists(Path.Combine(k, Arsiv.ImhaIsareti));
            var son = Arsiv.SonIs(k);
            int sifreli = 0, duz = 0;
            foreach (var f in Directory.EnumerateFiles(k).Select(Path.GetFileName))
            {
                if (f.StartsWith('.')) continue;
                if (Uz(f) == Arsiv.Uzanti) sifreli++;
                else if (SqlUz.Contains(Uz(f)) || DbUz.Contains(Uz(f)) || YedekMi(f)) duz++;
            }
            var kalan = (int)Math.Ceiling((son.AddDays(gun) - simdi).TotalDays);
            l.Add(new FirmaDurum(k, Path.GetFileName(k), imha, son, imha ? 0 : Math.Max(0, kalan), sifreli, imha ? 0 : duz));
        }
        return l;
    }

    /// <summary>Saklama süresi dolmuş (son işten bu yana &gt; gün) ve henüz imha edilmemiş firma klasörleri.</summary>
    public static List<string> SuresiDolanlar(string firmalar, int gun, DateTime simdi) =>
        Durum(firmalar, gun, simdi).Where(d => !d.ImhaEdildi && d.SonIs.AddDays(GunSiniri(gun)) <= simdi).Select(d => d.Klasor).ToList();

    /// <summary>Önceki sürümlerin firma klasörüne DÜZ yazdığı SQL / Pro veritabanı / yedekleri şifreler (asıl düz dosya silinir).</summary>
    public static int EskiDuzleriSifrele(string firmalar, Action<string> log)
    {
        int n = 0;
        foreach (var d in Durum(firmalar, EnFazlaGun, DateTime.Now))
        {
            if (d.ImhaEdildi || d.Duz == 0) continue;
            var son = Arsiv.SonIs(d.Klasor);   // saklama süresi eski işin tarihinden sayılmaya devam etsin
            foreach (var f in Directory.GetFiles(d.Klasor))
            {
                var ad = Path.GetFileName(f);
                if (ad.StartsWith('.') || YanMi(ad) || Temizlik.ArsivdeKorunan(f)) continue;
                if (!(SqlUz.Contains(Uz(ad)) || DbUz.Contains(Uz(ad)) || YedekMi(ad))) continue;
                if (DbUz.Contains(Uz(ad)) && YanEk.Take(2).Any(e => File.Exists(f + e)))
                {
                    log($"  ! {d.Ad}: veritabanı açık görünüyor (-wal/-shm var), şifrelenmedi.");
                    continue;
                }
                try
                {
                    Arsiv.Sakla(d.Klasor, f);
                    Temizlik.Imha(f, Temizlik.ImhaYontemi.Kalici, firmalar);
                    n++;
                }
                catch (Exception e) { log($"  ! {d.Ad}: bir dosya şifrelenemedi ({e.GetType().Name})."); }
            }
            Arsiv.MetaGuncelle(d.Klasor, son);
        }
        return n;
    }

    // =====================================================================================================
    //  firma imhası
    // =====================================================================================================
    public static string YeniKod(string firmalar)
    {
        while (true)
        {
            var kod = "firma-" + Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant();
            if (!Directory.Exists(Path.Combine(firmalar, kod))) return kod;
        }
    }

    /// <summary>
    /// Bir firma arşivinin kişisel verilerini geri dönüşsüz imha eder; tarafsız kodlu yeni klasör yolunu ve raporu döner.
    /// <paramref name="yontem"/> kayıtta görünür ("otomatik (15 gün)", "elle" …).
    /// </summary>
    public static ImhaRaporu FirmaImha(string firmaKlasor, string firmalar, string yontem, Action<string> log = null)
    {
        log ??= _ => { };
        KokDenetle(firmalar);
        firmaKlasor = Path.GetFullPath(firmaKlasor).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var kok = Path.GetFullPath(firmalar).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (!string.Equals(Path.GetDirectoryName(firmaKlasor), kok, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new HataMesaji("Yalnızca Firmalar klasörünün doğrudan altındaki firma arşivleri imha edilebilir.");
        if (!Directory.Exists(firmaKlasor) || !ArsivKlasoruMu(firmaKlasor)) throw new HataMesaji("Firma arşivi bulunamadı.");
        if (File.Exists(Path.Combine(firmaKlasor, Arsiv.ImhaIsareti))) throw new HataMesaji("Bu firmanın kişisel verileri zaten imha edilmiş.");
        // Canlı POS veritabanı (ayarlarda seçili Pro db) bu klasördeyse hiçbir şey yapılmaz: klasörün adı bile değişmemeli
        if (Directory.EnumerateFileSystemEntries(firmaKlasor, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 })
            .Any(Temizlik.ArsivdeKorunan))
            throw new HataMesaji("Bu firma klasöründe POS programının canlı veritabanı var; klasöre dokunulmadı. Canlı veritabanını Firmalar klasörünün dışına taşı.");

        var kod = YeniKod(kok);
        var dosyalar = new List<string>();
        var tablolar = new Dictionary<string, int>(StringComparer.Ordinal);
        void Say(IEnumerable<(string t, int n)> l) { foreach (var (t, n) in l) tablolar[t] = tablolar.GetValueOrDefault(t) + n; }
        var calisma = Path.Combine(firmaKlasor, ".imha_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(calisma);
        byte[] anahtar = null;
        try { anahtar = Arsiv.Anahtar(firmaKlasor, olustur: false); }
        catch (HataMesaji) { log("  Anahtar açılamadı; şifreli dosyalar temizlenmeden yok edilecek."); }

        int no = 0, menuNo = 0, listeNo = 0;
        var silinecek = new List<string>();   // anahtardan SONRA silinecek şifreli asıllar ve diğer dosyalar
        string Yeni(string uz) => Path.Combine(firmaKlasor, $"menu-{++menuNo}{uz}");

        try
        {
            foreach (var f in Directory.GetFiles(firmaKlasor).OrderBy(x => x, StringComparer.Ordinal))
            {
                var ad = Path.GetFileName(f);
                if (ad.StartsWith('.')) continue;                                    // anahtar, meta: aşağıda
                if (Temizlik.ArsivdeKorunan(f)) { log("  Korunan dosya atlandı."); continue; }
                var etiket = $"dosya-{++no}";
                var uz = Uz(ad);
                if (uz == Arsiv.Uzanti)
                {
                    var ic = ad[..^Arsiv.Uzanti.Length];
                    var icUz = Uz(ic);
                    etiket += (YedekMi(ic) ? ".yedek" : icUz) + Arsiv.Uzanti;
                    silinecek.Add(f);
                    if (anahtar == null || YedekMi(ic) || !(SqlUz.Contains(icUz) || DbUz.Contains(icUz)))
                    {
                        dosyalar.Add($"{etiket}: kripto-imha");
                        continue;
                    }
                    if (SqlUz.Contains(icUz))
                    {
                        var (metin, sayac) = SqlTemizleBayt(Arsiv.CozBellek(f));
                        var y = Yeni(".sql");
                        File.WriteAllBytes(y, metin);
                        Say(sayac);
                        dosyalar.Add($"{etiket} → {Path.GetFileName(y)} (seçici silme), asıl: kripto-imha");
                    }
                    else
                    {
                        var gecici = Path.Combine(calisma, "w.db");
                        Arsiv.CozDosyaya(f, gecici);
                        Say(SqliteTemizle(gecici));
                        var y = Yeni(".db");
                        File.Move(gecici, y);
                        dosyalar.Add($"{etiket} → {Path.GetFileName(y)} (secure_delete + VACUUM), asıl: kripto-imha");
                    }
                }
                else if (YanMi(ad) || YedekMi(ad))
                {
                    etiket += YedekMi(ad) ? ".yedek" : ad[ad.LastIndexOf('-')..];
                    silinecek.Add(f);
                    dosyalar.Add($"{etiket}: silindi");
                }
                else if (SqlUz.Contains(uz))
                {
                    etiket += uz;
                    var (metin, sayac) = SqlTemizleBayt(File.ReadAllBytes(f));
                    var y = Yeni(".sql");
                    File.WriteAllBytes(y, metin);
                    Say(sayac);
                    silinecek.Add(f);
                    dosyalar.Add($"{etiket} → {Path.GetFileName(y)} (seçici silme), asıl: silindi");
                }
                else if (DbUz.Contains(uz))
                {
                    etiket += uz;
                    // Düz (eski sürüm) veritabanı: -wal içeriğiyle birlikte çalışma klasörüne kopyalanıp orada temizlenir
                    var gecici = Path.Combine(calisma, "w.db");
                    File.Copy(f, gecici, true);
                    foreach (var e in YanEk.Take(2)) if (File.Exists(f + e)) File.Copy(f + e, gecici + e, true);
                    Say(SqliteTemizle(gecici));
                    var y = Yeni(".db");
                    File.Move(gecici, y);
                    silinecek.Add(f);
                    dosyalar.Add($"{etiket} → {Path.GetFileName(y)} (secure_delete + VACUUM), asıl: silindi");
                }
                else if (uz == ".txt")
                {
                    // Ürün listesi (menü): kalır, adı tarafsızlaşır
                    var y = Path.Combine(firmaKlasor, $"liste-{++listeNo}.txt");
                    if (!string.Equals(f, y, StringComparison.Ordinal)) File.Move(f, y, true);
                    dosyalar.Add($"{etiket}.txt → {Path.GetFileName(y)} (menü listesi, kaldı)");
                }
                else if (ResimUz.Contains(uz))
                {
                    no--;   // ürün resmi: kalır, kayda yazılmaz
                }
                else
                {
                    // Excel (dükkân adını taşır), zip ve bilinmeyen dosyalar
                    etiket += uz;
                    silinecek.Add(f);
                    dosyalar.Add($"{etiket}: silindi");
                }
            }

            // 1) Kripto-imha: ÖNCE anahtar, sonra şifreli asıllar ve diğer dosyalar
            if (anahtar != null) Array.Clear(anahtar);
            if (File.Exists(Arsiv.AnahtarYolu(firmaKlasor))) Temizlik.Imha(Arsiv.AnahtarYolu(firmaKlasor), Temizlik.ImhaYontemi.KriptoImha, kok);
            foreach (var f in silinecek)
                if (File.Exists(f)) Temizlik.Imha(f, Temizlik.ImhaYontemi.Kalici, kok);
            foreach (var y in new[] { Arsiv.MetaDosyasi })
                if (File.Exists(Path.Combine(firmaKlasor, y))) Temizlik.Imha(Path.Combine(firmaKlasor, y), Temizlik.ImhaYontemi.Kalici, kok);

            // 2) Alt klasörler: product-images ve anonim kopyalar kalır; geçici klasörler ve içlerdeki veritabanı/döküm dosyaları silinir
            foreach (var d in Directory.GetDirectories(firmaKlasor))
            {
                var dad = Path.GetFileName(d);
                if (dad.StartsWith('.')) { if (!string.Equals(d, calisma, StringComparison.Ordinal)) Temizlik.Imha(d, Temizlik.ImhaYontemi.Kalici, kok); continue; }
                if (string.Equals(dad, "anonim", StringComparison.OrdinalIgnoreCase)) continue;
                foreach (var f in Directory.EnumerateFiles(d, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }).ToList())
                {
                    var ad = Path.GetFileName(f);
                    var uz = Uz(ad);
                    if (SqlUz.Contains(uz) || DbUz.Contains(uz) || uz == Arsiv.Uzanti || YedekMi(ad) || YanMi(ad) || uz is ".xlsx" or ".csv" or ".zip" or ".json"
                        || ad.Equals(Arsiv.AnahtarDosyasi, StringComparison.Ordinal))
                    {
                        Temizlik.Imha(f, Temizlik.ImhaYontemi.Kalici, kok);
                        dosyalar.Add($"dosya-{++no}{(YedekMi(ad) ? ".yedek" : uz)} (alt klasör): silindi");
                    }
                }
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(calisma)) try { Temizlik.Imha(calisma, Temizlik.ImhaYontemi.Kalici, kok); } catch { }
        }

        // 3) İşaret + tarafsız ad
        var tarih = DateTime.Now;
        File.WriteAllText(Path.Combine(firmaKlasor, Arsiv.ImhaIsareti),
            new JsonObject { ["tarih"] = tarih.ToString("yyyy-MM-dd HH:mm:ss", Py.CI), ["kod"] = kod }.ToJsonString());
        var yeni = Path.Combine(kok, kod);
        var rapor = new ImhaRaporu(tarih, kod, dosyalar, tablolar.Where(x => x.Value > 0).OrderBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => (x.Key, x.Value)).ToList(), yontem, yeni);
        KayitEkle(rapor);
        try { Directory.Move(firmaKlasor, yeni); }
        catch (IOException) { log("  ! Klasör şu an kullanımda; adı bir sonraki açılışta tarafsız koda çevrilecek."); rapor = rapor with { YeniKlasor = firmaKlasor }; }
        catch (UnauthorizedAccessException) { log("  ! Klasörün adı değiştirilemedi; bir sonraki açılışta denenecek."); rapor = rapor with { YeniKlasor = firmaKlasor }; }
        log($"  ✓ {kod}: kişisel veriler imha edildi ({rapor.Tablolar.Sum(x => x.satir)} satır, {dosyalar.Count} dosya).");
        return rapor;
    }

    /// <summary>İmha edilmiş ama adı (klasör kullanımdayken) değiştirilememiş firma klasörlerini tarafsız koduna çevirir.</summary>
    public static int AdlariTarafsizlastir(string firmalar)
    {
        int n = 0;
        if (string.IsNullOrWhiteSpace(firmalar) || !Directory.Exists(firmalar)) return 0;
        foreach (var k in Directory.GetDirectories(firmalar))
        {
            var isaret = Path.Combine(k, Arsiv.ImhaIsareti);
            if (TarafsizAd.IsMatch(Path.GetFileName(k)) || !File.Exists(isaret)) continue;
            try
            {
                var kod = JsonNode.Parse(File.ReadAllText(isaret))?["kod"]?.GetValue<string>();
                if (kod == null || !TarafsizAd.IsMatch(kod)) continue;
                var hedef = Path.Combine(firmalar, kod);
                if (Directory.Exists(hedef)) continue;
                Directory.Move(k, hedef);
                n++;
            }
            catch { }
        }
        return n;
    }

    // =====================================================================================================
    //  SQL dökümü: deyimlere ayırma
    // =====================================================================================================
    /// <summary>Dökümdeki deyimlerin [başlangıç, bitiş) aralıkları (tırnak, ters tırnak ve yorumlar gözetilir).</summary>
    internal static List<(int bas, int son)> Deyimler(string s)
    {
        var l = new List<(int, int)>();
        int i = 0, n = s.Length;
        while (i < n)
        {
            char c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '#' || (c == '-' && i + 1 < n && s[i + 1] == '-' && (i + 2 >= n || char.IsWhiteSpace(s[i + 2]))))
            {
                while (i < n && s[i] != '\n') i++;
                continue;
            }
            if (c == '/' && i + 2 < n && s[i + 1] == '*' && s[i + 2] != '!')
            {
                var k = s.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = k < 0 ? n : k + 2;
                continue;
            }
            int bas = i;
            char tirnak = '\0';
            while (i < n)
            {
                c = s[i];
                if (tirnak != '\0')
                {
                    if (c == '\\' && tirnak != '`') { i += 2; continue; }
                    if (c == tirnak)
                    {
                        if (i + 1 < n && s[i + 1] == tirnak) { i += 2; continue; }
                        tirnak = '\0';
                    }
                    i++;
                    continue;
                }
                if (c is '\'' or '"' or '`') { tirnak = c; i++; continue; }
                if (c == ';') { i++; break; }
                i++;
            }
            l.Add((bas, Math.Min(i, n)));
        }
        return l;
    }

    static readonly Regex Ekleme = new(
        @"^\s*(?:INSERT|REPLACE)\s+(?:(?:LOW_PRIORITY|DELAYED|HIGH_PRIORITY|IGNORE)\s+)*(?:INTO\s+)?((?:`[^`]+`|[\w$]+)(?:\s*\.\s*(?:`[^`]+`|[\w$]+))?)\s*(\((?:[^()'`]|`[^`]*`)*\))?\s*VALUES?\s*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Degistirme = new(
        @"^\s*(?:UPDATE\s+(?:(?:LOW_PRIORITY|IGNORE)\s+)*|DELETE\s+(?:(?:LOW_PRIORITY|QUICK|IGNORE)\s+)*FROM\s+|LOAD\s+DATA\b.*?\bINTO\s+TABLE\s+)((?:`[^`]+`|[\w$]+)(?:\s*\.\s*(?:`[^`]+`|[\w$]+))?)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    static string TabloAdi(string ham)
    {
        var p = ham.Split('.');
        return p[^1].Trim().Trim('`');
    }

    /// <summary>VALUES sonrasındaki demetlerin [ '(' , ')' ] konumları (iç içe parantez ve tırnak gözetilir).</summary>
    internal static List<(int bas, int son)> DemetKonumlari(string s, int bas)
    {
        var l = new List<(int, int)>();
        int derinlik = 0, b = -1;
        char tirnak = '\0';
        for (int i = bas; i < s.Length; i++)
        {
            char c = s[i];
            if (tirnak != '\0')
            {
                if (c == '\\') { i++; continue; }
                if (c == tirnak) { if (i + 1 < s.Length && s[i + 1] == tirnak) { i++; continue; } tirnak = '\0'; }
                continue;
            }
            if (c is '\'' or '"') tirnak = c;
            else if (c == '(') { if (derinlik == 0) b = i; derinlik++; }
            else if (c == ')') { derinlik--; if (derinlik == 0) l.Add((b, i)); }
            else if (derinlik == 0 && c != ',' && !char.IsWhiteSpace(c)) break;   // ON DUPLICATE KEY … / ';'
        }
        return l;
    }

    /// <summary>Bir demetin içini (parantezler hariç) alanlara böler; iç içe parantezli ifadeler (CONVERT(…)) tek alandır.</summary>
    internal static List<string> Alanlar(string ic)
    {
        var l = new List<string>();
        var sb = new StringBuilder();
        int derinlik = 0;
        char tirnak = '\0';
        for (int i = 0; i < ic.Length; i++)
        {
            char c = ic[i];
            if (tirnak != '\0')
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < ic.Length) { sb.Append(ic[++i]); continue; }
                if (c == tirnak) { if (i + 1 < ic.Length && ic[i + 1] == tirnak) { sb.Append(ic[++i]); continue; } tirnak = '\0'; }
                continue;
            }
            if (c is '\'' or '"') { tirnak = c; sb.Append(c); }
            else if (c == '(') { derinlik++; sb.Append(c); }
            else if (c == ')') { derinlik--; sb.Append(c); }
            else if (c == ',' && derinlik == 0) { l.Add(sb.ToString().Trim()); sb.Clear(); }
            else sb.Append(c);
        }
        l.Add(sb.ToString().Trim());
        return l;
    }

    /// <summary>Tablonun sütunları (ad, NOT NULL mu) — açık sütun listesinden ya da dökümdeki CREATE TABLE'dan.</summary>
    static List<(string ad, bool notNull)> Sutunlar(string dumpLf, string tablo, string acikListe, Dictionary<string, List<(string, bool)>> onbellek)
    {
        List<(string, bool)> yapi;
        if (!onbellek.TryGetValue(tablo, out yapi))
        {
            try { yapi = Sql.SutunlariBul(dumpLf, tablo).Select(x => (x.Ad, x.NotNull)).ToList(); }
            catch (HataMesaji) { yapi = null; }
            onbellek[tablo] = yapi;
        }
        if (!string.IsNullOrEmpty(acikListe))
        {
            var adlar = acikListe.Trim().TrimStart('(').TrimEnd(')').Split(',').Select(x => x.Trim().Trim('`').Trim()).ToList();
            return adlar.Select(a => (a, yapi?.FirstOrDefault(y => string.Equals(y.Item1, a, StringComparison.OrdinalIgnoreCase)).Item2 ?? false)).ToList();
        }
        return yapi;
    }

    /// <summary>
    /// Dökümün her INSERT / REPLACE deyimini <paramref name="isle"/>'ye verir: null dönerse deyim atılır, metin dönerse yerine o yazılır.
    /// Diğer deyimler (CREATE, DROP, SET …) ve yorumlar olduğu gibi kalır. UPDATE / DELETE / LOAD DATA deyimleri
    /// <paramref name="digerSakla"/> false dönen tablolar için atılır.
    /// </summary>
    static string DeyimleriIsle(string dump, Func<string, string, Match, string> isle, Func<string, bool> digerSakla)
    {
        var sb = new StringBuilder(dump.Length);
        int son = 0;
        foreach (var (bas, bit) in Deyimler(dump))
        {
            var d = dump.Substring(bas, bit - bas);
            string yeni = d;
            var m = Ekleme.Match(d);
            if (m.Success) yeni = isle(TabloAdi(m.Groups[1].Value), d, m);
            else if (Degistirme.Match(d) is { Success: true } dm && !digerSakla(TabloAdi(dm.Groups[1].Value))) yeni = null;
            sb.Append(dump, son, bas - son);
            if (yeni != null) sb.Append(yeni);
            son = bit;
            if (yeni == null)
            {
                // atılan deyimin satır sonunu da al (boş satır kalmasın)
                if (son < dump.Length && dump[son] == '\r') son++;
                if (son < dump.Length && dump[son] == '\n') son++;
            }
        }
        sb.Append(dump, son, dump.Length - son);
        return sb.ToString();
    }

    // -------------------------------------------------------------------- kodlama (dökümün baytları korunur)
    static (string metin, Encoding kod, bool bom) Coz(byte[] ham)
    {
        bool bom = ham.Length >= 3 && ham[0] == 0xEF && ham[1] == 0xBB && ham[2] == 0xBF;
        var bas = bom ? 3 : 0;
        try { return (new UTF8Encoding(false, true).GetString(ham, bas, ham.Length - bas), new UTF8Encoding(false), bom); }
        catch (DecoderFallbackException) { }
        try
        {
            var cp = Encoding.GetEncoding(1254, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            return (cp.GetString(ham), Encoding.GetEncoding(1254, new EncoderReplacementFallback("?"), new DecoderReplacementFallback("?")), false);
        }
        catch (DecoderFallbackException) { }
        return (Encoding.Latin1.GetString(ham), Encoding.Latin1, false);
    }

    static byte[] Kodla(string metin, Encoding kod, bool bom)
    {
        var b = kod.GetBytes(metin);
        return bom ? new byte[] { 0xEF, 0xBB, 0xBF }.Concat(b).ToArray() : b;
    }

    // =====================================================================================================
    //  SQL dökümü: seçici imha
    // =====================================================================================================
    /// <summary>Dökümü (bayt) temizler; kodlama ve satır sonları korunur.</summary>
    public static (byte[] metin, List<(string tablo, int satir)> sayac) SqlTemizleBayt(byte[] ham)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var (metin, kod, bom) = Coz(ham);
        var (yeni, sayac) = SqlTemizle(metin);
        return (Kodla(yeni, kod, bom), sayac);
    }

    /// <summary>
    /// SQL dökümünden kişisel verileri atar: izin listesindeki tablolar dışındaki tabloların verisi (INSERT) silinir,
    /// izinli tablolardaki kişisel sütunlar NULL / '' yapılır. Tablo yapıları (CREATE) kalır.
    /// </summary>
    public static (string metin, List<(string tablo, int satir)> sayac) SqlTemizle(string dump)
    {
        var dumpLf = dump.Replace("\r\n", "\n");
        var onbellek = new Dictionary<string, List<(string, bool)>>(StringComparer.OrdinalIgnoreCase);
        var sayac = new Dictionary<string, int>(StringComparer.Ordinal);
        void Ekle(string t, int n) => sayac[t] = sayac.GetValueOrDefault(t) + n;

        var sonuc = DeyimleriIsle(dump, (tablo, d, m) =>
        {
            var demetler = DemetKonumlari(d, m.Index + m.Length);
            if (!SqlSaklanan.TryGetValue(tablo, out var kisisel))
            {
                Ekle(tablo, Math.Max(1, demetler.Count));
                return null;
            }
            var sut = Sutunlar(dumpLf, tablo, m.Groups[2].Value, onbellek);
            if (sut == null)
            {
                // Sütunlar bilinmiyorsa kişisel sütun da bilinemez: güvenli taraf, veri atılır
                Ekle(tablo + " (yapısı bilinmeyen)", Math.Max(1, demetler.Count));
                return null;
            }
            var hedef = sut.Select((s, i) => (s, i))
                .Where(x => kisisel.Contains(x.s.ad, StringComparer.OrdinalIgnoreCase) || KisiSutunu.IsMatch(x.s.ad)).ToList();
            if (hedef.Count == 0 || demetler.Count == 0) return d;
            var sb = new StringBuilder();
            int onceki = 0, bos = 0;
            foreach (var (b, e) in demetler)
            {
                var alan = Alanlar(d.Substring(b + 1, e - b - 1));
                if (alan.Count != sut.Count) { Ekle(tablo + " (sütun sayısı tutmayan satır)", 1); continue; }
                foreach (var (s, i) in hedef)
                    if (!string.Equals(alan[i], "NULL", StringComparison.OrdinalIgnoreCase) && alan[i] != "''")
                    {
                        alan[i] = s.notNull ? "''" : "NULL";
                        bos++;
                    }
                sb.Append(d, onceki, b - onceki).Append('(').Append(string.Join(",", alan)).Append(')');
                onceki = e + 1;
            }
            sb.Append(d, onceki, d.Length - onceki);
            if (bos > 0) Ekle(tablo + " (kişisel sütun boşaltıldı)", bos);
            // Sütun sayısı tutmayan satırlar atıldıysa kalan virgülleri düzelt
            return Regex.Replace(sb.ToString(), @"VALUES\s*,+", "VALUES ", RegexOptions.IgnoreCase).Replace("),,", "),");
        }, SqlSaklanirMi);
        return (sonuc, sayac.Select(x => (x.Key, x.Value)).ToList());
    }

    // =====================================================================================================
    //  SQLite (Pro): seçici imha
    // =====================================================================================================
    static SqliteConnection Ac(string yol)
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = yol, Pooling = false, Mode = SqliteOpenMode.ReadWrite }.ToString());
        c.Open();
        return c;
    }

    static int Calistir(SqliteConnection c, string sql, SqliteTransaction t = null)
    {
        using var k = c.CreateCommand();
        k.CommandText = sql;
        k.Transaction = t;
        return k.ExecuteNonQuery();
    }

    static List<object[]> Satirlar(SqliteConnection c, string sql, SqliteTransaction t = null)
    {
        using var k = c.CreateCommand();
        k.CommandText = sql;
        k.Transaction = t;
        using var r = k.ExecuteReader();
        var l = new List<object[]>();
        while (r.Read()) { var a = new object[r.FieldCount]; r.GetValues(a); l.Add(a); }
        return l;
    }

    static string Q(string ad) => "\"" + ad.Replace("\"", "\"\"") + "\"";

    /// <summary>Kullanıcı tablolarının adları; sanal tabloların gölge tabloları (fts vb.) ayrıca döner.</summary>
    static (List<string> tablolar, HashSet<string> golge) TabloListesi(SqliteConnection c)
    {
        var hepsi = Satirlar(c, "SELECT name, COALESCE(sql,'') FROM sqlite_master WHERE type='table'")
            .Select(r => (ad: (string)r[0], sql: (string)r[1])).ToList();
        var sanal = hepsi.Where(x => x.sql.StartsWith("CREATE VIRTUAL TABLE", StringComparison.OrdinalIgnoreCase)).Select(x => x.ad).ToList();
        var golge = hepsi.Where(x => sanal.Any(v => x.ad.StartsWith(v + "_", StringComparison.OrdinalIgnoreCase))).Select(x => x.ad).ToHashSet();
        return (hepsi.Select(x => x.ad).ToList(), golge);
    }

    static List<(string ad, bool notNull)> SqliteSutunlar(SqliteConnection c, string tablo, SqliteTransaction t) =>
        Satirlar(c, $"PRAGMA table_info({Q(tablo)})", t).Select(r => ((string)r[1], Convert.ToInt64(r[3]) != 0)).ToList();

    /// <summary>Resim yollarındaki Windows kullanıcı adı: C:\Users\&lt;ad&gt;\… → C:\Users\kullanici\…</summary>
    static void KullaniciYoluMaskele(SqliteConnection c, string tablo, string sutun, SqliteTransaction t)
    {
        var s = Q(sutun);
        Calistir(c, $"UPDATE {Q(tablo)} SET {s} = substr({s},1,9) || 'kullanici' || substr({s}, 9 + instr(substr({s},10), '\\')) " +
                    $"WHERE typeof({s})='text' AND {s} LIKE '_:\\Users\\%' AND instr(substr({s},10), '\\') > 0 " +
                    $"AND substr({s},10, instr(substr({s},10), '\\') - 1) <> 'kullanici'", t);
    }

    /// <summary>
    /// Pro veritabanından kişisel verileri siler (yerinde; dosya uygulamanın çalışma kopyası olmalıdır):
    /// secure_delete=ON, izin listesi dışındaki tablolarda DELETE, saklanan tablolarda kişisel sütunları boşaltma,
    /// VACUUM ve integrity_check. Silinen tablo / satır sayıları döner.
    /// </summary>
    public static List<(string tablo, int satir)> SqliteTemizle(string dbYolu)
    {
        var sayac = new List<(string, int)>();
        try
        {
            using (var c = Ac(dbYolu))
            {
                Calistir(c, "PRAGMA secure_delete=ON");
                Calistir(c, "PRAGMA busy_timeout=3000");
                Satirlar(c, "PRAGMA wal_checkpoint(TRUNCATE)");
                Satirlar(c, "PRAGMA journal_mode=DELETE");
                Calistir(c, "PRAGMA temp_store=MEMORY");
                Calistir(c, "PRAGMA foreign_keys=OFF");
                var (tablolar, golge) = TabloListesi(c);
                using (var t = c.BeginTransaction())
                {
                    foreach (var tablo in tablolar.OrderBy(x => x, StringComparer.Ordinal))
                    {
                        if (golge.Contains(tablo) || tablo.Equals("sqlite_sequence", StringComparison.OrdinalIgnoreCase)) continue;
                        if (tablo.StartsWith("sqlite_stat", StringComparison.OrdinalIgnoreCase)) { Calistir(c, $"DELETE FROM {Q(tablo)}", t); continue; }
                        if (tablo.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase)) continue;
                        if (SqliteSaklanan.Contains(tablo))
                        {
                            var sut = SqliteSutunlar(c, tablo, t);
                            foreach (var (ad, notNull) in sut)
                            {
                                if (KisiSutunu.IsMatch(ad))
                                {
                                    int n = Calistir(c, $"UPDATE {Q(tablo)} SET {Q(ad)} = {(notNull ? "''" : "NULL")} WHERE {Q(ad)} IS NOT NULL AND {Q(ad)} <> ''", t);
                                    if (n > 0) sayac.Add(($"{tablo} (kişisel sütun boşaltıldı)", n));
                                }
                                KullaniciYoluMaskele(c, tablo, ad, t);
                            }
                            // Kategorilerin yazıcı bağları imha edilen yazıcılara işaret eder
                            if (tablo.Equals("categories", StringComparison.OrdinalIgnoreCase))
                            {
                                if (sut.Any(x => x.ad == "printer_id")) Calistir(c, "UPDATE categories SET printer_id=NULL", t);
                                if (sut.Any(x => x.ad == "printer_ids")) Calistir(c, "UPDATE categories SET printer_ids=''", t);
                            }
                            continue;
                        }
                        int silinen = Calistir(c, $"DELETE FROM {Q(tablo)}", t);
                        sayac.Add((tablo, silinen));
                    }
                    if (tablolar.Contains("sqlite_sequence"))
                    {
                        var izin = string.Join(",", SqliteSaklanan.Select(x => "'" + x.Replace("'", "''") + "'"));
                        Calistir(c, $"DELETE FROM sqlite_sequence WHERE name NOT IN ({izin})", t);
                    }
                    t.Commit();
                }
                Calistir(c, "VACUUM");
                var ic = string.Join("; ", Satirlar(c, "PRAGMA integrity_check").Select(r => Convert.ToString(r[0], Py.CI)));
                if (ic != "ok") throw new HataMesaji("İmhadan sonra veritabanı integrity_check'ten geçmedi.");
            }
        }
        finally { SqliteConnection.ClearAllPools(); }
        foreach (var e in YanEk) if (File.Exists(dbYolu + e)) File.Delete(dbYolu + e);
        return sayac;
    }

    // =====================================================================================================
    //  anonim kopya
    // =====================================================================================================
    public const string OrnekFirma = "Örnek Firma", MaskeTel = "05xx xxx xx xx", MaskeDiger = "-";

    static readonly Regex DukkanTablosu = new(@"ayar|setting|firma|isletme|sirket|company|magaza|bayi|lisans", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex KalemTablosu = new(@"urun|product|item|kalem|kategori|categor|detay|odeme|payment|printer|yazici|menu|opsiyon|varyant|porsiyon|carpan|hizli",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex TelSutunu = new(@"tel|gsm|phone|cep|fax|faks|mobil", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex FirmaSutunu = new(@"firma_?ad|firmaad|isletme|unvan|sirket|company|magaza|title|^ad$|^adi$|^name$|^firma$|firma_?adi|sm_firma|panel_firma",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex IsimSutunu = new(@"isim|^ad$|^adi$|name|soyad|adsoyad|unvan|yetkili|personel|garson|kurye|sahip|alici|teslim_?alan|musteri_?ad|musteriad|uye_?ad|eleman_?ad|elemanad|kullanici_?ad|kullaniciad",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex DigerSutun = new(@"adres|address|mail|^not$|notu|notlar|note|aciklama|vergi|vkn|tckn|tc_?no|tcno|kimlik|iban|hesap_?no|sifre|parola|password|passwd|^pin$|pin_|token|secret|api_?key|lisans|license|serial|plaka|dogum|birth|^ip$|ip_?adres|konum|location|^lat|^lng|^lon|enlem|boylam|^il$|ilce|semt|mahalle|sokak|cadde|apartman|daire|posta|kart_?no|card",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Anonim kopyada sütuna konacak maske türü: null (dokunma), "isim", "tel", "firma", "tire".</summary>
    public static string MaskeTuru(string tablo, string sutun, bool sqlite)
    {
        bool menu = sqlite ? SqliteSaklanan.Contains(tablo) : SqlSaklanan.ContainsKey(tablo);
        if (menu) return KisiSutunu.IsMatch(sutun) ? "tire" : null;
        if (TelSutunu.IsMatch(sutun)) return "tel";
        if (DukkanTablosu.IsMatch(tablo) && FirmaSutunu.IsMatch(sutun)) return "firma";
        if (IsimSutunu.IsMatch(sutun))
        {
            // sipariş kalemi / yazıcı / ödeme gibi tablolarda "name" ürün / cihaz adıdır
            if (!KalemTablosu.IsMatch(tablo) || KisiSutunu.IsMatch(sutun)) return "isim";
        }
        if (DigerSutun.IsMatch(sutun)) return "tire";
        return null;
    }

    static bool MetinDegeriMi(string v) =>
        v.StartsWith('\'') || v.StartsWith('"') || v.StartsWith("CONVERT(", StringComparison.OrdinalIgnoreCase)
        || v.StartsWith("0x", StringComparison.OrdinalIgnoreCase) || v.StartsWith("X'", StringComparison.OrdinalIgnoreCase)
        || v.StartsWith("_utf8", StringComparison.OrdinalIgnoreCase) || v.StartsWith("_binary", StringComparison.OrdinalIgnoreCase);

    static string SqlMetin(string s) => s.Any(ch => ch > 127) ? Metin.HexMetin(s) : "'" + s.Replace("'", "''") + "'";

    /// <summary>SQL dökümünün anonim kopyası: kişisel sütunlar maskelenir, dükkân bilgisi "Örnek Firma" olur; satırlar kalır.</summary>
    public static string AnonimSql(string dump)
    {
        var dumpLf = dump.Replace("\r\n", "\n");
        var onbellek = new Dictionary<string, List<(string, bool)>>(StringComparer.OrdinalIgnoreCase);
        var sira = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        return DeyimleriIsle(dump, (tablo, d, m) =>
        {
            var sut = Sutunlar(dumpLf, tablo, m.Groups[2].Value, onbellek);
            if (sut == null) return SqlSaklanirMi(tablo) ? d : null;    // yapısı bilinmeyen kişisel tablo: veri alınmaz
            var maske = sut.Select(s => MaskeTuru(tablo, s.ad, false)).ToList();
            if (maske.All(x => x == null)) return d;
            var sb = new StringBuilder();
            int onceki = 0;
            foreach (var (b, e) in DemetKonumlari(d, m.Index + m.Length))
            {
                var alan = Alanlar(d.Substring(b + 1, e - b - 1));
                if (alan.Count != sut.Count) return null;
                int no = sira[tablo] = sira.GetValueOrDefault(tablo) + 1;
                for (int i = 0; i < alan.Count; i++)
                {
                    if (maske[i] == null || alan[i].Equals("NULL", StringComparison.OrdinalIgnoreCase) || !MetinDegeriMi(alan[i])) continue;
                    alan[i] = maske[i] switch
                    {
                        "isim" => SqlMetin($"Müşteri {no}"),
                        "tel" => SqlMetin(MaskeTel),
                        "firma" => SqlMetin(OrnekFirma),
                        _ => SqlMetin(MaskeDiger),
                    };
                }
                sb.Append(d, onceki, b - onceki).Append('(').Append(string.Join(",", alan)).Append(')');
                onceki = e + 1;
            }
            sb.Append(d, onceki, d.Length - onceki);
            return sb.ToString();
        }, _ => true);
    }

    public static byte[] AnonimSqlBayt(byte[] ham)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        var (metin, kod, bom) = Coz(ham);
        return Kodla(AnonimSql(metin), kod, bom);
    }

    static readonly Regex AyarFirma = new(@"firma|isletme|unvan|sirket|company|magaza|baslik|title", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex AyarKisisel = new(@"adres|address|mail|vergi|vkn|tckn|yetkili|sahip|sifre|parola|password|token|secret|lisans|license|api|key|pin|kullanici|user|iban|hesap|serial|seri_?no|ip|konum|lat|lng|il$|ilce",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Pro veritabanının (çalışma kopyası, yerinde) anonimleştirilmesi.</summary>
    public static void AnonimSqlite(string dbYolu)
    {
        try
        {
            using (var c = Ac(dbYolu))
            {
                Calistir(c, "PRAGMA secure_delete=ON");
                Satirlar(c, "PRAGMA wal_checkpoint(TRUNCATE)");
                Satirlar(c, "PRAGMA journal_mode=DELETE");
                Calistir(c, "PRAGMA temp_store=MEMORY");
                var (tablolar, golge) = TabloListesi(c);
                using (var t = c.BeginTransaction())
                {
                    foreach (var tablo in tablolar)
                    {
                        if (golge.Contains(tablo) || tablo.StartsWith("sqlite_", StringComparison.OrdinalIgnoreCase))
                        {
                            if (tablo.StartsWith("sqlite_stat", StringComparison.OrdinalIgnoreCase)) Calistir(c, $"DELETE FROM {Q(tablo)}", t);
                            continue;
                        }
                        var sut = SqliteSutunlar(c, tablo, t);
                        if (sut.Any(x => x.ad == "key") && sut.Any(x => x.ad == "value") && DukkanTablosu.IsMatch(tablo))
                        {
                            // settings(key, value): dükkân adı / telefon / kişisel ayarlar
                            foreach (var r in Satirlar(c, $"SELECT key FROM {Q(tablo)}", t))
                            {
                                var k = Convert.ToString(r[0], Py.CI) ?? "";
                                string yeni = TelSutunu.IsMatch(k) ? MaskeTel : AyarFirma.IsMatch(k) ? OrnekFirma : AyarKisisel.IsMatch(k) ? MaskeDiger : null;
                                if (yeni == null) continue;
                                using var u = c.CreateCommand();
                                u.Transaction = t;
                                u.CommandText = $"UPDATE {Q(tablo)} SET value=$v WHERE key=$k AND typeof(value)='text' AND value<>''";
                                u.Parameters.AddWithValue("$v", yeni);
                                u.Parameters.AddWithValue("$k", k);
                                u.ExecuteNonQuery();
                            }
                            continue;
                        }
                        foreach (var (ad, _) in sut)
                        {
                            KullaniciYoluMaskele(c, tablo, ad, t);
                            var tur = MaskeTuru(tablo, ad, true);
                            if (tur == null) continue;
                            var deger = tur switch
                            {
                                "isim" => "'Müşteri ' || rowid",
                                "tel" => $"'{MaskeTel}'",
                                "firma" => $"'{OrnekFirma}'",
                                _ => $"'{MaskeDiger}'",
                            };
                            var kosul = $"WHERE typeof({Q(ad)})='text' AND {Q(ad)}<>''";
                            try { Calistir(c, $"UPDATE {Q(tablo)} SET {Q(ad)} = {deger} {kosul}", t); }
                            catch (SqliteException) when (tur == "isim") { Calistir(c, $"UPDATE {Q(tablo)} SET {Q(ad)} = 'Müşteri' {kosul}", t); }
                        }
                    }
                    t.Commit();
                }
                Calistir(c, "VACUUM");
                var ic = string.Join("; ", Satirlar(c, "PRAGMA integrity_check").Select(r => Convert.ToString(r[0], Py.CI)));
                if (ic != "ok") throw new HataMesaji("Anonim kopya integrity_check'ten geçmedi.");
            }
        }
        finally { SqliteConnection.ClearAllPools(); }
        foreach (var e in YanEk) if (File.Exists(dbYolu + e)) File.Delete(dbYolu + e);
    }

    /// <summary>
    /// Firmanın arşivindeki her SQL / Pro veritabanının anonim kopyasını &lt;firma&gt;\anonim\ altına (düz) yazar.
    /// Asıllar değişmez. Yazılan dosyaların yolları döner.
    /// </summary>
    public static List<string> AnonimKopya(string firmaKlasor, string firmalar, Action<string> log = null)
    {
        log ??= _ => { };
        KokDenetle(firmalar);
        var kok = Path.GetFullPath(firmalar);
        if (!Temizlik.AltindaMi(firmaKlasor, kok) || !ArsivKlasoruMu(firmaKlasor)) throw new HataMesaji("Firma arşivi bulunamadı.");
        var hedefK = Path.Combine(firmaKlasor, "anonim");
        Directory.CreateDirectory(hedefK);
        var yazilan = new List<string>();
        var damga = DateTime.Now.ToString("yyyyMMdd-HHmmss", Py.CI);
        int n = 0;
        foreach (var f in Directory.GetFiles(firmaKlasor).OrderBy(x => x, StringComparer.Ordinal))
        {
            var ad = Path.GetFileName(f);
            if (ad.StartsWith('.') || YedekMi(ad) || YanMi(ad) || Temizlik.ArsivdeKorunan(f)) continue;
            var sifreli = Uz(ad) == Arsiv.Uzanti;
            var ic = sifreli ? ad[..^Arsiv.Uzanti.Length] : ad;
            var uz = Uz(ic);
            if (!(SqlUz.Contains(uz) || DbUz.Contains(uz))) continue;
            var hedef = Path.Combine(hedefK, $"anonim-{damga}-{++n}{uz}");
            if (SqlUz.Contains(uz))
            {
                var ham = sifreli ? Arsiv.CozBellek(f) : File.ReadAllBytes(f);
                File.WriteAllBytes(hedef, AnonimSqlBayt(ham));
            }
            else
            {
                var gecici = hedef + ".yaziliyor";
                try
                {
                    if (sifreli) Arsiv.CozDosyaya(f, gecici);
                    else
                    {
                        File.Copy(f, gecici, true);
                        foreach (var e in YanEk.Take(2)) if (File.Exists(f + e)) File.Copy(f + e, gecici + e, true);
                    }
                    AnonimSqlite(gecici);
                    File.Move(gecici, hedef, true);
                }
                finally
                {
                    foreach (var e in new[] { "", "-wal", "-shm", "-journal" })
                        if (File.Exists(gecici + e)) try { Temizlik.Imha(gecici + e, Temizlik.ImhaYontemi.Kalici, kok); } catch { }
                }
            }
            yazilan.Add(hedef);
            log($"  ✓ anonim kopya: {Path.GetFileName(hedef)}");
        }
        if (yazilan.Count == 0) throw new HataMesaji("Bu firmanın arşivinde SQL ya da Pro veritabanı yok.");
        return yazilan;
    }
}
