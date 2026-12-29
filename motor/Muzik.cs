using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UrunMotor;

/// <summary>
/// Müzik İndirici (eski ayrı Python programının yerine): yt-dlp.exe + ffmpeg.exe ile YouTube'dan MP3.
/// Araçlar ilk kullanımda resmi GitHub sürümlerinden %LOCALAPPDATA%\UrunResimIndirici\araclar klasörüne iner.
/// Modlar: tek parça (ad ya da bağlantı), sanatçının en iyileri, YouTube listesi, Spotify listesi/albüm/parça
/// (herkese açık embed sayfasından, anahtarsız), ülkeye göre YouTube Top 50.
/// </summary>
public static class Muzik
{
    public const string YtDlpUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe";
    public const string FfmpegUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip";
    // Sürümlerle birlikte yayınlanan SHA-256 listeleri: indirilen dosya taşınmadan / açılmadan önce doğrulanır
    public const string YtDlpOzetUrl = "https://github.com/yt-dlp/yt-dlp/releases/latest/download/SHA2-256SUMS";
    public const string FfmpegOzetUrl = "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/checksums.sha256";
    // YouTube, indirme adreslerini bir JavaScript bulmacasıyla gizler; yt-dlp bunu çözmek için bir JavaScript çalıştırıcı ister
    // (yt-dlp wiki: EJS). deno.exe yt-dlp.exe ile aynı klasördeyse kendiliğinden kullanılır; dosya ve ağ izni verilmeden çalışır.
    public const string DenoZip = "deno-x86_64-pc-windows-msvc.zip";
    public const string DenoUrl = "https://github.com/denoland/deno/releases/latest/download/" + DenoZip;
    public const string DenoOzetUrl = DenoUrl + ".sha256sum";

    public static readonly Dictionary<string, string> Ulkeler = new()
    {
        ["TR"] = "Turkey", ["Global"] = "Global", ["US"] = "United States", ["DE"] = "Germany", ["UK"] = "United Kingdom", ["FR"] = "France",
    };

    /// <summary>Süren müzik işleri (muzik_iptal hepsini durdurur).</summary>
    static readonly ConcurrentDictionary<long, CancellationTokenSource> Isler = new();

    public static int IptalEt()
    {
        int n = 0;
        foreach (var c in Isler.Values) { try { c.Cancel(); n++; } catch (ObjectDisposedException) { } }
        return n;
    }

    // ================================================================== filtreler (eski programdan)
    static readonly Regex[] Istenmeyen = new[]
    {
        @"\blive\b", @"\bcanli\b", @"\bremix\b", @"\bcover\b", @"\bkaraoke\b", @"\bakustik\b", @"\bacoustic\b",
        @"\bsped\s*up\b", @"\bslowed\b", @"\breverb\b", @"\b8d\b", @"\bnightcore\b", @"\bperformance\b", @"\bkonser\b",
        @"\bteaser\b", @"\bsnippet\b", @"\bmashup\b", @"\binstrumental\b", @"\bbeat\b", @"\bedit\b", @"\bmix\b",
        @"\b1\s*saat\b", @"\b1\s*hour\b", @"\b10\s*saat\b", @"\b10\s*hour\b", @"\bsaatlik\b", @"\bhour\s*loop\b", @"\bloop\b",
        @"\bkesintisiz\b", @"\bnonstop\b", @"\bnon\s*stop\b", @"\bbir\s*saat\b", @"\balbum\b", @"\balbumu\b", @"\bfull\s*album\b",
        @"\bderleme\b", @"\bmegamix\b", @"\bset\b", @"\bdj\s*set\b", @"\ball\s*songs\b", @"\btum\s*sarkilari\b",
        @"\bgreatest\s*hits\b", @"\bplaylist\b", @"\bmix\s*\d+", @"\btop\s*\d+\b", @"\bcompilation\b", @"\bbest\s*of\b",
    }.Select(x => new Regex(x, RegexOptions.CultureInvariant)).ToArray();

    static readonly Regex[] Cop = new[]
    {
        @"\(official\s*(music\s*)?video\)", @"\[official\s*(music\s*)?video\]", @"\(official\s*(lyric|lyrics)\s*video\)",
        @"\[official\s*(lyric|lyrics)\s*video\]", @"\(official\s*audio\)", @"\[official\s*audio\]", @"\(official\s*visualizer\)",
        @"\(lyric\s*video\)", @"\(lyrics\)", @"\(visualizer\)", @"\(audio\)", @"\(video\)", @"\(prod[^)]*\)",
        @"official\s*music\s*video", @"official\s*video", @"official\s*audio", @"lyric\s*video", @"visualizer",
        @"\b4k\b", @"\bhd\b", @"\bmv\b", @"\bfull\s*hd\b", @"#\w+", @"@\w+", @"\bofficial\b", @"\bmusic\b\s*\bvideo\b",
        @"\(\s*klip\s*\)", @"\bresmi\s*klip\b", @"\bofficial\s*clip\b",
    }.Select(x => new Regex(x, RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)).ToArray();

    public const int MinSaniye = 60, MaxSaniye = 10 * 60;

    /// <summary>Canlı, remix, cover, saatlik, albüm… gibi orijinal olmayan sürüm mü? Aranan kelimeler (ör. "remix") sayılmaz.</summary>
    public static bool IstenmeyenSurum(string baslik, string sorgu = "")
    {
        var b = Metin.Norm(baslik ?? "");
        var s = Metin.Norm(sorgu ?? "");
        return Istenmeyen.Any(r => r.IsMatch(b) && !r.IsMatch(s));
    }

    public static bool SureUygun(double? sure) => sure is not > 0 || (sure >= MinSaniye && sure <= MaxSaniye);

