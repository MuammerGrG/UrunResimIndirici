using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace UrunMotor;

/// <summary>Hazır resim klasörünü (veya .zip) okur: kok/Kategori/[Pişme/[Menü/]]Ürün Adı.jpg</summary>
public static class Klasor
{
    static Klasor() { Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); }

    static bool Gizli(string ad) => ad.StartsWith("__MACOSX", StringComparison.Ordinal) || ad.StartsWith(".", StringComparison.Ordinal);

    // Müşteriden gelen zip güvenilmez sayılır: açılınca en çok bu kadar yer kaplayabilir ("zip bombası" diski doldurmasın)
    internal static long AzamiZipBoyu = 4L << 30;
    internal const int AzamiZipOge = 50_000;
    static readonly Regex YasakAd = new(@"[<>:""|?*\x00-\x1f]", RegexOptions.CultureInvariant);

    /// <summary>Zip'teki resimleri geçici klasöre açar (Türkçe adlı eski zip'ler cp857 okunur), açılan kökü döner.
    /// Resim olmayan dosyalar (ör. .exe) hiç açılmaz; klasör dışına çıkan yollar ve Windows'ta geçersiz adlar düzeltilir.</summary>
    public static string ZipAc(string zip)
    {
        var gecici = Path.Combine(Path.GetTempPath(), "menu_" + Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(gecici);
        try { ResimleriAc(zip, gecici); }
        catch (Exception e)
        {
            try { Directory.Delete(gecici, true); } catch { }
            if (e is InvalidDataException) throw new HataMesaji("Zip açılamadı: dosya bozuk ya da parolalı. Zip'i elle açıp klasörünü seç.");
            throw;
        }
        var icerik = Directory.EnumerateFileSystemEntries(gecici).Select(Path.GetFileName).Where(x => !Gizli(x)).ToList();
        if (icerik.Count == 1 && Directory.Exists(Path.Combine(gecici, icerik[0]))) return Path.Combine(gecici, icerik[0]);
        return gecici;
    }

    static void ResimleriAc(string zip, string gecici)
    {
        var kokTam = Path.GetFullPath(gecici) + Path.DirectorySeparatorChar;
        // .NET, UTF-8 bayrağı olmayan eski Windows zip'lerinde de adları tek kodlamayla okur:
        // adı önce UTF-8 dene, geçersizse (Türkçe Windows zip'i) cp857 ile oku.
        using var f1 = File.OpenRead(zip);
        using var f2 = File.OpenRead(zip);
        using var z = new ZipArchive(f1, ZipArchiveMode.Read, true, new UTF8Encoding(false, false));
        using var z857 = new ZipArchive(f2, ZipArchiveMode.Read, true, Encoding.GetEncoding(857));
        if (z.Entries.Count > AzamiZipOge) throw new HataMesaji($"Zip'te çok fazla dosya var ({z.Entries.Count}).");
        long kalan = AzamiZipBoyu;
        var tampon = new byte[1 << 17];
        for (int i = 0; i < z.Entries.Count; i++)
        {
            var e = z.Entries[i];
            var ad = (e.FullName.Contains('\uFFFD') && i < z857.Entries.Count ? z857.Entries[i].FullName : e.FullName).Replace('\\', '/');
            if (ad.EndsWith('/') || !Resim.ResimMi(ad)) continue;
            // Mac / Linux zip'lerinde ':' '?' gibi Windows'ta yasak karakterler olabilir; tek dosya bütün zip'i durdurmasın
            var parca = ad.Split('/').Select(p => YasakAd.Replace(p, "_").TrimEnd(' ', '.')).Where(p => p.Length > 0).ToArray();
            if (parca.Length == 0 || parca.Any(Gizli)) continue;
            var hedef = Path.GetFullPath(Path.Combine(gecici, Path.Combine(parca)));
            if (!hedef.StartsWith(kokTam, StringComparison.OrdinalIgnoreCase)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(hedef));
            using var g = e.Open();
            using var c = File.Create(hedef);
            int n;
            while ((n = g.Read(tampon, 0, tampon.Length)) > 0)
            {
                if ((kalan -= n) < 0) throw new HataMesaji("Zip çok büyük: açılınca izin verilen boyutu aşıyor.");
                c.Write(tampon, 0, n);
            }
        }
    }

    /// <summary>Başka yere bağlanan klasör (junction / sembolik bağ): izlenirse sonsuz döngüye girilebilir.</summary>
    static bool BagMi(string klasor) { try { return new DirectoryInfo(klasor).LinkTarget != null; } catch { return true; } }

    /// <summary>Klasörün dosyaları ve gezilebilir alt klasörleri; okunamayan klasör bütün taramayı durdurmaz.</summary>
    internal static (string[] dosyalar, string[] klasorler) Icerik(string klasor)
    {
        try { return (Directory.GetFiles(klasor), Directory.GetDirectories(klasor).Where(d => !BagMi(d)).ToArray()); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { return (Array.Empty<string>(), Array.Empty<string>()); }
    }

    /// <summary>Klasör ve alt klasörlerindeki bütün dosyalar.</summary>
    internal static List<string> TumDosyalar(string kok)
    {
        var l = new List<string>();
        var sira = new Stack<string>();
        sira.Push(kok);
        while (sira.Count > 0)
        {
            var (dosyalar, klasorler) = Icerik(sira.Pop());
            l.AddRange(dosyalar);
            foreach (var k in klasorler) sira.Push(k);
        }
        return l;
    }

    public sealed record Tarama(List<Kategori> Kategoriler, Dictionary<string, string> Gercek);

    public static Tarama Tara(string kok)
    {
        if (File.Exists(kok) && kok.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) kok = ZipAc(kok);
        else if (!Directory.Exists(kok)) throw new HataMesaji("Klasör ya da zip bulunamadı: " + kok);
        var kategoriler = new List<Kategori>();
        var gercek = new Dictionary<string, string>();
        void Yuru(string klasor)
        {
            var (hepsi, altlar) = Icerik(klasor);
            var dosyalar = hepsi.Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal)
                .Where(d => Resim.ResimMi(d) && !d.StartsWith(".", StringComparison.Ordinal)).ToList();
            if (dosyalar.Count > 0)
            {
                var goreli = Path.GetRelativePath(kok, klasor);
                var parcalar = goreli == "." ? new List<string>() :
                    goreli.Split(Path.DirectorySeparatorChar).Select(p => { var e = Metin.Emojisiz(p); return e.Length > 0 ? e : "Genel"; }).ToList();
                var yol = parcalar.Count > 0 ? string.Join("/", parcalar) : "Genel";
                var kat = kategoriler.FirstOrDefault(k => k.Yol == yol);
                if (kat == null) { kat = new Kategori { Yol = yol }; kategoriler.Add(kat); }
                gercek[yol] = klasor;
                foreach (var d in dosyalar)
                {
                    var adHam = d.Substring(0, d.Length - Path.GetExtension(d).Length);
                    var c = Metin.SatiriCoz(adHam);
                    var ad = Metin.Emojisiz(c.Ad);
                    if (ad.Length > 0 && !kat.Urunler.Any(u => Py.Lower(u.Ad) == Py.Lower(ad)))
                        kat.Urunler.Add(new Urun { Ad = ad, Arama = adHam, Fiyat = c.Fiyat });
                }
            }
            foreach (var alt in altlar.Select(Path.GetFileName).Where(a => !Gizli(a)).OrderBy(x => x, StringComparer.Ordinal))
                Yuru(Path.Combine(klasor, alt));
        }
        Yuru(kok);
        foreach (var k in kategoriler) k.Urunler = Metin.PorsiyonGrupla(k.Urunler);
        return new Tarama(kategoriler, gercek);
    }

    /// <summary>Menü okuma için verilen yollardaki resim/PDF dosyalarını toplar.</summary>
    public static List<string> MenuDosyalari(IEnumerable<string> yollar)
    {
        var l = new List<string>();
        bool Uygun(string a) => Resim.ResimMi(a) || a.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
        foreach (var y in yollar)
        {
            if (Directory.Exists(y))
                l.AddRange(TumDosyalar(y).Where(Uygun)
                    .OrderBy(x => Path.GetDirectoryName(x), StringComparer.Ordinal).ThenBy(x => Path.GetFileName(x), StringComparer.Ordinal));
            else if (Uygun(y)) l.Add(y);
        }
        return l;
    }
}
