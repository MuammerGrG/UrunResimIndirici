using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UrunMotor;

/// <summary>
/// Uygulamanın kalıcı verisi: ayarlar (API anahtarları şifreli), günlük (log) satırları ve KVKK imha kaydı.
/// İki gerçek uygulaması var:
///   - <see cref="PgDepo"/>: bu bilgisayardaki yerel PostgreSQL (asıl depo, <see cref="Veritabani"/> kurar ve başlatır);
///   - <see cref="DosyaDepo"/>: PostgreSQL indirilemez / başlatılamazsa dosyalar (ayarlar.json + anahtarlar.enc.json,
///     şifreli .log.enc günlükleri, imha_kaydi.txt). PostgreSQL sonradan açılınca bekleyen dosya verisi ona taşınır.
/// Testler için <see cref="BellekDepo"/>.
/// Ürün resimleri, firma arşivi (Firmalar\) ve teslim dosyaları (Teslim\) her zaman dosyadır, burada değildir.
/// </summary>
public interface IDepo
{
    /// <summary>"pg", "dosya" ya da "bellek".</summary>
    string Tur { get; }

    /// <summary>Tüm ayarlar; gizli değerler (adı "Anahtar" ile bitenler) çözülmüş olarak.</summary>
    JsonObject AyarOku();
    /// <summary>Ayarları yazar; gizli değerler yazılmadan önce şifrelenir, düz hâli hiçbir yere yazılmaz.</summary>
    void AyarYaz(JsonObject ayar);

    /// <summary>Günlüğe satır ekler (mesaj önceden maskelenmiş olmalı). Hata fırlatmaz.</summary>
    void LogEkle(DateTime zaman, string kaynak, string mesaj);
    /// <summary>Günlük olan günler (yyyy-MM-dd, yeniden eskiye).</summary>
    List<string> LogGunleri();
    /// <summary>O günün düz metni ("HH:mm:ss [kaynak] mesaj" satırları); yoksa null.</summary>
    string LogOku(string gun);
    /// <summary>Saklama süresinden eski günlükleri siler; silinen satır/dosya sayısı.</summary>
    int LogTemizle(DateTime simdi, int gun);

    /// <summary>İmha kaydına satır ekler (yalnızca ekleme).</summary>
    void ImhaEkle(JsonObject kayit);
    List<JsonObject> ImhaOku();
    /// <summary>Kullanıcıya gösterilecek kayıt yeri.</summary>
    string ImhaYeri { get; }
}

/// <summary>Ayar adları: adı "Anahtar" ile bitenler gizlidir (geminiAnahtar, groqAnahtar, nvidiaAnahtar, pexelsAnahtar …).</summary>
public static class Ayarlar
{
    public const string ZamanAlani = "_zaman";
    public static bool GizliMi(string ad) => ad != null && ad.EndsWith("Anahtar", StringComparison.Ordinal) && ad.Length > "Anahtar".Length;

    public static string Zaman(JsonObject o) =>
        o?[ZamanAlani] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : "";

    public static string SimdiDamga() => DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", Py.CI);

    internal static string DegerMetni(JsonNode n) =>
        n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : n?.ToJsonString() ?? "";
}

/// <summary>
/// Uygulama anahtarı: rastgele 256 bit, %LOCALAPPDATA%\UrunResimIndirici\uygulama.anahtar dosyasında Windows DPAPI ile
/// korunur (<see cref="Arsiv.Koruyucu"/>). Ayarlardaki API anahtarları ve veritabanındaki günlük mesajları bununla
/// AES-256-GCM ile şifrelenir. Biçim: "enc1:" + base64(nonce[12] | etiket[16] | şifreli); ek veri (AAD) = alan adı.
/// </summary>
public static class UygulamaAnahtari
{
    public const string Onek = "enc1:";
    static byte[] _anahtar;
    static readonly object Kilit = new();

    public static string Yol => Path.Combine(Depo.YerelKok, "uygulama.anahtar");

    /// <summary>YALNIZCA test: anahtarı doğrudan verir (null: diskten yeniden okunur).</summary>
    internal static void TestIcin(byte[] anahtar) { lock (Kilit) _anahtar = anahtar; }