    /// <summary>Aynı şarkının farklı yüklemelerini yakalayan anahtar ("(Official Video)", "feat." vb. atılır).</summary>
    public static string SarkiAnahtari(string baslik)
    {
        var s = Metin.Norm(baslik ?? "");
        s = Regex.Replace(s, @"\(.*?\)|\[.*?\]", " ");
        s = Regex.Replace(s, @"\bfeat\b\.?|\bft\b\.?", " ");
        s = Regex.Replace(s, @"official|video|music|lyrics?|audio|visualizer|klip", " ");
        return Regex.Replace(s, "[^a-z0-9]+", "");
    }

    /// <summary>Başlıktan "(Official Video)", "4K", #etiket gibi çöpleri temizler.</summary>
    public static string IsimTemizle(string ad)
    {
        var k = (ad ?? "").Replace('_', ' ');
        foreach (var r in Cop) k = r.Replace(k, "");
        k = Regex.Replace(k, @"\(\s*\)|\[\s*\]", "");
        k = Regex.Replace(k, @"\s+", " ").Trim().Trim(' ', '-', '–', '—', '.', '_', '|');
        k = Regex.Replace(k, @"\s+", " ").Trim();
        return k.Length > 0 ? k : "adsiz";
    }

    static readonly Regex KanalCop = new(@"\s*(-\s*topic|vevo|official|resmi|tv|music|müzik)\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>Sanatçı ve parça adını belirler: verilen sanatçı > "Sanatçı - Parça" başlığı > kanal adı.</summary>
    public static (string sanatci, string baslik) SanatciBaslik(string baslik, string kanal, string verilenSanatci = null)
    {
        var temiz = IsimTemizle(baslik);
        var i = temiz.IndexOf(" - ", StringComparison.Ordinal);
        if (!string.IsNullOrWhiteSpace(verilenSanatci))
        {
            // "Tarkan - Kuzu Kuzu" başlığında sanatçı zaten yazıyorsa tekrar etme
            if (i > 0 && Metin.Norm(temiz[..i]).Contains(Metin.Norm(verilenSanatci))) temiz = temiz[(i + 3)..].Trim();
            return (verilenSanatci.Trim(), temiz);
        }
        if (i > 0) return (temiz[..i].Trim(), temiz[(i + 3)..].Trim());
        var k = kanal ?? "";
        for (int n = 0; n < 3; n++) k = KanalCop.Replace(k, "").Trim();
        return (k.Length > 0 ? k : "Bilinmeyen", temiz);
    }

    public static string GuvenliAd(string s)
    {
        var a = Regex.Replace(s ?? "", @"[\\/:*?""<>|\x00-\x1f]", " ");
        a = Regex.Replace(a, @"\s+", " ").Trim().Trim('.', ' ');
        if (a.Length > 120) a = a[..120].Trim().TrimEnd('.', ' ');
        return a.Length > 0 ? a : "adsiz";
    }

    /// <summary>Mükerrer kontrolü için "sanatçı - parça" anahtarı (Türkçe harfler sadeleşir, işaretler atılır).</summary>
    public static string DosyaAnahtari(string sanatci, string baslik) =>
        Regex.Replace(Metin.Norm($"{sanatci} {SarkiAnahtari(baslik)}"), "[^a-z0-9]+", "");

    /// <summary>Klasördeki (alt klasörler dahil) MP3'lerin anahtarları. Dosya adı "Sanatçı - Parça.mp3" biçimindedir.</summary>
    public static HashSet<string> MevcutAnahtarlar(string kok)
    {
        var s = new HashSet<string>(StringComparer.Ordinal);
        if (!Directory.Exists(kok)) return s;
        foreach (var f in Directory.EnumerateFiles(kok, "*.mp3", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            var ad = Path.GetFileNameWithoutExtension(f);
            var i = ad.IndexOf(" - ", StringComparison.Ordinal);
            if (i > 0) s.Add(DosyaAnahtari(ad[..i], ad[(i + 3)..]));
            else
            {
                // Eski programın dosyaları: sanatçı klasörü + başlık
                var klasor = Path.GetFileName(Path.GetDirectoryName(f));
                s.Add(DosyaAnahtari(klasor, ad));
            }
        }
        return s;
    }

    static readonly Regex Yuzde = new(@"^\[download\]\s+(\d{1,3}(?:\.\d+)?)%", RegexOptions.CultureInvariant);

    /// <summary>yt-dlp --newline ilerleme satırından yüzde ("[download]  42.5% of …").</summary>
    public static double? IlerlemeAyikla(string satir)
    {
        var m = Yuzde.Match(satir ?? "");
        return m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, Py.CI, out var d) ? d : null;
    }

    // ================================================================== Spotify (anahtarsız, embed sayfası)
    public sealed record Parca(string Sorgu, string Url, string Baslik, string Sanatci, string Klasor, double? Sure = null);

    static readonly Regex SpotifyLink = new(@"open\.spotify\.com/(?:intl-[a-z]{2}/)?(?:embed/)?(playlist|album|track)/([A-Za-z0-9]+)", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);
    static readonly Regex SpotifyUri = new(@"spotify:(playlist|album|track):([A-Za-z0-9]+)", RegexOptions.CultureInvariant);

    public static (string tur, string id)? SpotifyLinki(string s)
    {
        var m = SpotifyLink.Match(s ?? "");
        if (!m.Success) m = SpotifyUri.Match(s ?? "");
        return m.Success ? (m.Groups[1].Value.ToLowerInvariant(), m.Groups[2].Value) : null;
    }

    static readonly Regex NextData = new(@"<script[^>]*id=""__NEXT_DATA__""[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>open.spotify.com/embed/... sayfasındaki __NEXT_DATA__ JSON'undan liste adı ve parçalar.</summary>
    public static (string ad, List<(string sanatci, string baslik)> parcalar) SpotifyCoz(string html)
    {
        var m = NextData.Match(html ?? "");
        if (!m.Success) throw new HataMesaji("Spotify sayfası okunamadı (liste gizli olabilir ya da sayfa biçimi değişti).");
        JsonNode kok;
        try { kok = JsonNode.Parse(m.Groups[1].Value.Trim()); }
        catch (JsonException) { throw new HataMesaji("Spotify sayfasındaki liste bilgisi çözülemedi."); }
        var parcalar = new List<(string, string)>();
        string ad = null;
        JsonObject entity = null;
        void Yuru(JsonNode n)
        {
            if (n is JsonObject o)
            {
                if (entity == null && o["entity"] is JsonObject e) entity = e;
                if (o["trackList"] is JsonArray tl && parcalar.Count == 0)
                    foreach (var t in tl.OfType<JsonObject>())
                    {
                        var b = Str(t["title"]) ?? Str(t["name"]);
                        var s = Str(t["subtitle"]) ?? string.Join(", ", (t["artists"] as JsonArray ?? new()).OfType<JsonObject>().Select(x => Str(x["name"])));
                        if (!string.IsNullOrWhiteSpace(b)) parcalar.Add((Py.Strip((s ?? "").Replace(' ', ' ')), Py.Strip(b)));
                    }
                foreach (var (_, v) in o) Yuru(v);
            }
            else if (n is JsonArray a) foreach (var x in a) Yuru(x);
        }
        Yuru(kok);
        if (entity != null)
        {
            ad = Str(entity["name"]) ?? Str(entity["title"]);
            if (parcalar.Count == 0 && (Str(entity["type"]) == "track" || entity["artists"] is JsonArray))
            {
                var s = string.Join(", ", (entity["artists"] as JsonArray ?? new()).OfType<JsonObject>().Select(x => Str(x["name"])));
                if (string.IsNullOrWhiteSpace(s)) s = Str(entity["subtitle"]) ?? "";
                if (!string.IsNullOrWhiteSpace(ad)) parcalar.Add((s, ad));
            }
        }
        return (ad, parcalar);
    }

    static string Str(JsonNode n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>Yapıştırılan düz şarkı listesini (Spotify'den Ctrl+A / Ctrl+C) satırlara ayırır; süre, sıra no gibi çöpleri atar.</summary>
    public static List<string> DuzListe(string metin)
    {
        var cop = new HashSet<string> { "explicit", "e", "now playing", "shuffle", "download", "downloaded", "more", "save to your library", "add to playlist" };
        var sonuc = new List<string>();
        foreach (var s0 in Py.SplitLines(metin ?? ""))
        {
            var s = s0.Trim();
            var d = s.ToLowerInvariant();
            if (s.Length == 0 || cop.Contains(d) || Regex.IsMatch(d, @"^\d{1,2}:\d{2}$") || Regex.IsMatch(d, @"^\d+$")) continue;
            if (d.Contains("open.spotify.com/") || d.StartsWith("spotify:")) continue;
            s = Regex.Replace(s, @"^\s*\d+[\.\)]?\s+", "").Replace(" • ", " - ").Trim();
            if (s.Length > 0 && (sonuc.Count == 0 || !string.Equals(sonuc[^1], s, StringComparison.OrdinalIgnoreCase))) sonuc.Add(s);
        }
        return sonuc;
    }

    // ================================================================== araçlar (yt-dlp, ffmpeg)
    public static string AracKlasoru()
    {
        var yerel = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(yerel)) yerel = Path.GetTempPath();
        return Path.Combine(yerel, "UrunResimIndirici", "araclar");
    }

    static readonly SemaphoreSlim AracKilit = new(1, 1);

    /// <summary>"&lt;sha256&gt;  &lt;dosya&gt;" satırlarından (sha256sum biçimi, "*dosya" dahil) istenen dosyanın özeti.</summary>
    public static string OzetBul(string liste, string dosyaAdi)
    {
        foreach (var s in Py.SplitLines(liste ?? ""))
        {
            var m = Regex.Match(s.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
            if (m.Success && string.Equals(Path.GetFileName(m.Groups[2].Value.Trim()), dosyaAdi, StringComparison.OrdinalIgnoreCase))
                return m.Groups[1].Value.ToLowerInvariant();
        }
        // PowerShell Get-FileHash biçimi (Deno'nun Windows dosyası): "Hash : …" ve "Path : C:\…\dosya.zip" satırları
        var ozet = Regex.Match(liste ?? "", @"^Hash\s*:\s*([0-9a-fA-F]{64})\s*$", RegexOptions.Multiline);
        var yol = Regex.Match(liste ?? "", @"^Path\s*:\s*(.+?)\s*$", RegexOptions.Multiline);
        return ozet.Success && yol.Success && string.Equals(yol.Groups[1].Value.Replace('\\', '/').Split('/')[^1], dosyaAdi, StringComparison.OrdinalIgnoreCase)
            ? ozet.Groups[1].Value.ToLowerInvariant() : null;
    }

    static async Task<string> BeklenenOzet(string listeUrl, string dosyaAdi, CancellationToken t)
    {
        using var c = await Arama.Http.GetAsync(listeUrl, t);
        if (!c.IsSuccessStatusCode) throw new HataMesaji($"{dosyaAdi} için SHA-256 listesi indirilemedi (HTTP {(int)c.StatusCode}).");
        return OzetBul(await c.Content.ReadAsStringAsync(t), dosyaAdi)
               ?? throw new HataMesaji($"SHA-256 listesinde {dosyaAdi} yok; dosya doğrulanamadı.");
    }

    /// <summary>Dosyayı indirir, SHA-256'sını <paramref name="ozet"/> ile karşılaştırır; tutmazsa siler ve hata verir.</summary>
    static async Task Indir(string url, string hedef, Action<string, double?> ilerleme, string ad, string ozet, CancellationToken t)
    {
        var gecici = hedef + ".part";
        using (var c = await Arama.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, t))
        {
            if (!c.IsSuccessStatusCode) throw new HataMesaji($"{ad} indirilemedi (HTTP {(int)c.StatusCode}).");
            var toplam = c.Content.Headers.ContentLength;
            await using var g = await c.Content.ReadAsStreamAsync(t);
            await using var f = File.Create(gecici);
            var tampon = new byte[1 << 16];
            long okunan = 0; int son = -1, n;
            while ((n = await g.ReadAsync(tampon, t)) > 0)
            {
                await f.WriteAsync(tampon.AsMemory(0, n), t);
                okunan += n;
                if (toplam > 0)
                {
                    var y = (int)(okunan * 100 / toplam.Value);
                    if (y != son && y % 5 == 0) { son = y; ilerleme($"{ad} indiriliyor… %{y}", y); }
                }
            }
        }
        string gercek;
        using (var f = File.OpenRead(gecici)) gercek = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(f, t)).ToLowerInvariant();
        if (!string.Equals(gercek, ozet, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(gecici); } catch { }
            throw new HataMesaji($"{ad} doğrulanamadı (SHA-256 tutmuyor); dosya silindi. Sürüm yeni yayınlanıyor olabilir, biraz sonra tekrar dene.");
        }
        File.Move(gecici, hedef, true);
    }

    /// <summary>yt-dlp ve ffmpeg yollarını verir; Windows'ta yoksa indirir. (Başka sistemde PATH'tekiler kullanılır.)</summary>
    public static async Task<(string ytdlp, string ffmpegKlasor)> AraclariHazirla(Action<string> log, Action<string, double?> ilerleme, CancellationToken t)
    {
        if (!OperatingSystem.IsWindows()) return ("yt-dlp", null);
        var k = AracKlasoru();
        Directory.CreateDirectory(k);
        var yt = Path.Combine(k, "yt-dlp.exe");
        var ff = Path.Combine(k, "ffmpeg.exe");
        await AracKilit.WaitAsync(t);
        try
        {
            // YouTube sık değiştiği için yt-dlp 10 günden eskiyse yenilenir (olmazsa eskisiyle devam)
            if (!File.Exists(yt) || (DateTime.Now - File.GetLastWriteTime(yt)).TotalDays > 10)
            {
                try
                {
                    log(File.Exists(yt) ? "yt-dlp güncelleniyor…" : "İlk kullanım: yt-dlp indiriliyor (GitHub, ~18 MB)…");
                    await Indir(YtDlpUrl, yt, ilerleme, "yt-dlp", await BeklenenOzet(YtDlpOzetUrl, "yt-dlp.exe", t), t);
                    File.SetLastWriteTime(yt, DateTime.Now);
                }
                catch (Exception e) when (File.Exists(yt) && e is not OperationCanceledException) { log("  yt-dlp güncellenemedi, eskisi kullanılacak: " + e.Message); }
            }
            if (!File.Exists(ff) || !File.Exists(Path.Combine(k, "ffprobe.exe")))
            {
                log("İlk kullanım: ffmpeg indiriliyor (GitHub, ~90 MB, bir kez)…");
                var zip = Path.Combine(k, "ffmpeg.zip");
                await Indir(FfmpegUrl, zip, ilerleme, "ffmpeg", await BeklenenOzet(FfmpegOzetUrl, Path.GetFileName(new Uri(FfmpegUrl).LocalPath), t), t);
                ilerleme("ffmpeg açılıyor…", null);
                using (var z = ZipFile.OpenRead(zip))
                    foreach (var e in z.Entries)
                    {
                        var ad = e.Name.ToLowerInvariant();
                        if ((ad == "ffmpeg.exe" || ad == "ffprobe.exe") && e.FullName.Replace('\\', '/').Contains("/bin/"))
                            e.ExtractToFile(Path.Combine(k, ad), true);
                    }
                try { File.Delete(zip); } catch { }
                if (!File.Exists(ff)) throw new HataMesaji("ffmpeg arşivinde ffmpeg.exe bulunamadı.");
            }
            await DenoHazirla(k, log, ilerleme, t);
        }
        finally { AracKilit.Release(); }
        return (yt, k);
    }

    /// <summary>deno.exe'yi hazırlar (45 günde bir yenilenir). İndirilemezse iş durmaz: bazı şarkılar onsuz da iner.</summary>
    static async Task DenoHazirla(string k, Action<string> log, Action<string, double?> ilerleme, CancellationToken t)
    {
        var deno = Path.Combine(k, "deno.exe");
        if (File.Exists(deno) && (DateTime.Now - File.GetLastWriteTime(deno)).TotalDays <= 45) return;
        try
        {
            log(File.Exists(deno) ? "Deno güncelleniyor…" : "İlk kullanım: YouTube için Deno indiriliyor (GitHub, ~45 MB, bir kez)…");
            var zip = Path.Combine(k, "deno.zip");
            await Indir(DenoUrl, zip, ilerleme, "Deno", await BeklenenOzet(DenoOzetUrl, DenoZip, t), t);
            using (var z = ZipFile.OpenRead(zip))
                (z.GetEntry("deno.exe") ?? throw new HataMesaji("Deno arşivinde deno.exe yok.")).ExtractToFile(deno + ".yeni", true);
            File.Move(deno + ".yeni", deno, true);
            File.SetLastWriteTime(deno, DateTime.Now);
            try { File.Delete(zip); } catch { }
        }
        catch (Exception e) when (!t.IsCancellationRequested)
        {
            log(File.Exists(deno) ? "  Deno güncellenemedi, eskisi kullanılacak: " + e.Message
                : "  Uyarı: Deno indirilemedi, YouTube bazı şarkıları vermeyebilir: " + e.Message);
        }
    }

    // ================================================================== süreç
    /// <summary>Komutu çalıştırır; her stdout/stderr satırı için satir() çağrılır. İptalde süreç ağacı öldürülür.</summary>
    public static async Task<int> Calistir(string exe, IEnumerable<string> argumanlar, Action<string> satir, CancellationToken t)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in argumanlar) psi.ArgumentList.Add(a);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";
        using var p = new Process { StartInfo = psi };
        try { p.Start(); }
        catch (System.ComponentModel.Win32Exception e) { throw new HataMesaji($"{Path.GetFileName(exe)} çalıştırılamadı: {e.Message}"); }
        // Windows: süreç, Motor.exe kapanınca (çökse bile) birlikte öldürülen iş nesnesine (Job Object) bağlanır
        if (OperatingSystem.IsWindows()) IsNesnesi.Bagla(p);
        var kilit = new object();
        try
        {
            using var kayit = t.Register(() => Oldur(p));
            async Task Oku(StreamReader r)
            {
                string s;
                while ((s = await r.ReadLineAsync()) != null) lock (kilit) satir(s);
            }
            await Task.WhenAll(Oku(p.StandardOutput), Oku(p.StandardError));
            await p.WaitForExitAsync(CancellationToken.None);
        }
        finally { Oldur(p); }   // satır işleyicisi hata fırlatsa da yt-dlp / ffmpeg yetim kalmaz
        t.ThrowIfCancellationRequested();
        return p.ExitCode;
    }

