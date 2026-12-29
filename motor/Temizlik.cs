using System.Text.RegularExpressions;

namespace UrunMotor;

/// <summary>
/// Önceki firmadan kalan dosyaların toplu temizliği.
///  - Firma çıktıları: &lt;Firmalar&gt;\&lt;Firma&gt;\ altındaki üretilmiş .sql, siparismatik.db kopyası, product-images,
///    menu.xlsx, liste.txt …
///  - Geçici klasörler: %TEMP%\menu_pdf_* (PDF sayfaları), %TEMP%\menu_* (açılmış zip'ler) ve %TEMP%\dbresim_*
///    (ürün resimleri okunurken yarıda kalmış Pro veritabanı kopyası).
/// Hiçbir zaman dokunulmayanlar: ortak resim kütüphanesi (Urun_Resimleri), POS programının canlı veritabanı
/// (ayarlarda seçili Pro veritabanı / SQL yedekleri dahil), -wal / -shm / -journal dosyaları, *.yedek* yedekleri
/// (hem .yedek-yyyyMMdd-HHmmss hem eski .yedek_ adları) ve siparismatik-pro veri klasörü.
/// Tüm silmeler tek noktadan, <see cref="Imha"/> üzerinden geçer (KVKK saklama süresi imhası da).
/// </summary>
public static class Temizlik
{
    public sealed record Oge(string Yol, string Tur, long Boyut, DateTime Tarih, string Firma);

    static readonly Regex PdfGecici = new(@"^menu_pdf_[0-9a-f]{8}$", RegexOptions.CultureInvariant);
    static readonly Regex ZipGecici = new(@"^menu_[0-9a-f]{10}$", RegexOptions.CultureInvariant);
    static readonly string[] CiktiUzanti = { ".sql", ".db", ".xlsx", ".txt", ".zip", ".csv", Arsiv.Uzanti };
    static readonly string[] CanliEk = { "-wal", "-shm", "-journal" };

    static StringComparison YolKarsilastir => OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Arayüzün her temizlik / KVKK komutunda gönderdiği yollar:
    ///  - canlı: ayarlarda seçili Pro veritabanı (POS programının veritabanı). Bu dosyaya, yan dosyalarına ve yedeklerine
    ///    HİÇBİR işlem (temizlik, şifreleme, imha) dokunmaz.
    ///  - kaynak: müşterinin seçili SQL yedekleri (sql / satış). Temizlikte "çıktı" diye listelenmez ve silinmez; firma
    ///    arşivinin içindeyseler müşteri verisi sayılır ve KVKK şifreleme / imhasına tabidir.
    /// </summary>
    static readonly HashSet<string> _canli = new(StringComparer.OrdinalIgnoreCase);
    static readonly HashSet<string> _kaynak = new(StringComparer.OrdinalIgnoreCase);

    public static void CanliYollariAyarla(IEnumerable<string> canli, IEnumerable<string> kaynak = null)
    {
        static void Doldur(HashSet<string> h, IEnumerable<string> l)
        {
            h.Clear();
            foreach (var y in l ?? Array.Empty<string>())
                if (!string.IsNullOrWhiteSpace(y)) try { h.Add(Path.GetFullPath(y)); } catch { }
        }
        lock (_canli) { Doldur(_canli, canli); Doldur(_kaynak, kaynak); }
    }

    static bool Eslesir(HashSet<string> h, string yol)
    {
        string tam;
        try { tam = Path.GetFullPath(yol); } catch { return true; }
        lock (_canli)
            foreach (var c in h)
                if (string.Equals(tam, c, YolKarsilastir) || tam.StartsWith(c + "-", YolKarsilastir) || tam.StartsWith(c + ".yedek", YolKarsilastir))
                    return true;
        return false;
    }

    /// <summary>Yol, ayarlardaki canlı Pro veritabanı ya da onun -wal/-shm/-journal/.yedek* dosyası mı?</summary>
    public static bool CanliMi(string yol) => Eslesir(_canli, yol);

    /// <summary>Yol, ayarlarda seçili müşteri SQL yedeği (kaynak döküm) mü? (.enc hali dahil)</summary>
    public static bool KaynakMi(string yol)
    {
        if (Eslesir(_kaynak, yol)) return true;
        return yol.EndsWith(Arsiv.Uzanti, StringComparison.OrdinalIgnoreCase) && Eslesir(_kaynak, yol[..^Arsiv.Uzanti.Length]);
    }

