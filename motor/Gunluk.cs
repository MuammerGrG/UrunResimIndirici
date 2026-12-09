using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace UrunMotor;

/// <summary>
/// Şifreli günlük (log) dosyaları: &lt;kurulum klasörü&gt;\log\yyyy-MM-dd.log.enc, yazılamıyorsa
/// %LOCALAPPDATA%\UrunResimIndirici\log. Her satır ayrı AES-GCM ile şifrelenir ve base64 yazılır:
///   base64( nonce[12] | etiket[16] | şifreli metin )
/// Anahtar programın içindeki sabitten türetilir: bu gerçek gizlilik değil, dosyaların düz okunmasını engelleyen
/// bir karartmadır. API anahtarları yazılmadan önce maskelenir. 30 günden eski dosyalar silinir.
/// Aynı biçimi arayüz (arayuz/gunluk.js) de yazar; ikisi aynı dosyaya satır satır ekler.
/// </summary>
public static class Gunluk
{
    const string Sabit = "UrunResimIndirici/gunluk/v1:7d1f0c9a-2b84-4e5c-9a31-6f0e8b2d4c17";
    public const int SaklamaGun = 30;
    public const string Uzanti = ".log.enc";

    static readonly byte[] Anahtar = SHA256.HashData(Encoding.UTF8.GetBytes(Sabit));
    static readonly object Kilit = new();
    static string _klasor;
    static bool _temizlendi;

    // ------------------------------------------------------------------ maskeleme
    static readonly HashSet<string> Gizliler = new(StringComparer.Ordinal);
    static readonly Regex[] Desenler =
    {
        new(@"AIza[0-9A-Za-z_\-]{20,}", RegexOptions.CultureInvariant),                 // Google / Gemini
        new(@"gsk_[0-9A-Za-z]{16,}", RegexOptions.CultureInvariant),                    // Groq
        new(@"nvapi-[0-9A-Za-z_\-]{16,}", RegexOptions.CultureInvariant),              // NVIDIA
        new(@"sk-[0-9A-Za-z_\-]{16,}", RegexOptions.CultureInvariant),                  // OpenAI biçimi
        new(@"(?i)(bearer\s+)[0-9A-Za-z._\-]{12,}", RegexOptions.CultureInvariant),
        new(@"(?i)((?:api[_-]?key|key|token|secret|anahtar)[""']?\s*[=:]\s*[""']?)[0-9A-Za-z._\-]{12,}", RegexOptions.CultureInvariant),
        new(@"\b[0-9A-Za-z]{32,}\b", RegexOptions.CultureInvariant),                    // Mistral vb. uzun anahtarlar
    };

    /// <summary>Kullanıcının girdiği anahtarı kaydeder; günlükte asla açık yazılmaz.</summary>
    public static void GizliEkle(string s)
    {
        if (string.IsNullOrWhiteSpace(s) || s.Trim().Length < 8) return;
        lock (Gizliler) Gizliler.Add(s.Trim());
    }

    public static string Maskele(string m)
    {
        if (string.IsNullOrEmpty(m)) return m ?? "";
        lock (Gizliler)
            foreach (var g in Gizliler) m = m.Replace(g, "***");
        foreach (var d in Desenler)
            m = d.Replace(m, x => x.Groups.Count > 1 && x.Groups[1].Success ? x.Groups[1].Value + "***" : "***");
        return m;
    }

    // ------------------------------------------------------------------ şifreleme
    public static string Sifrele(string duz)
    {
        var veri = Encoding.UTF8.GetBytes(duz ?? "");
        var nonce = RandomNumberGenerator.GetBytes(12);
        var sifreli = new byte[veri.Length];
        var etiket = new byte[16];
        using (var aes = new AesGcm(Anahtar, 16)) aes.Encrypt(nonce, veri, sifreli, etiket);
        var hepsi = new byte[12 + 16 + sifreli.Length];
        nonce.CopyTo(hepsi, 0); etiket.CopyTo(hepsi, 12); sifreli.CopyTo(hepsi, 28);
        return Convert.ToBase64String(hepsi);
    }

    /// <summary>Tek satırı çözer; bozuk / başka anahtarla yazılmış satırda null döner.</summary>
    public static string Coz(string satir)
    {
        try
        {
            var b = Convert.FromBase64String(satir.Trim());
            if (b.Length < 28) return null;
            var duz = new byte[b.Length - 28];
            using (var aes = new AesGcm(Anahtar, 16)) aes.Decrypt(b.AsSpan(0, 12), b.AsSpan(28), b.AsSpan(12, 16), duz);
            return Encoding.UTF8.GetString(duz);
        }
        catch (Exception e) when (e is FormatException or CryptographicException) { return null; }
    }