    static void Oldur(Process p)
    {
        try { if (!p.HasExited) p.Kill(true); } catch { }
    }

    /// <summary>KILL_ON_JOB_CLOSE iş nesnesi: tutamacı Motor.exe kapanınca kapanır ve bağlı tüm alt süreçler ölür.</summary>
    [System.Runtime.Versioning.SupportedOSPlatform("windows")]
    static class IsNesnesi
    {
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct TemelSinir
        {
            public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
            public uint LimitFlags;
            public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass, SchedulingClass;
        }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct GcSayac { public ulong R1, R2, R3, R4, R5, R6; }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct GenisSinir
        {
            public TemelSinir Temel;
            public GcSayac Io;
            public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateJobObject(IntPtr a, string ad);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern bool SetInformationJobObject(IntPtr is_, int sinif, ref GenisSinir bilgi, uint boy);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        static extern bool AssignProcessToJobObject(IntPtr is_, IntPtr surec);

        const uint KillOnJobClose = 0x2000;
        static readonly Lazy<IntPtr> Tutamac = new(() =>
        {
            var h = CreateJobObject(IntPtr.Zero, null);
            if (h == IntPtr.Zero) return IntPtr.Zero;
            var b = new GenisSinir { Temel = new TemelSinir { LimitFlags = KillOnJobClose } };
            return SetInformationJobObject(h, 9, ref b, (uint)System.Runtime.InteropServices.Marshal.SizeOf<GenisSinir>()) ? h : IntPtr.Zero;
        });

        public static void Bagla(Process p)
        {
            try { if (Tutamac.Value != IntPtr.Zero) AssignProcessToJobObject(Tutamac.Value, p.Handle); } catch { }
        }
    }