    public static byte[] Anahtar()
    {
        bool yenilendi = false;
        byte[] a;
        lock (Kilit) a = AnahtarYukle(ref yenilendi);
        if (yenilendi) Gunluk.Yaz("Uyarı: uygulama anahtarı açılamadı; yenisi üretildi (eski şifreli API anahtarları yeniden girilmeli).");
        return a;
    }

    static byte[] AnahtarYukle(ref bool yenilendi)
    {
        {
            if (_anahtar != null) return _anahtar;
            var y = Yol;
            if (File.Exists(y))
            {
                var s = File.ReadAllLines(y);
                if (s.Length >= 2 && s[0] == "URAK1")
                {
                    var koruyucu = s.Length > 2 ? s[2].Trim() : "dpapi";
                    if (koruyucu == Arsiv.Koruyucu.Ad)
                        try { return _anahtar = Arsiv.Koruyucu.Ac(Convert.FromBase64String(s[1].Trim())); }
                        catch (Exception e) when (e is CryptographicException or FormatException) { }
                }
                // Açılamayan anahtar (başka Windows kullanıcısı / bozuk): silinmez, kenara alınır; yenisi üretilir.
                try { File.Move(y, y + ".acilamadi-" + DateTime.Now.ToString("yyyyMMddHHmmss", Py.CI), true); } catch { }
                yenilendi = true;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(y));
            var yeni = RandomNumberGenerator.GetBytes(32);
            var gecici = y + ".yeni";
            File.WriteAllText(gecici, "URAK1\n" + Convert.ToBase64String(Arsiv.Koruyucu.Koru(yeni)) + "\n" + Arsiv.Koruyucu.Ad + "\n");
            File.Move(gecici, y, true);
            try { File.SetAttributes(y, File.GetAttributes(y) | FileAttributes.Hidden); } catch { }
            return _anahtar = yeni;
        }
    }

    public static string Sifrele(string duz, string alan)
    {
        var veri = Encoding.UTF8.GetBytes(duz ?? "");
        var nonce = RandomNumberGenerator.GetBytes(12);
        var c = new byte[veri.Length]; var etiket = new byte[16];
        using (var g = new AesGcm(Anahtar(), 16)) g.Encrypt(nonce, veri, c, etiket, Encoding.UTF8.GetBytes(alan ?? ""));
        var hepsi = new byte[28 + c.Length];
        nonce.CopyTo(hepsi, 0); etiket.CopyTo(hepsi, 12); c.CopyTo(hepsi, 28);
        return Onek + Convert.ToBase64String(hepsi);
    }

    /// <summary>Çözer; biçim / anahtar / alan tutmazsa null.</summary>
    public static string Coz(string sifreli, string alan)
    {
        if (string.IsNullOrEmpty(sifreli) || !sifreli.StartsWith(Onek, StringComparison.Ordinal)) return null;
        try
        {
            var b = Convert.FromBase64String(sifreli[Onek.Length..]);
            if (b.Length < 28) return null;
            var d = new byte[b.Length - 28];
            using (var g = new AesGcm(Anahtar(), 16)) g.Decrypt(b.AsSpan(0, 12), b.AsSpan(28), b.AsSpan(12, 16), d, Encoding.UTF8.GetBytes(alan ?? ""));
            return Encoding.UTF8.GetString(d);
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { return null; }
    }
}

/// <summary>Dosya deposu (yedek mod; PostgreSQL yokken). Biçimler önceki sürümlerle aynıdır.</summary>
public sealed class DosyaDepo : IDepo
{
    public string Tur => "dosya";
    string _ayarYolu;

    /// <summary>ayarlar.json: VERI_KLASORU (arayüzün userData klasörü) ya da %LOCALAPPDATA%\UrunResimIndirici.</summary>
    public string AyarYolu
    {
        get => _ayarYolu ??= Path.Combine(Depo.VeriKok, "ayarlar.json");
        set => _ayarYolu = value;
    }

    /// <summary>Gizli değerler: ayarlar.json'un yanında, her değer uygulama anahtarıyla ayrı şifreli.</summary>
    public string GizliYolu => Path.Combine(Path.GetDirectoryName(AyarYolu) ?? ".", "anahtarlar.enc.json");

    static readonly object Kilit = new();

