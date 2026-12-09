using System.Text.RegularExpressions;

namespace UrunMotor;

/// <summary>
/// Önceki firmadan kalan dosyaların toplu temizliği.
///  - Firma çıktıları: &lt;Firmalar&gt;\&lt;Firma&gt;\ altındaki üretilmiş .sql, siparismatik.db kopyası, product-images,
///    menu.xlsx, liste.txt …
///  - Geçici klasörler: %TEMP%\menu_pdf_* (PDF sayfaları) ve %TEMP%\menu_* (açılmış zip'ler).
/// Hiçbir zaman dokunulmayanlar: ortak resim kütüphanesi (Urun_Resimleri), POS programının canlı veritabanı,
/// -wal / -shm / -journal dosyaları, *.yedek* yedekleri ve siparismatik-pro veri klasörü.
/// </summary>
public static class Temizlik
{
    public sealed record Oge(string Yol, string Tur, long Boyut, DateTime Tarih, string Firma);

    static readonly Regex PdfGecici = new(@"^menu_pdf_[0-9a-f]{8}$", RegexOptions.CultureInvariant);
    static readonly Regex ZipGecici = new(@"^menu_[0-9a-f]{10}$", RegexOptions.CultureInvariant);
    static readonly string[] CiktiUzanti = { ".sql", ".db", ".xlsx", ".txt", ".zip", ".csv" };
    static readonly string[] CanliEk = { "-wal", "-shm", "-journal" };

    /// <summary>Bu dosya/klasör ne olursa olsun listelenmez ve silinmez.</summary>
    public static bool Korunan(string yol)
    {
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

    static bool AltindaMi(string yol, string kok)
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
            ".sql" => "sql", ".db" => "pro_db", ".xlsx" or ".csv" => "excel", ".txt" => "liste", ".zip" => "zip", _ => "dosya",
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
                var tur = PdfGecici.IsMatch(ad) ? "gecici_pdf" : ZipGecici.IsMatch(ad) ? "gecici_zip" : null;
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
                Imha(y, OperatingSystem.IsWindows() ? ImhaYontemi.CopKutusu : ImhaYontemi.Kalici);
                silinen.Add(y);
                bosalan += o.Boyut;
                if (o.Firma.Length > 0) firmaKlasorleri.Add(Path.GetDirectoryName(y));
                log($"  ✓ silindi: {y}");
            }
            catch (Exception e) { hatali.Add(y); log($"  ✗ silinemedi: {y} ({e.Message})"); }
        }
        // İçi boşalan firma klasörü de kaldırılır (başka dosya varsa kalır)
        foreach (var k in firmaKlasorleri)
            try { if (Directory.Exists(k) && !Directory.EnumerateFileSystemEntries(k).Any()) Directory.Delete(k); } catch { }
        return new Sonuc(silinen, hatali, bosalan, OperatingSystem.IsWindows());
    }

    /// <summary>İmha yöntemi. İleride (saklama süresi / şifreli arşiv) başka yöntemler buraya eklenir.</summary>
    public enum ImhaYontemi { CopKutusu, Kalici }

    /// <summary>
    /// Tek silme noktası: temizlikteki her silme buradan geçer. Saklama süresi, imha kaydı ya da kripto-imha
    /// eklenecekse bu işlev genişletilir.
    /// </summary>
    public static void Imha(string yol, ImhaYontemi yontem)
    {
        if (Korunan(yol)) throw new InvalidOperationException("Korunan dosya silinemez: " + yol);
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
        if (Directory.Exists(yol)) Directory.Delete(yol, true);
        else File.Delete(yol);
    }
}