    static readonly string[] Ortak = { "--encoding", "utf-8", "--no-warnings", "--ignore-config", "--no-colors" };

    /// <summary>yt-dlp -J --flat-playlist: arama ya da liste adresinden kayıtlar (indirmeden).</summary>
    static async Task<(string ad, List<JsonObject> kayitlar)> Listele(string ytdlp, string hedef, int? sinir, CancellationToken t)
    {
        var args = new List<string>(Ortak) { "-J", "--flat-playlist", "--skip-download" };
        if (sinir > 0) { args.Add("--playlist-items"); args.Add($"1-{sinir}"); }
        args.Add("--");              // adres / arama hiçbir zaman seçenek sayılmasın
        args.Add(hedef);
        var cikti = new StringBuilder();
        var hata = new List<string>();
        var kod = await Calistir(ytdlp, args, s =>
        {
            // -J tek satır JSON yazar (stdout); stderr'deki uyarılar karışmasın
            if (s.StartsWith("{", StringComparison.Ordinal) && cikti.Length == 0) cikti.Append(s);
            else if (s.StartsWith("ERROR", StringComparison.Ordinal)) hata.Add(s);
        }, t);
        if (cikti.Length == 0) throw new HataMesaji("YouTube'dan sonuç alınamadı" + (hata.Count > 0 ? ": " + hata[0] : "."));
        var j = JsonNode.Parse(cikti.ToString()) as JsonObject ?? new JsonObject();
        var kayitlar = j["entries"] is JsonArray e ? e.OfType<JsonObject>().ToList() : new List<JsonObject> { j };
        return (Str(j["title"]), kayitlar);
    }