    static JsonObject JsonDosya(string yol)
    {
        for (int i = 0; ; i++)
            try { return File.Exists(yol) ? JsonNode.Parse(File.ReadAllText(yol, Encoding.UTF8)) as JsonObject : null; }
            // Virüs tarayıcı / yedekleme dosyayı kısa süre kilitleyebilir: "ayar yok" sayılıp üzerine boş ayar yazılmasın
            catch (IOException) when (i < 20) { Thread.Sleep(50); }
            catch (JsonException)
            {
                try { File.Copy(yol, yol + ".bozuk", true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                return null;
            }
    }

    static void AtomikYaz(string yol, string metin)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(yol));
        var gecici = yol + ".yeni";
        File.WriteAllText(gecici, metin, new UTF8Encoding(false));
        File.Move(gecici, yol, true);
    }

    static readonly JsonSerializerOptions Girintili = new(Program.Js) { WriteIndented = true };

    public JsonObject AyarOku()
    {
        lock (Kilit)
        {
            var o = JsonDosya(AyarYolu) ?? new JsonObject();
            var gizli = JsonDosya(GizliYolu) ?? new JsonObject();
            // Eski sürümlerin ayarlar.json'a düz yazdığı anahtarlar: önce şifreli dosyaya, sonra JSON'da boşaltılır
            bool tasindi = false;
            foreach (var (k, v) in o.ToList())
                if (Ayarlar.GizliMi(k) && v is JsonValue jv && jv.GetValueKind() == JsonValueKind.String && jv.GetValue<string>().Trim().Length > 0)
                {
                    gizli[k] = UygulamaAnahtari.Sifrele(jv.GetValue<string>().Trim(), k);
                    o[k] = "";
                    tasindi = true;
                }
            if (tasindi)
            {
                AtomikYaz(GizliYolu, gizli.ToJsonString(Girintili));
                AtomikYaz(AyarYolu, o.ToJsonString(Girintili));
                Gunluk.Yaz("Ayarlardaki düz API anahtarları şifrelenip ayrı dosyaya taşındı; ayarlar.json'da boşaltıldı.");
            }
            foreach (var (k, v) in gizli)
                if (Ayarlar.GizliMi(k)) o[k] = UygulamaAnahtari.Coz(Ayarlar.DegerMetni(v), k) ?? "";
            return o;
        }
    }

    public void AyarYaz(JsonObject ayar)
    {
        lock (Kilit)
        {
            var duz = new JsonObject();
            var gizli = JsonDosya(GizliYolu) ?? new JsonObject();
            foreach (var (k, v) in ayar)
            {
                if (!Ayarlar.GizliMi(k)) { duz[k] = v?.DeepClone(); continue; }
                var deger = Ayarlar.DegerMetni(v).Trim();
                if (deger.Length > 0) gizli[k] = UygulamaAnahtari.Sifrele(deger, k);
                else gizli.Remove(k);
                duz[k] = "";
            }
            if (!duz.ContainsKey(Ayarlar.ZamanAlani)) duz[Ayarlar.ZamanAlani] = Ayarlar.SimdiDamga();
            AtomikYaz(GizliYolu, gizli.ToJsonString(Girintili));
            AtomikYaz(AyarYolu, duz.ToJsonString(Girintili));
        }
    }

    public void LogEkle(DateTime zaman, string kaynak, string mesaj) => Gunluk.DosyayaYaz(zaman, kaynak, mesaj);
    public List<string> LogGunleri() => Gunluk.DosyaGunleri();

    public string LogOku(string gun)
    {
        var sb = new StringBuilder();
        foreach (var f in Gunluk.GunDosyalari(gun)) sb.Append(Gunluk.DosyaCoz(f));
        return sb.Length > 0 ? sb.ToString() : null;
    }

    public int LogTemizle(DateTime simdi, int gun) => Gunluk.EskileriSil(simdi, gun);

    public void ImhaEkle(JsonObject kayit) => Kvkk.DosyayaEkle(kayit);
    public List<JsonObject> ImhaOku() => Kvkk.DosyadanOku();
    public string ImhaYeri => Kvkk.KayitYolu;
}

/// <summary>Testler için bellek deposu. Gizli değerleri dosya / veritabanı gibi şifreli tutar (Ham ile görülebilir).</summary>
public sealed class BellekDepo : IDepo
{
    public string Tur => "bellek";
    public readonly Dictionary<string, string> Ham = new();
    public readonly List<(DateTime zaman, string kaynak, string sifreli)> Satirlar = new();
    public readonly List<string> Imha = new();
    readonly object _k = new();