    // ------------------------------------------------------------------ uygulamanın kendi geçici dosyaları
    static readonly Regex CozulmusGunluk = new(@"^urun_log_\d{4}-\d{2}-\d{2}\.txt$", RegexOptions.CultureInvariant);
    static readonly Regex KolajGecici = new(@"^urun_kolaj_[0-9a-f]{32}\.jpg$", RegexOptions.CultureInvariant);

    /// <summary>"Günlüğü aç" düğmesinin %TEMP%'e çözdüğü DÜZ günlükler (dükkân adları geçebilir, KVKK): açılışta ve kapanışta silinir.</summary>
    public static int CozulmusGunlukleriSil(string gecici = null)
    {
        int n = 0;
        try
        {
            foreach (var f in Directory.GetFiles(gecici ?? Path.GetTempPath(), "urun_log_*.txt"))
                if (CozulmusGunluk.IsMatch(Path.GetFileName(f))) try { File.Delete(f); n++; } catch { }
        }
        catch { }
        return n;
    }

    /// <summary>
    /// Açılışta, %TEMP%'te unutulmuş kendi geçici dosyalarımız. Yalnızca adı uygulamanın verdiği kalıba birebir uyanlar silinir:
    /// çözülmüş günlükler (hemen), yarıda kalmış Pro veritabanı kopyası dbresim_* (müşteri verisi, 1 saatten eskiyse),
    /// açılmış zip / PDF sayfaları, Tek Resim önizlemeleri ve kolajlar (2 günden eskiyse).
    /// </summary>
    public static int EskiGecicileriSil(string gecici = null)
    {
        gecici ??= Path.GetTempPath();
        int n = CozulmusGunlukleriSil(gecici);
        static bool Eski(DateTime utc, int saat) => utc < DateTime.UtcNow.AddHours(-saat);
        try
        {
            foreach (var d in Directory.GetDirectories(gecici))
            {
                var ad = Path.GetFileName(d);
                int saat = DbResim.GeciciMi(ad) ? 1 : PdfGecici.IsMatch(ad) || ZipGecici.IsMatch(ad) ? 48 : 0;
                if (saat == 0 || !Eski(Directory.GetLastWriteTimeUtc(d), saat)) continue;
                try { KlasorSil(d); n++; } catch { }
            }
            var tek = Path.Combine(gecici, "urun_tek_resim");
            foreach (var f in Directory.GetFiles(gecici, "urun_kolaj_*.jpg").Where(f => KolajGecici.IsMatch(Path.GetFileName(f)))
                         .Concat(Directory.Exists(tek) ? Directory.GetFiles(tek) : Array.Empty<string>()))
                try { if (Eski(File.GetLastWriteTimeUtc(f), 48)) { File.Delete(f); n++; } } catch { }
        }
        catch { }
        return n;
    }

    /// <summary>Klasörü içindekilerle siler; salt okunur dosya varsa özniteliği kaldırıp bir kez daha dener.</summary>
    static void KlasorSil(string yol)
    {
        try { Directory.Delete(yol, true); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            foreach (var f in Klasor.TumDosyalar(yol)) try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            Directory.Delete(yol, true);
        }
    }

    /// <summary>Bu dosya/klasör ne olursa olsun listelenmez ve silinmez.</summary>
    public static bool Korunan(string yol)
    {
        if (CanliMi(yol) || KaynakMi(yol)) return true;
        var ad = Path.GetFileName(yol.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).ToLowerInvariant();
        if (CanliEk.Any(ad.EndsWith)) return true;                          // SQLite yan dosyaları
        if (ad.Contains(".yedek")) return true;                              // *.db.yedek_…, demo temizliği yedekleri
        var parcalar = Path.GetFullPath(yol).ToLowerInvariant().Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (parcalar.Contains("siparismatik-pro")) return true;              // Pro'nun canlı veri klasörü
        if (parcalar.Contains("urun_resimleri")) return true;                // ortak resim kütüphanesi
        if (ad.EndsWith(".db", StringComparison.Ordinal))
            foreach (var e in CanliEk)
                if (File.Exists(yol + e)) return true;                       // yanında -wal/-shm varsa açık / canlı olabilir
        return false;
    }

    /// <summary>
    /// KVKK imhasında arşiv içindeki yedeklerin, -wal/-shm dosyalarının ve arşivdeki kaynak dökümlerin de işlenebilmesi
    /// için daha dar koruma: canlı Pro veritabanı ve siparismatik-pro klasörü yine asla.
    /// </summary>
    public static bool ArsivdeKorunan(string yol)
    {
        if (CanliMi(yol)) return true;
        var parcalar = Path.GetFullPath(yol).ToLowerInvariant().Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parcalar.Contains("siparismatik-pro");
    }