    static string KayitUrl(JsonObject e)
    {
        var u = Str(e["webpage_url"]) ?? Str(e["url"]);
        if (u != null && u.StartsWith("http", StringComparison.Ordinal)) return u;
        var id = Str(e["id"]);
        return id != null ? "https://www.youtube.com/watch?v=" + id : null;
    }
    static double? Sure(JsonObject e) => e["duration"] is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;
    static string Kanal(JsonObject e) => Str(e["artist"]) ?? Str(e["channel"]) ?? Str(e["uploader"]) ?? "";

    /// <summary>Kayıtlardan orijinal sürümleri (filtre + süre + mükerrer) seçer.</summary>
    public static List<JsonObject> Sec(IEnumerable<JsonObject> kayitlar, string sorgu, int adet, bool filtre = true)
    {
        var gorulen = new HashSet<string>();
        var sonuc = new List<JsonObject>();
        foreach (var e in kayitlar)
        {
            var b = Str(e["title"]) ?? "";
            if (b.Length == 0 || b is "[Private video]" or "[Deleted video]") continue;
            if (filtre && (IstenmeyenSurum(b, sorgu) || !SureUygun(Sure(e)))) continue;
            var a = SarkiAnahtari(b);
            if (a.Length > 0 && !gorulen.Add(a)) continue;
            sonuc.Add(e);
            if (sonuc.Count >= adet) break;
        }
        return sonuc;
    }