    public JsonObject AyarOku()
    {
        lock (_k)
        {
            var o = new JsonObject();
            foreach (var (k, v) in Ham)
                o[k] = Ayarlar.GizliMi(k) ? UygulamaAnahtari.Coz(v, k) ?? "" : JsonNode.Parse(v);
            return o;
        }
    }

    public void AyarYaz(JsonObject ayar)
    {
        lock (_k)
            foreach (var (k, v) in ayar)
            {
                if (!Ayarlar.GizliMi(k)) { Ham[k] = v?.ToJsonString() ?? "null"; continue; }
                var d = Ayarlar.DegerMetni(v).Trim();
                if (d.Length > 0) Ham[k] = UygulamaAnahtari.Sifrele(d, k); else Ham.Remove(k);
            }
    }

    public void LogEkle(DateTime zaman, string kaynak, string mesaj)
    { lock (_k) Satirlar.Add((zaman, kaynak, UygulamaAnahtari.Sifrele(mesaj, "gunluk"))); }

    public List<string> LogGunleri()
    { lock (_k) return Satirlar.Select(x => x.zaman.ToString("yyyy-MM-dd", Py.CI)).Distinct().OrderByDescending(x => x, StringComparer.Ordinal).ToList(); }

    public string LogOku(string gun)
    {
        lock (_k)
        {
            var l = Satirlar.Where(x => x.zaman.ToString("yyyy-MM-dd", Py.CI) == gun)
                .Select(x => $"{x.zaman:HH:mm:ss} [{x.kaynak}] {UygulamaAnahtari.Coz(x.sifreli, "gunluk") ?? "[çözülemeyen satır]"}\n").ToList();
            return l.Count > 0 ? string.Concat(l) : null;
        }
    }

    public int LogTemizle(DateTime simdi, int gun)
    { lock (_k) return Satirlar.RemoveAll(x => x.zaman < simdi.Date.AddDays(-gun)); }

    public void ImhaEkle(JsonObject kayit) { lock (_k) Imha.Add(kayit.ToJsonString()); }
    public List<JsonObject> ImhaOku() { lock (_k) return Imha.Select(x => (JsonObject)JsonNode.Parse(x)).ToList(); }
    public string ImhaYeri => "bellek";
}

/// <summary>Etkin depo ve dosya → PostgreSQL taşıması.</summary>
public static class Depo
{
    public static readonly DosyaDepo Dosya = new();
    static volatile IDepo _etkin = Dosya;

    /// <summary>Şu an kullanılan depo (PostgreSQL hazır değilse dosya).</summary>
    public static IDepo Etkin => _etkin;
    public static bool PgMi => _etkin is PgDepo;

    /// <summary>YALNIZCA test: etkin depoyu değiştirir (null: dosya).</summary>
    internal static void Ayarla(IDepo d) => _etkin = d ?? Dosya;

    /// <summary>%LOCALAPPDATA%\UrunResimIndirici (URUN_YEREL_KOK ile değiştirilebilir): PostgreSQL, uygulama anahtarı.</summary>
    public static string YerelKok
    {
        get
        {
            var o = Environment.GetEnvironmentVariable("URUN_YEREL_KOK");
            if (!string.IsNullOrWhiteSpace(o)) return o;
            var yerel = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrEmpty(yerel)) yerel = Path.GetTempPath();
            return Path.Combine(yerel, "UrunResimIndirici");
        }
    }

    /// <summary>Arayüzün userData klasörü (VERI_KLASORU), yoksa <see cref="YerelKok"/>: ayarlar.json ve imha_kaydi.txt.</summary>
    public static string VeriKok
    {
        get
        {
            var k = Environment.GetEnvironmentVariable("VERI_KLASORU");
            return string.IsNullOrWhiteSpace(k) ? YerelKok : k;
        }
    }

    // ------------------------------------------------------------------ ayarlar (komutlar)
    public static JsonObject AyarOku()
    {
        JsonObject o;
        try { o = Etkin.AyarOku(); }
        catch (Exception e) when (Etkin != Dosya)
        {
            Gunluk.Yaz($"Uyarı: ayarlar veritabanından okunamadı ({e.GetType().Name}); dosyadaki kopya kullanılıyor.");
            o = Dosya.AyarOku();
        }
        foreach (var (k, v) in o) if (Ayarlar.GizliMi(k)) Gunluk.GizliEkle(Ayarlar.DegerMetni(v));
        return o;
    }