    /// <summary>Bir günlük dosyasının tamamını düz metne çevirir.</summary>
    public static string DosyaCoz(string yol)
    {
        var sb = new StringBuilder();
        using var fs = new FileStream(yol, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var r = new StreamReader(fs, Encoding.UTF8);
        string s;
        while ((s = r.ReadLine()) != null)
        {
            if (s.Trim().Length == 0) continue;
            sb.AppendLine(Coz(s) ?? "[çözülemeyen satır]");
        }
        return sb.ToString();
    }

    // ------------------------------------------------------------------ klasör ve yazma
    static bool Yazilabilir(string k)
    {
        try
        {
            Directory.CreateDirectory(k);
            var deneme = Path.Combine(k, $".yaz_{Environment.ProcessId}_{Guid.NewGuid():N}");
            File.WriteAllText(deneme, "");
            File.Delete(deneme);
            return true;
        }
        catch { return false; }
    }

    /// <summary>
    /// Günlük klasörü: LOG_KLASORU ortam değişkeni (arayüz kurulum klasörünü verir) ya da motorun klasörü\log;
    /// yazılamıyorsa %LOCALAPPDATA%\UrunResimIndirici\log.
    /// </summary>
    public static string Klasor
    {
        get
        {
            lock (Kilit)
            {
                if (_klasor != null) return _klasor;
                var adaylar = new List<string>();
                var ortam = Environment.GetEnvironmentVariable("LOG_KLASORU");
                if (!string.IsNullOrWhiteSpace(ortam)) adaylar.Add(ortam);
                adaylar.Add(Path.Combine(AppContext.BaseDirectory, "log"));
                adaylar.Add(YedekKlasor());
                _klasor = adaylar.FirstOrDefault(Yazilabilir) ?? YedekKlasor();
                return _klasor;
            }
        }
        set { lock (Kilit) { _klasor = value; _temizlendi = false; } }
    }

    public static string YedekKlasor()
    {
        var yerel = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(yerel)) yerel = Path.GetTempPath();
        return Path.Combine(yerel, "UrunResimIndirici", "log");
    }

    public static string DosyaYolu(DateTime gun) => Path.Combine(Klasor, gun.ToString("yyyy-MM-dd", Py.CI) + Uzanti);

    /// <summary>Satırı (maskeleyip, zaman damgasıyla) bugünün dosyasına şifreli ekler. Hata fırlatmaz.</summary>
    public static void Yaz(string mesaj, string kaynak = "motor")
    {
        try
        {
            var simdi = DateTime.Now;
            var satir = Sifrele($"{simdi:HH:mm:ss} [{kaynak}] {Maskele(mesaj)}");
            lock (Kilit)
            {
                var yol = DosyaYolu(simdi);
                Directory.CreateDirectory(Path.GetDirectoryName(yol));
                using (var fs = new FileStream(yol, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete))
                {
                    var b = Encoding.UTF8.GetBytes(satir + "\n");
                    fs.Write(b, 0, b.Length);
                }
                if (!_temizlendi) { _temizlendi = true; EskileriSil(simdi); }
            }
        }
        catch { /* günlük yazılamaması işi durdurmamalı */ }
    }

    /// <summary>30 günden eski *.log.enc dosyalarını siler; silinen sayısını döner.</summary>
    public static int EskileriSil(DateTime simdi)
    {
        int n = 0;
        try
        {
            foreach (var f in Directory.GetFiles(Klasor, "*" + Uzanti))
            {
                var ad = Path.GetFileName(f)[..^Uzanti.Length];
                if (DateTime.TryParseExact(ad, "yyyy-MM-dd", Py.CI, System.Globalization.DateTimeStyles.None, out var g)
                    && (simdi.Date - g.Date).TotalDays > SaklamaGun)
                    try { File.Delete(f); n++; } catch { }
            }
        }
        catch { }
        return n;
    }

    /// <summary>Var olan günlük günleri (yeniden eskiye).</summary>
    public static List<string> Gunler()
    {
        try
        {
            return Directory.GetFiles(Klasor, "*" + Uzanti).Select(f => Path.GetFileName(f)[..^Uzanti.Length])
                .Where(x => Regex.IsMatch(x, @"^\d{4}-\d{2}-\d{2}$")).OrderByDescending(x => x, StringComparer.Ordinal).ToList();
        }
        catch { return new(); }
    }
}
