using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace UrunMotor;

/// <summary>
/// Müşterinin mevcut veritabanındaki ürün resimlerini çıkarır ve ürün resmi bulmada ilk sırada kullanır.
/// Desteklenen üç biçim:
///   1) POS SQL yedeği (MySQL dump): tbl_urun.urunresim, tbl_urunkategori.kategoriresim — ham JPEG/PNG (X'..' / 0x..)
///   2) Satış SQL yedeği: tbl_hizlikategoriurun.hizliurunresim — JPEG'in base64 metni (X'2F396A2F…' = "/9j/…")
///   3) Pro SQLite (siparismatik.db): products/categories.image — resim dosyasının yolu (product-images klasörü)
/// Genel kural: ad sütunu + blob/resim sütunu olan her tablodan "ad → resim" çifti alınır.
/// Çıkan resimler Belgeler\UrunResimIndirici\Veritabani_Resimleri\&lt;Ad&gt;.jpg olarak saklanır (yalnızca ürün adı ve
/// resmi; müşteri, sipariş vb. kişisel veriler okunmaz/yazılmaz). Canlı Pro veritabanı açılmaz: geçici kopyası okunur.
/// </summary>
public static class DbResim
{
    public static string Klasor =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "UrunResimIndirici", "Veritabani_Resimleri");

    public sealed record Sonuc(string Dosya, string Bicim, int Bulunan, int Kaydedilen, int Atlanan);

    // Kişisel veri tutan tablolar hiç okunmaz
    static readonly Regex KisiselTablo = new(@"musteri|member|adres|siparis|order|payment|odeme|eleman|user|personel|ayar|setting|firma|sms|vardiya|shift",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex AdSutunu = new(@"^(?:\w*urun_?ad[ıi]?|\w*kategori_?ad[ıi]?|ad[ıi]?|isim|name|urun_?isim)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex ResimSutunu = new(@"resim|image|foto|picture|gorsel", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    static readonly Regex Insert = new(@"^INSERT\s+INTO\s+`?(\w+)`?\s*(?:\(([^)]*)\))?\s*VALUES\s*(.*?);?\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// <summary>Bir dosyadan (SQL yedeği ya da Pro .db) ad→resim çiftleri.</summary>
    public static List<(string ad, byte[] resim)> Oku(string yol, out string bicim, Action<string> log = null)
    {
        if (!File.Exists(yol)) throw new HataMesaji("Dosya bulunamadı: " + yol);
        var bas = new byte[16];
        using (var f = new FileStream(yol, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) f.ReadExactly(bas, 0, Math.Min(16, (int)Math.Min(16, f.Length)));
        if (Encoding.ASCII.GetString(bas).StartsWith("SQLite format 3", StringComparison.Ordinal))
        {
            bicim = "Pro (SQLite)";
            return SqliteOku(yol, log);
        }
        bicim = "SQL yedeği";
        var (dump, _) = Sql.DumpOku(yol);
        if (dump.Contains("tbl_hizlikategoriurun", StringComparison.OrdinalIgnoreCase)) bicim = "Satış SQL yedeği";
        return DumpCoz(dump, log);
    }

    // ---------------------------------------------------------------- MySQL dump
    public static List<(string ad, byte[] resim)> DumpCoz(string dump, Action<string> log = null)
    {
        var sonuc = new List<(string, byte[])>();
        var sutunOnbellek = new Dictionary<string, List<Sutun>>(StringComparer.OrdinalIgnoreCase);
        foreach (var satir in dump.Split('\n'))
        {
            var bs = satir.TrimStart();
            if (!bs.StartsWith("INSERT", StringComparison.OrdinalIgnoreCase)) continue;
            var m = Insert.Match(bs);
            if (!m.Success) continue;
            var tablo = m.Groups[1].Value;
            if (KisiselTablo.IsMatch(tablo)) continue;
            if (!sutunOnbellek.TryGetValue(tablo, out var sutunlar))
            {
                try { sutunlar = Sql.SutunlariBul(dump, tablo); } catch (HataMesaji) { sutunlar = new(); }
                sutunOnbellek[tablo] = sutunlar;
            }
            var adlar = m.Groups[2].Success && m.Groups[2].Value.Trim().Length > 0
                ? m.Groups[2].Value.Split(',').Select(x => x.Trim().Trim('`')).ToList()
                : sutunlar.Select(x => x.Ad).ToList();
            int adI = SutunSec(adlar, sutunlar, ad: true), resimI = SutunSec(adlar, sutunlar, ad: false);
            if (adI < 0 || resimI < 0) continue;
            foreach (var demet in Sql.DemetleriAyir(m.Groups[3].Value))
            {
                var alanlar = Sql.AlanlariAyir(demet);
                if (alanlar.Count <= Math.Max(adI, resimI)) continue;
                var ad = MetinDeger(alanlar[adI]);
                var resim = ResimBaytlari(IkiliDeger(alanlar[resimI]));
                if (!string.IsNullOrWhiteSpace(ad) && resim != null) sonuc.Add((ad.Trim(), resim));
            }
        }
        return sonuc;
    }

    static int SutunSec(List<string> adlar, List<Sutun> sutunlar, bool ad)
    {
        string Tip(string a) => sutunlar?.FirstOrDefault(s => s.Ad.Equals(a, StringComparison.OrdinalIgnoreCase))?.Tip ?? "";
        // Ad: "kategori" geçmeyen ad sütunu önce (tbl_urun'da urunkategoriad değil urunad)
        foreach (var kategoriliOlur in new[] { false, true })
            for (int i = 0; i < adlar.Count; i++)
            {
                var a = adlar[i]; var t = Tip(a);
                if (ad)
                {
                    if (AdSutunu.IsMatch(a) && !ResimSutunu.IsMatch(a) && (kategoriliOlur || !a.Contains("kategori", StringComparison.OrdinalIgnoreCase))
                        && (t.Length == 0 || t.Contains("char") || t.Contains("text"))) return i;
                }
                else if (ResimSutunu.IsMatch(a) && (t.Length == 0 || t.Contains("blob") || t.Contains("binary") || t.Contains("text"))) return i;
            }
        // ad sütunu bulunamadıysa "…ad" ile biten ilk metin sütunu (ör. hizliurunad)
        if (ad)
            for (int i = 0; i < adlar.Count; i++)
                if (Regex.IsMatch(adlar[i], @"ad[ıi]?$|name$", RegexOptions.IgnoreCase) && !ResimSutunu.IsMatch(adlar[i])
                    && !Regex.IsMatch(adlar[i], @"kategoriad$", RegexOptions.IgnoreCase)) return i;
        return -1;
    }

    /// <summary>SQL değerini metne çevirir: 'x', CONVERT(0x.. USING utf8), X'..', 0x.., NULL.</summary>
    public static string MetinDeger(string v)
    {
        v = (v ?? "").Trim();
        if (v.Length == 0 || v.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return null;
        var cm = Regex.Match(v, @"^CONVERT\s*\(\s*(?:0x([0-9a-f]*)|X'([0-9a-f]*)')\s+USING\s+\w+\s*\)$", RegexOptions.IgnoreCase);
        if (cm.Success) return Encoding.UTF8.GetString(Convert.FromHexString(cm.Groups[1].Success && cm.Groups[1].Length > 0 ? cm.Groups[1].Value : cm.Groups[2].Value));
        var b = IkiliDeger(v);
        if (b != null && !v.StartsWith('\'')) return Encoding.UTF8.GetString(b);
        if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') return Sql.Coz(v[1..^1]);
        return v;
    }

    /// <summary>SQL değerini baytlara çevirir: X'..' / 0x.. / '…' (base64 metin olabilir).</summary>
    public static byte[] IkiliDeger(string v)
    {
        v = (v ?? "").Trim();
        if (v.Length == 0 || v.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return null;
        try
        {
            if ((v.StartsWith("X'", StringComparison.OrdinalIgnoreCase)) && v.EndsWith('\'')) return Convert.FromHexString(v[2..^1]);
            if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return Convert.FromHexString(v[2..]);
        }
        catch (FormatException) { return null; }
        if (v.Length >= 2 && v[0] == '\'' && v[^1] == '\'') return Encoding.Latin1.GetBytes(Sql.Coz(v[1..^1]));
        return null;
    }

    /// <summary>Ham resim ya da resmin base64 metni (data: önekli olabilir) → çözülebilen resim baytları; değilse null.</summary>
    public static byte[] ResimBaytlari(byte[] b)
    {
        if (b == null || b.Length < 16) return null;
        if (GecerliResim(b)) return b;
        // base64 metin mi? (Satış programı: "/9j/…")
        var s = Encoding.ASCII.GetString(b).Trim();
        var i = s.IndexOf("base64,", StringComparison.OrdinalIgnoreCase);
        if (s.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && i > 0) s = s[(i + 7)..];
        if (Regex.IsMatch(s, @"^[A-Za-z0-9+/=\r\n]+$"))
            try { var c = Convert.FromBase64String(s); if (GecerliResim(c)) return c; } catch (FormatException) { }
        return null;
    }

    static bool GecerliResim(byte[] b)
    {
        bool imza = (b[0] == 0xFF && b[1] == 0xD8) || (b[0] == 0x89 && b[1] == 0x50) || (b[0] == 'G' && b[1] == 'I') ||
                    (b[0] == 'R' && b[1] == 'I' && b.Length > 12 && b[8] == 'W') || (b[0] == 'B' && b[1] == 'M');
        if (!imza) return false;
        try { using var r = Resim.Coz(b); return r != null && r.Width >= 16 && r.Height >= 16; } catch { return false; }
    }

    // ---------------------------------------------------------------- Pro SQLite
    static List<(string ad, byte[] resim)> SqliteOku(string yol, Action<string> log)
    {
        // Canlı veritabanına dokunmamak için geçici kopya (+ -wal) okunur
        var gecici = Path.Combine(Path.GetTempPath(), "dbresim_" + Guid.NewGuid().ToString("N")[..8] + ".db");
        Kopyala(yol, gecici);
        if (File.Exists(yol + "-wal")) Kopyala(yol + "-wal", gecici + "-wal");
        var sonuc = new List<(string, byte[])>();
        var klasorler = new List<string>
        {
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(yol)) ?? "", "product-images"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "siparismatik-pro", "product-images"),
        };
        try
        {
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = gecici, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
            c.Open();
            var tablolar = new List<string>();
            using (var k = c.CreateCommand())
            {
                k.CommandText = "SELECT name FROM sqlite_master WHERE type='table'";
                using var r = k.ExecuteReader();
                while (r.Read()) tablolar.Add(r.GetString(0));
            }
            foreach (var t in tablolar.Where(t => !KisiselTablo.IsMatch(t)))
            {
                var sutunlar = new List<(string ad, string tip)>();
                using (var k = c.CreateCommand())
                {
                    k.CommandText = $"PRAGMA table_info(\"{t.Replace("\"", "\"\"")}\")";
                    using var r = k.ExecuteReader();
                    while (r.Read()) sutunlar.Add((r.GetString(1), r.GetString(2).ToLowerInvariant()));
                }
                var ad = sutunlar.FirstOrDefault(s => AdSutunu.IsMatch(s.ad)).ad;
                var resim = sutunlar.FirstOrDefault(s => ResimSutunu.IsMatch(s.ad)).ad;
                if (ad == null || resim == null) continue;
                using var k2 = c.CreateCommand();
                k2.CommandText = $"SELECT \"{ad}\", \"{resim}\" FROM \"{t.Replace("\"", "\"\"")}\"";
                using var r2 = k2.ExecuteReader();
                while (r2.Read())
                {
                    if (r2.IsDBNull(0) || r2.IsDBNull(1)) continue;
                    var isim = r2.GetString(0);
                    byte[] b = null;
                    var deger = r2.GetValue(1);
                    if (deger is byte[] ham) b = ResimBaytlari(ham);
                    else if (deger is string s && s.Length > 0)
                    {
                        b = ResimBaytlari(Encoding.ASCII.GetBytes(s));           // base64 metin olarak saklanmış olabilir
                        b ??= DosyadanOku(s, klasorler);                          // çoğunlukla dosya yolu
                    }
                    if (b != null && !string.IsNullOrWhiteSpace(isim)) sonuc.Add((isim.Trim(), b));
                }
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            foreach (var f in new[] { gecici, gecici + "-wal", gecici + "-shm" }) try { File.Delete(f); } catch { }
        }
        return sonuc;
    }

    static void Kopyala(string kaynak, string hedef)
    {
        using var g = new FileStream(kaynak, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var h = File.Create(hedef);
        g.CopyTo(h);
    }

    static byte[] DosyadanOku(string yol, List<string> klasorler)
    {
        try
        {
            var aday = new List<string>();
            if (Path.IsPathFullyQualified(yol)) aday.Add(yol);
            var ad = yol.Replace('\\', '/').Split('/').LastOrDefault();
            if (!string.IsNullOrEmpty(ad)) aday.AddRange(klasorler.Select(k => Path.Combine(k, ad)));
            foreach (var a in aday)
                if (File.Exists(a)) { var b = File.ReadAllBytes(a); if (GecerliResim(b)) return b; }
        }
        catch { }
        return null;
    }

    // ---------------------------------------------------------------- kaydet + bul
    /// <summary>Dosyalardan resimleri çıkarıp Klasor'e Ad.jpg olarak yazar. Aynı ad varsa büyük olan kalır.</summary>
    public static List<Sonuc> Cikar(IEnumerable<string> dosyalar, Action<string> log, string klasor = null)
    {
        klasor ??= Klasor;
        Directory.CreateDirectory(klasor);
        var sonuclar = new List<Sonuc>();
        foreach (var d in dosyalar.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string bicim = "?";
            List<(string ad, byte[] resim)> liste;
            try { liste = Oku(d, out bicim, log); }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log($"  ✗ {Path.GetFileName(d)} okunamadı: {e.Message}");
                sonuclar.Add(new Sonuc(Path.GetFileName(d), bicim, 0, 0, 0));
                continue;
            }
            int kayit = 0, atla = 0;
            foreach (var g in liste.GroupBy(x => Metin.Norm(x.ad)))
            {
                var (ad, resim) = g.OrderByDescending(x => x.resim.Length).First();
                var dosyaAdi = Metin.GuvenliAd(ad);
                if (dosyaAdi.Length > 100) dosyaAdi = dosyaAdi[..100].TrimEnd('.', ' ');
                if (dosyaAdi.Length == 0) { atla++; continue; }
                var hedef = Path.Combine(klasor, dosyaAdi + ".jpg");
                try
                {
                    using var img = Resim.Coz(resim);
                    if (img == null) { atla++; continue; }
                    // Aynı ad daha önce (başka yedekten) geldiyse büyük çözünürlüklü olan kalır
                    if (File.Exists(hedef))
                    {
                        using var eski = Resim.Coz(File.ReadAllBytes(hedef));
                        if (eski != null && (long)eski.Width * eski.Height >= (long)img.Width * img.Height) { atla++; continue; }
                    }
                    File.WriteAllBytes(hedef, Resim.Jpeg(img, 92));
                    kayit++;
                }
                catch { atla++; }
            }
            log($"  ✓ {Path.GetFileName(d)} ({bicim}): {liste.Count} resim bulundu, {kayit} ürün resmi kaydedildi" + (atla > 0 ? $", {atla} atlandı" : ""));
            sonuclar.Add(new Sonuc(Path.GetFileName(d), bicim, liste.Count, kayit, atla));
        }
        Yerel.Temizle();
        return sonuclar;
    }

    static readonly Dictionary<string, (DateTime, long)> Okunan = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Çıktı için seçili şablon dosyalarını (SQL / Satış / Pro) yalnızca değiştiyse yeniden okur.</summary>
    public static void GerekirseCikar(IEnumerable<string> dosyalar, Action<string> log)
    {
        var yeni = new List<string>();
        foreach (var d in dosyalar.Where(x => !string.IsNullOrWhiteSpace(x) && File.Exists(x)))
        {
            var fi = new FileInfo(d);
            var imza = (fi.LastWriteTimeUtc, fi.Length);
            lock (Okunan)
            {
                if (Okunan.TryGetValue(d, out var o) && o == imza) continue;
                Okunan[d] = imza;
            }
            yeni.Add(d);
        }
        if (yeni.Count > 0) Cikar(yeni, log);
    }

    /// <summary>Veritabanından çıkarılmış ve adı ürünle birebir tutan resim (yoksa null).</summary>
    public static string Bul(string ad, string kategoriYolu, Action<string> log = null)
    {
        if (!Directory.Exists(Klasor)) return null;
        var e = Yerel.Bul(Klasor, ad, kategoriYolu, log);
        return e != null && e.Birebir ? e.Yol : null;
    }

    public static int Sayi() => Directory.Exists(Klasor) ? Directory.EnumerateFiles(Klasor, "*.jpg").Count() : 0;
}