    internal static bool AltindaMi(string yol, string kok)
    {
        if (string.IsNullOrWhiteSpace(kok)) return false;
        var a = Path.GetFullPath(yol).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var k = Path.GetFullPath(kok).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return a.StartsWith(k, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    static long KlasorBoyutu(string d)
    {
        long n = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(d, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                try { n += new FileInfo(f).Length; } catch { }
        }
        catch { }
        return n;
    }

    static string Tur(string dosya)
    {
        var u = Path.GetExtension(dosya).ToLowerInvariant();
        return u switch
        {
            ".sql" => "sql", ".db" => "pro_db", ".xlsx" or ".csv" => "excel", ".txt" => "liste", ".zip" => "zip", Arsiv.Uzanti => "sifreli", _ => "dosya",
        };
    }

    /// <summary>Silinebilecek kalıntıları listeler. gecici: geçici klasör (boşsa sistemin %TEMP%'i).</summary>
    public static List<Oge> Tara(string firmalar, string kutuphane, string gecici = null)
    {
        var sonuc = new List<Oge>();
        bool Uygun(string y) => !Korunan(y) && !AltindaMi(y, kutuphane) && !(Directory.Exists(y) && !string.IsNullOrWhiteSpace(kutuphane) && AltindaMi(kutuphane, y));

        if (!string.IsNullOrWhiteSpace(firmalar) && Directory.Exists(firmalar))
        {
            foreach (var firmaKlasor in Directory.GetDirectories(firmalar).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
            {
                var firma = Path.GetFileName(firmaKlasor);
                if (firma.StartsWith('.') || !Uygun(firmaKlasor)) continue;
                foreach (var f in Directory.GetFiles(firmaKlasor))
                {
                    if (Path.GetFileName(f).StartsWith('.')) continue;     // .anahtar, .arsiv.json … (anahtar ayrıca kripto-imha edilir)
                    if (!CiktiUzanti.Contains(Path.GetExtension(f).ToLowerInvariant()) || !Uygun(f)) continue;
                    var fi = new FileInfo(f);
                    sonuc.Add(new Oge(fi.FullName, Tur(f), fi.Length, fi.LastWriteTime, firma));
                }
                var resimler = Path.Combine(firmaKlasor, "product-images");
                if (Directory.Exists(resimler) && Uygun(resimler))
                    sonuc.Add(new Oge(Path.GetFullPath(resimler), "pro_resimler", KlasorBoyutu(resimler), Directory.GetLastWriteTime(resimler), firma));
            }
        }

        gecici = string.IsNullOrWhiteSpace(gecici) ? Path.GetTempPath() : gecici;
        if (Directory.Exists(gecici))
            foreach (var d in Directory.GetDirectories(gecici))
            {
                var ad = Path.GetFileName(d);
                var tur = PdfGecici.IsMatch(ad) ? "gecici_pdf" : ZipGecici.IsMatch(ad) ? "gecici_zip" : DbResim.GeciciMi(ad) ? "gecici_db" : null;
                if (tur == null || !Uygun(d)) continue;
                sonuc.Add(new Oge(Path.GetFullPath(d), tur, KlasorBoyutu(d), Directory.GetLastWriteTime(d), ""));
            }
        return sonuc;
    }

    public sealed record Sonuc(List<string> Silinen, List<string> Hatali, long Bosalan, bool CopKutusu);

    /// <summary>
    /// Seçilenleri siler. Güvenlik: yalnızca aynı tarama sonucunda listelenen yollar silinir (dışarıdan gelen başka
    /// bir yol yok sayılır). Windows'ta Geri Dönüşüm Kutusu'na gönderilir.
    /// </summary>
    public static Sonuc Yap(IEnumerable<string> secilen, string firmalar, string kutuphane, string gecici = null, Action<string> log = null)
    {
        log ??= _ => { };
        var izinli = Tara(firmalar, kutuphane, gecici).ToDictionary(o => o.Yol, o => o,
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        var silinen = new List<string>(); var hatali = new List<string>(); long bosalan = 0;
        var firmaKlasorleri = new HashSet<string>();
        foreach (var y0 in secilen.Distinct())
        {
            string y;
            try { y = Path.GetFullPath(y0); } catch { hatali.Add(y0); continue; }
            if (!izinli.TryGetValue(y, out var o) || Korunan(y)) { log($"  atlandı (listede yok ya da korunuyor): {y0}"); hatali.Add(y0); continue; }
            try
            {
                // Şifreli arşiv dosyası çöp kutusuna gitse de anahtarı aşağıda imha edilince okunamaz
                Imha(y, OperatingSystem.IsWindows() ? ImhaYontemi.CopKutusu : ImhaYontemi.Kalici);
                silinen.Add(y);
                bosalan += o.Boyut;
                if (o.Firma.Length > 0) firmaKlasorleri.Add(Path.GetDirectoryName(y));
                log($"  ✓ silindi: {y}");
            }
            catch (Exception e) { hatali.Add(y); log($"  ✗ silinemedi: {y} ({e.Message})"); }
        }
        foreach (var k in firmaKlasorleri)
        {
            try
            {
                // Firmada şifreli dosya kalmadıysa anahtarı da kripto-imha edilir (çöp kutusundaki .enc'ler açılamaz olur)
                if (Directory.Exists(k) && File.Exists(Arsiv.AnahtarYolu(k)) && !Directory.EnumerateFiles(k, "*" + Arsiv.Uzanti).Any())
                {
                    Imha(Arsiv.AnahtarYolu(k), ImhaYontemi.KriptoImha, firmalar);
                    var meta = Path.Combine(k, Arsiv.MetaDosyasi);
                    if (File.Exists(meta)) Imha(meta, ImhaYontemi.Kalici, firmalar);
                    log("  ✓ firmanın arşiv anahtarı imha edildi");
                }
            }
            catch (Exception e) { log($"  ✗ anahtar imha edilemedi ({e.GetType().Name})"); }
            // İçi boşalan firma klasörü de kaldırılır (başka dosya varsa kalır)
            try { if (Directory.Exists(k) && !Directory.EnumerateFileSystemEntries(k).Any()) Imha(k, ImhaYontemi.Kalici, firmalar); } catch { }
        }
        return new Sonuc(silinen, hatali, bosalan, OperatingSystem.IsWindows());
    }

    /// <summary>İmha yöntemi: Geri Dönüşüm Kutusu (yalnızca Windows'ta, elle temizlik), kalıcı silme, kripto-imha
    /// (anahtar dosyası: üzerine rastgele veri yazılıp silinir).</summary>
    public enum ImhaYontemi { CopKutusu, Kalici, KriptoImha }

    /// <summary>
    /// TEK SİLME NOKTASI: temizlik (temizlik_yap) ve KVKK saklama süresi imhasındaki her silme buradan geçer.
    ///  - <paramref name="arsivKoku"/> boşsa (elle temizlik): <see cref="Korunan"/> kuralları; yedekler, -wal/-shm ve canlı db asla.
    ///  - <paramref name="arsivKoku"/> verilmişse (KVKK imhası): yol bu firma arşivi kökünün İÇİNDE olmalıdır; arşivdeki
    ///    yedekler ve -wal/-shm silinebilir ama canlı / seçili dosyalar ve siparismatik-pro klasörü yine asla.
    /// </summary>
    public static void Imha(string yol, ImhaYontemi yontem, string arsivKoku = null)
    {
        if (string.IsNullOrWhiteSpace(arsivKoku))
        {
            if (Korunan(yol)) throw new InvalidOperationException("Korunan dosya silinemez: " + yol);
        }
        else
        {
            var tam = Path.GetFullPath(yol).TrimEnd(Path.DirectorySeparatorChar);
            var kok = Path.GetFullPath(arsivKoku).TrimEnd(Path.DirectorySeparatorChar);
            if (string.Equals(tam, kok, YolKarsilastir) || !AltindaMi(tam, kok))
                throw new InvalidOperationException("Firma arşivi dışındaki bir yol imha edilemez.");
            if (ArsivdeKorunan(tam)) throw new InvalidOperationException("Korunan dosya silinemez.");
        }
        if (yontem == ImhaYontemi.KriptoImha)
        {
            if (File.Exists(yol))
            {
                try
                {
                    File.SetAttributes(yol, FileAttributes.Normal);
                    var boy = Math.Max(64L, new FileInfo(yol).Length);
                    using (var f = new FileStream(yol, FileMode.Open, FileAccess.Write, FileShare.None))
                    {
                        f.Write(System.Security.Cryptography.RandomNumberGenerator.GetBytes((int)Math.Min(boy, 1 << 16)));
                        f.Flush(true);
                    }
                }
                catch (IOException) { }
                File.Delete(yol);
            }
            return;
        }
        if (yontem == ImhaYontemi.CopKutusu && OperatingSystem.IsWindows())
        {
            if (Directory.Exists(yol))
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(yol, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            else
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(yol, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            return;
        }
        if (Directory.Exists(yol)) KlasorSil(yol);
        else if (File.Exists(yol))
        {
            try { File.SetAttributes(yol, FileAttributes.Normal); } catch { }
            File.Delete(yol);
        }
    }
}