    /// <summary>Ayarları etkin depoya ve her zaman dosya kopyasına (yedek mod için) yazar. Gizliler iki yerde de şifreli.</summary>
    public static JsonObject AyarYaz(JsonObject ayar)
    {
        var yeni = (JsonObject)ayar.DeepClone();
        yeni[Ayarlar.ZamanAlani] = Ayarlar.SimdiDamga();
        foreach (var (k, v) in yeni) if (Ayarlar.GizliMi(k)) Gunluk.GizliEkle(Ayarlar.DegerMetni(v));
        Dosya.AyarYaz(yeni);
        if (Etkin != Dosya)
            try { Etkin.AyarYaz(yeni); }
            catch (Exception e)
            {
                // Dosya kopyası daha yeni kalır: veritabanı yeniden açılınca oraya taşınır
                Gunluk.Yaz($"Uyarı: ayarlar veritabanına yazılamadı ({e.GetType().Name}); dosyaya yazıldı, sonra taşınacak.");
            }
        return AyarOku();
    }

    // ------------------------------------------------------------------ PostgreSQL'e geçiş
    /// <summary>
    /// PostgreSQL deposunu hazırlar (şema göçleri), bekleyen dosya verisini taşır ve etkin depo yapar.
    /// Olmazsa dosya modunda kalınır (false). Hiçbir dosya, verisi veritabanına yazılmadan silinmez.
    /// </summary>
    public static bool PgyeGec(PgDepo pg, Action<string> log)
    {
        try
        {
            pg.Hazirla();
            // 1) Ayarlar: dosyadaki daha yeniyse (dosya modunda değişmişse) veritabanına
            var dosya = Dosya.AyarOku();
            var pgZaman = pg.AyarZamani();
            var dZaman = Ayarlar.Zaman(dosya);
            if (dosya.Count > 0 && (pgZaman == null || string.CompareOrdinal(dZaman, pgZaman) > 0))
            {
                if (dZaman.Length == 0) dosya[Ayarlar.ZamanAlani] = Ayarlar.SimdiDamga();
                pg.AyarYaz(dosya);
                log("Ayarlar veritabanına taşındı (API anahtarları şifreli).");
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            log($"Uyarı: veritabanı hazırlanamadı ({Kisa(e)}); dosya modunda devam ediliyor.");
            return false;
        }
        _etkin = pg;
        // 2) Bekleyen imha kaydı ve günlük dosyaları (bir sorun olursa dosyalar yerinde kalır, sonraki açılışta tekrar denenir)
        try
        {
            int n = pg.ImhaDosyasiniTasi(Kvkk.KayitYolu);
            if (n > 0) log($"İmha kaydı veritabanına taşındı ({n} satır).");
        }
        catch (Exception e) when (e is not OperationCanceledException) { log($"Uyarı: imha kaydı taşınamadı ({Kisa(e)}); dosyada kalıyor."); }
        try
        {
            var (dosyaSayisi, satir) = pg.GunlukDosyalariniTasi(Gunluk.TumKlasorler());
            if (dosyaSayisi > 0) log($"{dosyaSayisi} şifreli günlük dosyası ({satir} satır) veritabanına taşındı, dosyalar silindi.");
        }
        catch (Exception e) when (e is not OperationCanceledException) { log($"Uyarı: günlük dosyaları taşınamadı ({Kisa(e)}); dosyada kalıyor."); }
        try
        {
            int silinen = pg.LogTemizle(DateTime.Now, Gunluk.SaklamaGun);
            if (silinen > 0) log($"Günlük: {Gunluk.SaklamaGun} günden eski {silinen} satır silindi (KVKK).");
        }
        catch (Exception e) when (e is not OperationCanceledException) { log($"Uyarı: eski günlükler silinemedi ({Kisa(e)})."); }
        return true;
    }

    /// <summary>Veritabanı kapanırken: kuyruktaki günlükler yazılır, depo dosyaya döner.</summary>
    public static void DosyayaDon()
    {
        var eski = _etkin;
        _etkin = Dosya;
        if (eski is IDisposable d) try { d.Dispose(); } catch { }
    }

    static string Kisa(Exception e)
    {
        var m = e is HataMesaji ? e.Message : $"{e.GetType().Name}: {e.Message}";
        return m.Length > 200 ? m[..200] : m;
    }
}