    // ================================================================== muzik_ara: kuyruğa eklenecek parçalar
    public static async Task<JsonObject> Ara(JsonObject a, Is c)
    {
        string S(string k, string v = "") => a[k] is JsonValue jv && jv.TryGetValue<string>(out var s) ? s : a[k]?.ToString() ?? v;
        var mod = S("mod", "parca");
        var sorgu = Py.Strip(S("sorgu"));
        int adet = Math.Clamp(a["adet"] is JsonValue av && av.TryGetValue<double>(out var ad) ? (int)ad : 100, 1, 200);
        var parcalar = new List<Parca>();
        string baslik = null;

        if (mod == "parca")
        {
            if (sorgu.Length == 0) throw new HataMesaji("Şarkı adı ya da bağlantı yaz.");
            if (Regex.IsMatch(sorgu, @"^https?://")) parcalar.Add(new Parca(null, sorgu, null, null, null));
            else foreach (var p in sorgu.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0)) parcalar.Add(new Parca(p, null, p, null, null));
        }
        else if (mod == "sanatci")
        {
            if (sorgu.Length == 0) throw new HataMesaji("Sanatçı adı yaz.");
            if (Regex.IsMatch(sorgu, @"^https?://")) throw new HataMesaji("Bu bir bağlantı. Sanatçı adı yaz ya da 'YouTube listesi' / 'Spotify' modunu seç.");
            var (yt, _) = await AraclariHazirla(c.Log, (m, y) => AracOlay(c, m, y), c.T);
            foreach (var sanatci in sorgu.Split(',').Select(x => x.Trim()).Where(x => x.Length > 0))
            {
                c.Log($"♪ {sanatci}: en iyi {adet} orijinal şarkı aranıyor…");
                var (_, k) = await Listele(yt, $"ytsearch{Math.Min(400, adet * 2)}:{sanatci} şarkıları", null, c.T);
                var secilen = Sec(k, sanatci, adet);
                foreach (var e in secilen)
                {
                    var (_, b) = SanatciBaslik(Str(e["title"]), Kanal(e), sanatci);
                    parcalar.Add(new Parca(null, KayitUrl(e), b, sanatci, sanatci, Sure(e)));
                }
                c.Log($"  {secilen.Count} şarkı bulundu.");
            }
        }
        else if (mod == "youtube")
        {
            if (!Regex.IsMatch(sorgu, @"^https?://(www\.|m\.|music\.)?(youtube\.com|youtu\.be)/", RegexOptions.IgnoreCase))
                throw new HataMesaji("YouTube liste bağlantısı yapıştır (youtube.com/playlist?list=…).");
            var (yt, _) = await AraclariHazirla(c.Log, (m, y) => AracOlay(c, m, y), c.T);
            var (ad2, k) = await Listele(yt, sorgu, 500, c.T);
            baslik = ad2;
            foreach (var e in Sec(k, "", 500, filtre: false))
            {
                var (s, b) = SanatciBaslik(Str(e["title"]), Kanal(e));
                parcalar.Add(new Parca(null, KayitUrl(e), b, s, ad2 ?? "YouTube Listesi", Sure(e)));
            }
        }
        else if (mod == "spotify")
        {
            if (sorgu.Length == 0) throw new HataMesaji("Spotify bağlantısını ya da şarkı listesini yapıştır.");
            var linkler = Py.SplitLines(sorgu).Select(SpotifyLinki).Where(x => x != null).Select(x => x.Value).Distinct().ToList();
            foreach (var (tur, id) in linkler)
            {
                c.Log($"🎧 Spotify {(tur == "track" ? "parçası" : tur == "album" ? "albümü" : "listesi")} okunuyor…");
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(c.T);
                cts.CancelAfter(TimeSpan.FromSeconds(25));
                using var istek = new HttpRequestMessage(HttpMethod.Get, $"https://open.spotify.com/embed/{tur}/{id}");
                istek.Headers.Accept.ParseAdd("text/html");
                using var cevap = await Arama.Http.SendAsync(istek, cts.Token);
                if (!cevap.IsSuccessStatusCode) throw new HataMesaji($"Spotify cevap vermedi (HTTP {(int)cevap.StatusCode}). Liste herkese açık mı?");
                var (ad3, l) = SpotifyCoz(await cevap.Content.ReadAsStringAsync(cts.Token));
                baslik ??= ad3;
                foreach (var (s, b) in l)
                {
                    var ilk = s.Split(',')[0].Trim();
                    parcalar.Add(new Parca($"{ilk} - {b}", null, b, ilk.Length > 0 ? ilk : null, ad3 ?? "Spotify"));
                }
                c.Log($"  {l.Count} şarkı bulundu{(l.Count >= 100 ? " (Spotify'ın herkese açık sayfası en fazla 100 parça gösterebilir)" : "")}.");
            }
            if (linkler.Count == 0)
                foreach (var s in DuzListe(sorgu)) parcalar.Add(new Parca(s, null, s, null, "Spotify"));
        }
        else if (mod == "top")
        {
            var ulke = S("ulke", "TR");
            if (!Ulkeler.TryGetValue(ulke, out var ulkeAd)) { ulke = "TR"; ulkeAd = Ulkeler["TR"]; }
            adet = Math.Min(adet, 50);
            var (yt, _) = await AraclariHazirla(c.Log, (m, y) => AracOlay(c, m, y), c.T);
            var klasor = $"YouTube Top 50 {ulke}";
            c.Log($"📈 YouTube Top 50 ({ulke}) aranıyor…");
            List<JsonObject> k = null;
            try
            {
                // YouTube Music'in resmi haftalık listesi: "Top 100 Songs <Ülke>" (oynatma listesi araması)
                var aranan = $"Top 100 Songs {ulkeAd}";
                var (_, listeler) = await Listele(yt, "https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(aranan) + "&sp=EgIQAw%3D%3D", 10, c.T);
                var liste = listeler.FirstOrDefault(e => Metin.Norm(Str(e["title"]) ?? "").Contains(Metin.Norm(aranan)));
                if (liste != null && KayitUrl(liste) is { } lu && !lu.Contains("watch?v="))
                {
                    c.Log($"  Liste: {Str(liste["title"])}");
                    (_, k) = await Listele(yt, lu, adet, c.T);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException) { c.Log("  Resmi liste bulunamadı: " + e.Message); }
            if (k == null || k.Count == 0)
            {
                c.Log("  Resmi liste bulunamadı; eski yöntemle (popüler şarkı araması) aranıyor.");
                (_, k) = await Listele(yt, $"ytsearch{adet * 2}:top {(ulke == "Global" ? "global" : ulkeAd)} songs this week", null, c.T);
                k = Sec(k, "", adet);
            }
            foreach (var e in k.Take(adet))
            {
                var (s, b) = SanatciBaslik(Str(e["title"]), Kanal(e));
                parcalar.Add(new Parca(null, KayitUrl(e), b, s, klasor, Sure(e)));
            }
        }
        else throw new HataMesaji("Bilinmeyen müzik modu: " + mod);

        return new JsonObject
        {
            ["baslik"] = baslik,
            ["parcalar"] = new JsonArray(parcalar.Where(p => p.Url != null || p.Sorgu != null).Select(p => (JsonNode)new JsonObject
            {
                ["sorgu"] = p.Sorgu, ["url"] = p.Url, ["baslik"] = p.Baslik, ["sanatci"] = p.Sanatci, ["klasor"] = p.Klasor,
                ["sure"] = p.Sure.HasValue ? JsonValue.Create(p.Sure.Value) : null, ["mod"] = mod,
            }).ToArray()),
        };
    }

    static void AracOlay(Is c, string mesaj, double? yuzde) =>
        c.Olay("muzik", new JsonObject { ["tur"] = "arac", ["mesaj"] = mesaj, ["yuzde"] = yuzde.HasValue ? JsonValue.Create(yuzde.Value) : null });

    // ================================================================== muzik_indir: arka plan işi
    public static async Task<JsonObject> IndirHepsi(JsonObject a, Is c)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(c.T);
        Isler[c.Id] = cts;
        var t = cts.Token;
        int indi = 0, atlandi = 0, hatali = 0;
        string kok = "";
        try
        {
            kok = a["kok"] is JsonValue kv && kv.TryGetValue<string>(out var ks) && ks.Trim().Length > 0 ? ks.Trim() : VarsayilanKlasor();
            var kalite = a["kalite"]?.ToString() is "128" or "192" ? a["kalite"].ToString() : "320";
            bool sanatciKlasoru = a["sanatciKlasoru"] is not JsonValue sv || !sv.TryGetValue<bool>(out var sb) || sb;
            var liste = (a["parcalar"] as JsonArray ?? new()).OfType<JsonObject>().ToList();
            if (liste.Count == 0) throw new HataMesaji("İndirme sırası boş.");
            Directory.CreateDirectory(kok);
            var (yt, ffKlasor) = await AraclariHazirla(c.Log, (m, y) => AracOlay(c, m, y), t);
            var mevcut = MevcutAnahtarlar(kok);
            c.Log($"♪ {liste.Count} parça indirilecek ({kalite} kbps MP3) → {kok}");
            for (int i = 0; i < liste.Count; i++)
            {
                t.ThrowIfCancellationRequested();
                var p = liste[i];
                void Olay(string durum, double? yuzde = null, string mesaj = null, string dosya = null, string baslik = null) =>
                    c.Olay("muzik", new JsonObject
                    {
                        ["tur"] = "parca", ["sira"] = i, ["toplam"] = liste.Count, ["durum"] = durum,
                        ["yuzde"] = yuzde.HasValue ? JsonValue.Create(Math.Round(yuzde.Value, 1)) : null,
                        ["mesaj"] = mesaj, ["dosya"] = dosya, ["baslik"] = baslik,
                    });
                try
                {
                    var sonuc = await TekIndir(p, yt, ffKlasor, kok, kalite, sanatciKlasoru, mevcut, Olay, c, t);
                    if (sonuc == "indi") indi++; else if (sonuc == "atlandi") atlandi++; else hatali++;
                }
                catch (OperationCanceledException) when (t.IsCancellationRequested) { Olay("iptal"); throw; }
                catch (Exception e)
                {
                    hatali++;
                    var m = e is HataMesaji ? e.Message : $"{e.GetType().Name}: {e.Message}";
                    Olay("hata", mesaj: m);
                    c.Log($"   ! hata ({Str(p["baslik"]) ?? Str(p["sorgu"]) ?? Str(p["url"])}): {m}");
                }
            }
            c.Log($"✅ Müzik bitti: {indi} indi, {atlandi} zaten vardı, {hatali} hata. 📁 {kok}");
            return new JsonObject { ["indi"] = indi, ["atlandi"] = atlandi, ["hatali"] = hatali, ["klasor"] = kok, ["iptal"] = false };
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested && !c.T.IsCancellationRequested)
        {
            c.Log("Müzik indirme durduruldu.");
            return new JsonObject { ["indi"] = indi, ["atlandi"] = atlandi, ["hatali"] = hatali, ["klasor"] = kok, ["iptal"] = true };
        }
        finally { Isler.TryRemove(c.Id, out _); }
    }

    public static string VarsayilanKlasor()
    {
        var m = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (string.IsNullOrEmpty(m)) m = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Music");
        return Path.Combine(m, "UrunResimIndirici");
    }

    delegate void OlayFn(string durum, double? yuzde = null, string mesaj = null, string dosya = null, string baslik = null);

    static async Task<string> TekIndir(JsonObject p, string yt, string ffKlasor, string kok, string kalite, bool sanatciKlasoru,
        HashSet<string> mevcut, OlayFn olay, Is c, CancellationToken t)
    {
        var url = Str(p["url"]);
        var sorgu = Str(p["sorgu"]);
        var verilenSanatci = Str(p["sanatci"]);
        string baslik = Str(p["baslik"]), kanal = verilenSanatci;

        // Spotify / Spotify listesi gibi verilen sanatçı + başlıkta indirmeden mükerrer kontrolü
        if (verilenSanatci != null && baslik != null && mevcut.Contains(DosyaAnahtari(verilenSanatci, baslik)))
        {
            olay("atlandi", 100, "zaten var", baslik: $"{verilenSanatci} - {baslik}");
            return "atlandi";
        }
        if (url == null)
        {
            olay("araniyor", baslik: sorgu);
            // 5 aday taranır, filtreden geçen ilk orijinal seçilir (eski programdaki gibi); hiçbiri geçmezse ilki
            var (_, k) = await Listele(yt, $"ytsearch5:{sorgu}", null, t);
            var e = Sec(k, sorgu, 1).FirstOrDefault() ?? k.FirstOrDefault(x => Str(x["title"]) != null);
            if (e == null) { olay("hata", mesaj: "YouTube'da bulunamadı", baslik: sorgu); return "hata"; }
            url = KayitUrl(e);
            if (verilenSanatci == null || baslik == null) { baslik = Str(e["title"]); kanal = Kanal(e); }
        }
        if (baslik == null)
        {
            // Bağlantıyla verilen tek parça: adı öğren
            var (_, k) = await Listele(yt, url, 1, t);
            var e = k.FirstOrDefault();
            baslik = e != null ? Str(e["title"]) : "adsiz";
            kanal = e != null ? Kanal(e) : "";
        }
        var (sanatci, temizBaslik) = SanatciBaslik(baslik, kanal, verilenSanatci);
        var anahtar = DosyaAnahtari(sanatci, temizBaslik);
        var gorunen = $"{sanatci} - {temizBaslik}";
        if (mevcut.Contains(anahtar)) { olay("atlandi", 100, "zaten var", baslik: gorunen); return "atlandi"; }

        var altKlasor = sanatciKlasoru ? GuvenliAd(sanatci) : GuvenliAd(Str(p["klasor"]) ?? "Parçalar");
        var klasor = Path.Combine(kok, altKlasor);
        Directory.CreateDirectory(klasor);
        var dosyaAdi = GuvenliAd(gorunen);
        var hedef = Path.Combine(klasor, dosyaAdi + ".mp3");
        if (File.Exists(hedef)) { mevcut.Add(anahtar); olay("atlandi", 100, "zaten var", hedef, gorunen); return "atlandi"; }

        var args = new List<string>(Ortak)
        {
            "--newline", "--no-playlist", "--no-part", "-f", "bestaudio/best",
            "-x", "--audio-format", "mp3", "--audio-quality", kalite + "K", "--embed-metadata",
            "-o", Path.Combine(klasor, dosyaAdi).Replace("%", "%%") + ".%(ext)s",   // klasör adındaki % de kaçırılır
        };
        if (ffKlasor != null) { args.Add("--ffmpeg-location"); args.Add(ffKlasor); }
        args.Add("--");
        args.Add(url);
        olay("iniyor", 0, baslik: gorunen);
        var hatalar = new List<string>();
        double son = -1;
        int kod;
        try
        {
            kod = await Calistir(yt, args, s =>
            {
                var y = IlerlemeAyikla(s);
                if (y.HasValue && y.Value - son >= 2) { son = y.Value; olay("iniyor", y.Value * 0.9, baslik: gorunen); }
                else if (s.StartsWith("[ExtractAudio]", StringComparison.Ordinal)) olay("donusturuluyor", 92, baslik: gorunen);
                else if (s.StartsWith("ERROR", StringComparison.Ordinal)) hatalar.Add(s);
            }, t);
        }
        catch (OperationCanceledException)
        {
            YarimSil(klasor, dosyaAdi);
            throw;
        }
        if (kod != 0 || !File.Exists(hedef))
        {
            YarimSil(klasor, dosyaAdi);
            var m = hatalar.Count > 0 ? hatalar[^1].Replace("ERROR: ", "") : $"yt-dlp çıkış kodu {kod}";
            olay("hata", mesaj: m.Length > 200 ? m[..200] : m, baslik: gorunen);
            c.Log($"   ! {gorunen}: {m}");
            return "hata";
        }
        mevcut.Add(anahtar);
        olay("bitti", 100, dosya: hedef, baslik: gorunen);
        c.Log($"   ✓ indirildi: {gorunen}");
        return "indi";
    }

    // yt-dlp / ffmpeg ara dosyaları: "ad.webm", "ad.m4a", "ad.temp.mp3", "ad.webm.part", "ad.mp3" …
    static readonly Regex AraDosya = new(@"^\.(?:temp\.)?[A-Za-z0-9]{2,5}(?:\.part)?(?:\.ytdl)?$", RegexOptions.CultureInvariant);

    /// <summary>
    /// Yarım kalan indirmenin dosyalarını siler. Hedef .mp3 indirmeden önce yoktu (varsa "zaten var" denip atlanır),
    /// bu yüzden iptal / hata sonrası kalan .mp3 de yarımdır (dönüştürme yarıda kesilmiş olabilir) ve silinir.
    /// Yalnızca bu parçanın adıyla başlayıp bilinen ara uzantıyla biten dosyalar silinir; başka şarkıya dokunulmaz.
    /// </summary>
    internal static void YarimSil(string klasor, string dosyaAdi)
    {
        try
        {
            foreach (var f in Directory.GetFiles(klasor))
            {
                var ad = Path.GetFileName(f);
                if (ad.Length > dosyaAdi.Length && ad.StartsWith(dosyaAdi, StringComparison.Ordinal) && AraDosya.IsMatch(ad[dosyaAdi.Length..]))
                    try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }
}
