using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SkiaSharp;

namespace UrunMotor;

/// <summary>
/// Tek Resim: ürün listesinden, firmadan ve POS çıktısından bağımsız mod. Bir ürün adı ya da kelime yazılır,
/// tek bir resim bulunup kaydedilir (ya da panoya kopyalanır / kütüphaneye eklenir).
/// Kaynaklar:
///   web       : mevcut DuckDuckGo → Bing araması ve alaka puanı (Arama.cs); lisansı bilinmez
///   openverse : api.openverse.org (anahtarsız, anonim sınırlara uyulur)
///   wikimedia : commons.wikimedia.org API (anahtarsız)
///   pexels / pixabay : yalnızca kullanıcı kendi ücretsiz anahtarını girdiyse
///   stok      : yukarıdaki ücretsiz stok kaynaklarının hepsi (anahtarı olanlar dahil)
/// Çözünürlük önemsizdir: resim varsayılan olarak indirildiği gibi (asıl boyut, JPG/PNG aynen; WebP vb. PNG'ye) kaydedilir;
/// 600×600 yalnızca isteğe bağlı "Boyutlandır" seçeneğiyle yapılır.
/// Komutlar: tek_ara, tek_onizle, tek_kaydet, tek_atif, tek_kategoriler (Komutlar.cs "tek_" ile başlayanları buraya yollar).
/// </summary>
public static class TekResim
{
    public const int SayfaBoyu = 20;
    public const long MaksBayt = 15L * 1024 * 1024;
    public const int IndirmeSaniye = 20;

    /// <summary>Openverse / Wikimedia kurallarına uygun, tanımlayıcı (ASCII) kimlik.</summary>
    static string ApiUa => $"UrunResimIndirici/{Program.Surum} (masaustu uygulama; tek resim arama)";

    static readonly HttpClient Api = YeniApi();
    static HttpClient YeniApi()
    {
        var h = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        }) { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.ParseAdd(ApiUa);
        h.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return h;
    }

    // ================================================================== sonuç
    public sealed record Sonuc(string Url, string Kucuk, int Genislik, int Yukseklik, string Kaynak, string Lisans,
        string Yazar, string SayfaUrl, string Baslik = "", string LisansUrl = "", string Saglayici = "");

    public static JsonObject Json(Sonuc s) => new()
    {
        ["url"] = s.Url, ["kucuk"] = s.Kucuk, ["genislik"] = s.Genislik, ["yukseklik"] = s.Yukseklik,
        ["kaynak"] = s.Kaynak, ["lisans"] = s.Lisans, ["yazar"] = s.Yazar, ["sayfaUrl"] = s.SayfaUrl,
        ["baslik"] = s.Baslik, ["lisansUrl"] = s.LisansUrl, ["saglayici"] = s.Saglayici,
    };

    public const string WebLisans = "Bilinmiyor (telif sahibine ait olabilir)";

    // ================================================================== ayrıştırıcılar (ağsız test edilir)
    static string Str(JsonElement e, string k) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(k, out var v)
            ? v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : v.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? "" : v.ToString()
            : "";
    static int Int(JsonElement e, string k)
    {
        if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(k, out var v)) return 0;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n;
        return v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out n) ? n : 0;
    }

    static readonly Regex Etiket = new("<[^>]+>", RegexOptions.CultureInvariant);
    static readonly Regex Bosluk = new(@"\s+", RegexOptions.CultureInvariant);
    /// <summary>Wikimedia "Artist" gibi HTML alanlarını düz metne çevirir.</summary>
    public static string HtmlDuz(string s) => Bosluk.Replace(WebUtility.HtmlDecode(Etiket.Replace(s ?? "", " ")), " ").Trim();

    /// <summary>Openverse lisans kodu → okunur ad ("by-sa", "4.0" → "CC BY-SA 4.0"; "cc0" → "CC0 1.0"; "pdm" → "Kamu malı").</summary>
    public static string OpenverseLisans(string kod, string surum)
    {
        kod = (kod ?? "").Trim().ToLowerInvariant();
        surum = (surum ?? "").Trim();
        if (kod == "pdm") return "Kamu malı (Public Domain Mark)";
        if (kod == "cc0") return "CC0 " + (surum.Length > 0 ? surum : "1.0");
        if (kod.Length == 0) return "Bilinmiyor";
        return ("CC " + kod.ToUpperInvariant() + " " + surum).Trim();
    }

    public static List<Sonuc> OpenverseCoz(string json)
    {
        var l = new List<Sonuc>();
        using var d = JsonDocument.Parse(json);
        if (!d.RootElement.TryGetProperty("results", out var rs) || rs.ValueKind != JsonValueKind.Array) return l;
        foreach (var r in rs.EnumerateArray())
        {
            var url = Str(r, "url");
            if (!Uri.TryCreate(url, UriKind.Absolute, out _)) continue;
            var kaynak = Str(r, "source");
            if (kaynak.Length == 0) kaynak = Str(r, "provider");
            l.Add(new Sonuc(url, Str(r, "thumbnail") is { Length: > 0 } th ? th : url, Int(r, "width"), Int(r, "height"),
                "Openverse" + (kaynak.Length > 0 ? " · " + kaynak : ""), OpenverseLisans(Str(r, "license"), Str(r, "license_version")),
                Str(r, "creator"), Str(r, "foreign_landing_url"), Str(r, "title"), Str(r, "license_url"), "openverse"));
        }
        return l;
    }

    public const int WikiKucuk = 330, WikiBuyuk = 1280;

    /// <summary>Commons API (formatversion=2, generator=search, prop=imageinfo, extmetadata) cevabı.</summary>
    public static List<Sonuc> WikimediaCoz(string json)
    {
        var l = new List<(int sira, Sonuc s)>();
        using var d = JsonDocument.Parse(json);
        if (!d.RootElement.TryGetProperty("query", out var q) || !q.TryGetProperty("pages", out var ps)) return new();
        IEnumerable<JsonElement> sayfalar = ps.ValueKind == JsonValueKind.Array ? ps.EnumerateArray()
            : ps.ValueKind == JsonValueKind.Object ? ps.EnumerateObject().Select(x => x.Value) : Enumerable.Empty<JsonElement>();
        foreach (var p in sayfalar)
        {
            if (!p.TryGetProperty("imageinfo", out var ii) || ii.ValueKind != JsonValueKind.Array || ii.GetArrayLength() == 0) continue;
            var i = ii[0];
            var mime = Str(i, "mime");
            if (mime.Length > 0 && !mime.StartsWith("image/", StringComparison.Ordinal) || mime == "image/svg+xml") continue;
            var asil = Str(i, "url");
            var kucuk = Str(i, "thumburl");
            if (asil.Length == 0) continue;
            int w = Int(i, "width"), h = Int(i, "height");
            // Büyük dosyalar yerine 1280 px küçültülmüş hali indirilir (15 MB sınırı, hız)
            var indir = asil;
            if (kucuk.Length > 0 && (w > WikiBuyuk || mime is not ("image/jpeg" or "image/png" or "image/webp" or "image/gif")))
            {
                var yeni = kucuk.Replace($"/{WikiKucuk}px-", $"/{WikiBuyuk}px-").Replace($"-{WikiKucuk}px-", $"-{WikiBuyuk}px-");
                if (yeni != kucuk) indir = yeni;
                if (w > WikiBuyuk && w > 0) { h = (int)Math.Round((double)h * WikiBuyuk / w); w = WikiBuyuk; }
            }
            string Meta(string k) => i.TryGetProperty("extmetadata", out var em) && em.TryGetProperty(k, out var m) ? HtmlDuz(Str(m, "value")) : "";
            var lisans = Meta("LicenseShortName");
            var baslik = Str(p, "title");
            if (baslik.StartsWith("File:", StringComparison.Ordinal)) baslik = baslik[5..];
            baslik = Regex.Replace(baslik, @"\.(jpe?g|png|gif|webp|tiff?)$", "", RegexOptions.IgnoreCase);
            l.Add((Int(p, "index"), new Sonuc(indir, kucuk.Length > 0 ? kucuk : asil, w, h, "Wikimedia Commons",
                lisans.Length > 0 ? lisans : "Bilinmiyor", Meta("Artist"), Str(i, "descriptionurl"), baslik, Meta("LicenseUrl"), "wikimedia")));
        }
        return l.OrderBy(x => x.sira).Select(x => x.s).ToList();
    }

    public static List<Sonuc> PexelsCoz(string json)
    {
        var l = new List<Sonuc>();
        using var d = JsonDocument.Parse(json);
        if (!d.RootElement.TryGetProperty("photos", out var rs) || rs.ValueKind != JsonValueKind.Array) return l;
        foreach (var r in rs.EnumerateArray())
        {
            if (!r.TryGetProperty("src", out var src)) continue;
            var buyuk = Str(src, "large2x");
            if (buyuk.Length == 0) buyuk = Str(src, "original");
            if (buyuk.Length == 0) continue;
            l.Add(new Sonuc(buyuk, Str(src, "medium") is { Length: > 0 } m ? m : buyuk, Int(r, "width"), Int(r, "height"), "Pexels",
                "Pexels Lisansı", Str(r, "photographer"), Str(r, "url"), Str(r, "alt"), "https://www.pexels.com/license/", "pexels"));
        }
        return l;
    }

    public static List<Sonuc> PixabayCoz(string json)
    {
        var l = new List<Sonuc>();
        using var d = JsonDocument.Parse(json);
        if (!d.RootElement.TryGetProperty("hits", out var rs) || rs.ValueKind != JsonValueKind.Array) return l;
        foreach (var r in rs.EnumerateArray())
        {
            var buyuk = Str(r, "largeImageURL");
            if (buyuk.Length == 0) buyuk = Str(r, "webformatURL");
            if (buyuk.Length == 0) continue;
            l.Add(new Sonuc(buyuk, Str(r, "previewURL") is { Length: > 0 } p ? p : buyuk, Int(r, "imageWidth"), Int(r, "imageHeight"), "Pixabay",
                "Pixabay İçerik Lisansı", Str(r, "user"), Str(r, "pageURL"), Str(r, "tags"), "https://pixabay.com/service/license-summary/", "pixabay"));
        }
        return l;
    }

    /// <summary>Web araması (DuckDuckGo / Bing) sonucu → Sonuc.</summary>
    public static Sonuc WebSonuc(IReadOnlyDictionary<string, string> r)
    {
        string Al(string k) => r.TryGetValue(k, out var v) ? v ?? "" : "";
        int.TryParse(Al("width"), out var w);
        int.TryParse(Al("height"), out var h);
        var sayfa = Al("url");
        var site = Uri.TryCreate(sayfa, UriKind.Absolute, out var u) ? Regex.Replace(u.Host, "^www\\.", "") : Al("source");
        var kucuk = Al("thumbnail");
        return new Sonuc(Al("image"), kucuk.StartsWith("http", StringComparison.Ordinal) ? kucuk : Al("image"), w, h,
            "Web" + (site.Length > 0 ? " · " + site : ""), WebLisans, "", sayfa, Al("title"), "", "web");
    }

    // ================================================================== atıf metni
    public static string AtifMetni(JsonObject a)
    {
        string S(string k) => a?[k] is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : "";
        var satir = new List<string>();
        if (S("baslik").Length > 0) satir.Add($"Resim: \"{S("baslik")}\"");
        satir.Add("Yazar: " + (S("yazar").Length > 0 ? S("yazar") : "Bilinmiyor"));
        satir.Add("Lisans: " + (S("lisans").Length > 0 ? S("lisans") : "Bilinmiyor") + (S("lisansUrl").Length > 0 ? $" ({S("lisansUrl")})" : ""));
        if (S("kaynak").Length > 0) satir.Add("Kaynak: " + S("kaynak"));
        if (S("sayfaUrl").Length > 0) satir.Add("Sayfa: " + S("sayfaUrl"));
        return string.Join(Environment.NewLine, satir);
    }

    // ================================================================== resim işleme
    /// <summary>Baytlar resim olarak açılabiliyor mu (boyut sınırı dahil)?</summary>
    public static bool ResimMi(byte[] veri)
    {
        if (veri == null || veri.Length < 16 || veri.Length > MaksBayt) return false;
        using var b = Resim.Coz(veri);
        return b != null && b.Width > 0 && b.Height > 0;
    }

    /// <summary>Kaynağın biçimi: "jpg", "png", "webp", "gif", "bmp", … (açılamazsa "").</summary>
    public static string KaynakBicimi(byte[] veri)
    {
        try
        {
            using var kod = Resim.KodAc(veri);
            if (kod == null) return "";
            return kod.EncodedFormat switch
            {
                SKEncodedImageFormat.Jpeg => "jpg", SKEncodedImageFormat.Png => "png", SKEncodedImageFormat.Webp => "webp",
                SKEncodedImageFormat.Gif => "gif", SKEncodedImageFormat.Bmp => "bmp", SKEncodedImageFormat.Ico => "ico",
                SKEncodedImageFormat.Heif => "heif", _ => kod.EncodedFormat.ToString().ToLowerInvariant(),
            };
        }
        catch { return ""; }
    }

    /// <summary>
    /// Çıktı resmi. Varsayılan (boyutlandir=false, bicim="asil"): çözünürlük değişmez; JPG / PNG kaynak olduğu gibi
    /// (bayt bayt) yazılır, WebP / GIF / BMP gibi diğer biçimler PNG'ye çevrilir. bicim "jpg" / "png" ise o biçime çevrilir.
    /// boyutlandir=true (isteğe bağlı): 600×600 kare; dolgu=true oran korunup beyaz zemine ortalanır (Resim.Kare),
    /// dolgu=false ortadan kırpılır. JPG'de saydam alanlar beyaz olur.
    /// </summary>
    public static (byte[] veri, string uzanti) Isle(byte[] veri, bool boyutlandir = false, bool dolgu = false, string bicim = "asil")
    {
        var kaynak = KaynakBicimi(veri);
        if (kaynak.Length == 0 || !ResimMi(veri)) throw new HataMesaji("İndirilen dosya resim değil (açılamadı).");
        bicim = (bicim ?? "asil").Trim().ToLowerInvariant();
        if (bicim == "jpeg") bicim = "jpg";
        if (bicim is not ("jpg" or "png")) bicim = "asil";
        var hedef = bicim != "asil" ? bicim : kaynak is "jpg" or "png" ? kaynak : "png";
        if (!boyutlandir && hedef == kaynak) return (veri, kaynak);

        using var img = Resim.Coz(veri) ?? throw new HataMesaji("İndirilen dosya resim değil (açılamadı).");
        using var sonuc = !boyutlandir ? img.Copy() : dolgu ? Resim.Kare(img) : KareKirp(img);
        if (hedef == "png")
        {
            using var im = SKImage.FromBitmap(sonuc);
            using var d = im.Encode(SKEncodedImageFormat.Png, 100);
            return (d.ToArray(), "png");
        }
        using var duz = new SKBitmap(sonuc.Width, sonuc.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(duz))
        {
            c.Clear(SKColors.White);
            c.DrawBitmap(sonuc, 0, 0);
        }
        return (Resim.Jpeg(duz, 92), "jpg");
    }

    /// <summary>Ortadan kare kırpıp 600×600'e ölçekler.</summary>
    public static SKBitmap KareKirp(SKBitmap img)
    {
        int k = Math.Min(img.Width, img.Height);
        int x = (img.Width - k) / 2, y = (img.Height - k) / 2;
        var t = new SKBitmap(Resim.Boyut, Resim.Boyut, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(t);
        c.Clear(SKColors.Transparent);
        using var p = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        c.DrawBitmap(img, new SKRect(x, y, x + k, y + k), new SKRect(0, 0, Resim.Boyut, Resim.Boyut), p);
        return t;
    }

    /// <summary>Hedef dosyanın uzantısını gerçek çıktı biçimine uydurur (ör. "a.jpg" + png → "a.png").</summary>
    /// <summary>Windows'ta dosya adı en fazla 255 karakter: çok uzun adları 100 karaktere (kelime sınırında) kısaltır.</summary>
    public static string AdKisalt(string hedef, int azami = 100)
    {
        var ad = Path.GetFileNameWithoutExtension(hedef);
        if (ad.Length <= azami) return hedef;
        // sondaki _01 gibi sıra numarası korunur
        var m = System.Text.RegularExpressions.Regex.Match(ad, @"_\d+$");
        var ek = m.Success ? m.Value : "";
        var govde = ad[..^ek.Length];
        var kes = govde[..Math.Min(govde.Length, azami - ek.Length)];
        var b = kes.LastIndexOf(' ');
        if (b > azami / 2) kes = kes[..b];
        kes = kes.TrimEnd('.', ' ');
        return Path.Combine(Path.GetDirectoryName(hedef) ?? "", kes + ek + Path.GetExtension(hedef));
    }

    public static string UzantiUydur(string hedef, string uzanti)
    {
        var e = Path.GetExtension(hedef).TrimStart('.').ToLowerInvariant();
        if (e == uzanti || (uzanti == "jpg" && e == "jpeg")) return hedef;
        return Path.ChangeExtension(hedef, "." + uzanti);
    }

    // ================================================================== indirme
    // Son indirilen birkaç resim bellekte tutulur: önizle → kaydet → panoya kopyala aynı dosyayı tekrar indirmez.
    static readonly object OnbellekKilit = new();
    static readonly LinkedList<(string url, byte[] veri)> Onbellek = new();

    static byte[] OnbellekAl(string url)
    {
        lock (OnbellekKilit)
            foreach (var x in Onbellek) if (x.url == url) return x.veri;
        return null;
    }
    static void OnbellekKoy(string url, byte[] veri)
    {
        lock (OnbellekKilit)
        {
            for (var n = Onbellek.First; n != null; n = n.Next) if (n.Value.url == url) { Onbellek.Remove(n); break; }
            Onbellek.AddFirst((url, veri));
            while (Onbellek.Count > 6) Onbellek.RemoveLast();
        }
    }

    /// <summary>Resmi indirir: en çok 15 MB, 20 sn; baytlar resim olarak açılmazsa hata.</summary>
    public static async Task<byte[]> Indir(string url, string sayfaUrl, CancellationToken t)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http"))
            throw new HataMesaji("Geçersiz resim adresi.");
        if (OnbellekAl(url) is { } eski) return eski;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(t);
        cts.CancelAfter(TimeSpan.FromSeconds(IndirmeSaniye));
        byte[] veri;
        try
        {
            using var istek = new HttpRequestMessage(HttpMethod.Get, u);
            istek.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
            if (Uri.TryCreate(sayfaUrl, UriKind.Absolute, out var s) && s.Scheme == "https") istek.Headers.Referrer = s;
            var istemci = u.Host.EndsWith("wikimedia.org", StringComparison.OrdinalIgnoreCase) ? Api : Arama.Http;
            using var c = await istemci.SendAsync(istek, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            if (!c.IsSuccessStatusCode) throw new HataMesaji($"Resim indirilemedi (HTTP {(int)c.StatusCode}).");
            if (c.Content.Headers.ContentLength > MaksBayt) throw new HataMesaji("Resim 15 MB'tan büyük, indirilmedi.");
            await using var akis = await c.Content.ReadAsStreamAsync(cts.Token);
            using var ms = new MemoryStream();
            var tampon = new byte[81920];
            int n;
            while ((n = await akis.ReadAsync(tampon, cts.Token)) > 0)
            {
                ms.Write(tampon, 0, n);
                if (ms.Length > MaksBayt) throw new HataMesaji("Resim 15 MB'tan büyük, indirilmedi.");
            }
            veri = ms.ToArray();
        }
        catch (OperationCanceledException) when (!t.IsCancellationRequested)
        {
            throw new HataMesaji($"Resim {IndirmeSaniye} saniyede inmedi (zaman aşımı).");
        }
        catch (HttpRequestException e)
        {
            throw new HataMesaji("Resim indirilemedi: " + e.Message);
        }
        if (!ResimMi(veri)) throw new HataMesaji("İndirilen dosya resim değil (sayfa ya da bozuk dosya geldi).");
        OnbellekKoy(url, veri);
        return veri;
    }

    // ================================================================== arama
    sealed record Kayit(DateTime Zaman, List<Sonuc> Liste);
    static readonly ConcurrentDictionary<string, Kayit> AramaOnbellek = new();
    static readonly TimeSpan OnbellekSure = TimeSpan.FromMinutes(15);

    static async Task<List<Sonuc>> Onbellekli(string anahtar, Func<Task<List<Sonuc>>> getir)
    {
        if (AramaOnbellek.TryGetValue(anahtar, out var k) && DateTime.UtcNow - k.Zaman < OnbellekSure) return k.Liste;
        var l = await getir();
        if (AramaOnbellek.Count > 200)
            foreach (var x in AramaOnbellek.Where(x => DateTime.UtcNow - x.Value.Zaman >= OnbellekSure).ToList()) AramaOnbellek.TryRemove(x.Key, out _);
        AramaOnbellek[anahtar] = new Kayit(DateTime.UtcNow, l);
        return l;
    }

    static async Task<string> JsonAl(string url, CancellationToken t, Action<HttpRequestMessage> ek = null, string ad = "", Action<TimeSpan> sinir = null)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(t);
        cts.CancelAfter(TimeSpan.FromSeconds(20));
        using var istek = new HttpRequestMessage(HttpMethod.Get, url);
        ek?.Invoke(istek);
        HttpResponseMessage c;
        try { c = await Api.SendAsync(istek, cts.Token); }
        catch (OperationCanceledException) when (!t.IsCancellationRequested) { throw new HataMesaji($"{ad} cevap vermedi (zaman aşımı)."); }
        using (c)
        {
            if (c.StatusCode == (HttpStatusCode)429)
            {
                var bekle = c.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(60);
                sinir?.Invoke(bekle);
                throw new HataMesaji($"{ad} istek sınırı doldu; {Math.Ceiling(bekle.TotalSeconds)} sn sonra tekrar dene.");
            }
            if ((c.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden || (c.StatusCode == HttpStatusCode.BadRequest && ad == "Pixabay"))
                && ad is "Pexels" or "Pixabay")
                throw new HataMesaji($"{ad} anahtarı geçersiz (Ayarlar'dan kontrol et).");
            if (!c.IsSuccessStatusCode) throw new HataMesaji($"{ad} hata verdi (HTTP {(int)c.StatusCode}).");
            return await c.Content.ReadAsStringAsync(cts.Token);
        }
    }

    // Openverse anonim kullanım: istekler arası en az 1,5 sn; 429 gelirse Retry-After kadar hiç istek atılmaz.
    // Anonim istemci en çok 20'lik sayfalarla ilk 240 sonuca erişebilir.
    public const int OpenverseMaksSayfa = 12;
    static readonly SemaphoreSlim OpenverseKilit = new(1, 1);
    static DateTime _openverseSon = DateTime.MinValue, _openverseYasak = DateTime.MinValue;

    static async Task<List<Sonuc>> Openverse(string sorgu, int sayfa, bool ticari, CancellationToken t)
    {
        if (sayfa > OpenverseMaksSayfa) return new();
        return await Onbellekli($"ov|{ticari}|{sorgu}|{sayfa}", async () =>
        {
            await OpenverseKilit.WaitAsync(t);
            try
            {
                if (DateTime.UtcNow < _openverseYasak)
                    throw new HataMesaji($"Openverse istek sınırı doldu; {Math.Ceiling((_openverseYasak - DateTime.UtcNow).TotalSeconds)} sn sonra tekrar dene.");
                var bekle = _openverseSon.AddSeconds(1.5) - DateTime.UtcNow;
                if (bekle > TimeSpan.Zero) await Task.Delay(bekle, t);
                _openverseSon = DateTime.UtcNow;
                var url = $"https://api.openverse.org/v1/images/?q={Uri.EscapeDataString(sorgu)}&page={sayfa}&page_size={SayfaBoyu}&mature=false"
                          + (ticari ? "&license_type=commercial" : "");
                return OpenverseCoz(await JsonAl(url, t, null, "Openverse", b => _openverseYasak = DateTime.UtcNow + b));
            }
            finally { OpenverseKilit.Release(); }
        });
    }

    static readonly string[] TicariOlmayan = { "nc", "noncommercial", "non-commercial", "nd" };

    static async Task<List<Sonuc>> Wikimedia(string sorgu, int sayfa, bool ticari, CancellationToken t)
    {
        var l = await Onbellekli($"wm|{sorgu}|{sayfa}", async () =>
        {
            var url = "https://commons.wikimedia.org/w/api.php?action=query&format=json&formatversion=2&maxlag=5"
                      + $"&generator=search&gsrnamespace=6&gsrlimit={SayfaBoyu}&gsroffset={(sayfa - 1) * SayfaBoyu}"
                      + $"&gsrsearch={Uri.EscapeDataString("filetype:bitmap " + sorgu)}"
                      + $"&prop=imageinfo&iiprop=url|size|mime|extmetadata&iiurlwidth={WikiKucuk}"
                      + "&iiextmetadatafilter=LicenseShortName|LicenseUrl|Artist";
            return WikimediaCoz(await JsonAl(url, t, null, "Wikimedia Commons"));
        });
        // Commons NC kabul etmez; yine de lisans adında NC/ND geçenler ticari seçimde çıkarılır
        return ticari ? l.Where(s => !TicariOlmayan.Any(k => Regex.IsMatch(s.Lisans.ToLowerInvariant(), $@"(^|[\s\-]){Regex.Escape(k)}($|[\s\-])"))).ToList() : l;
    }

    static Task<List<Sonuc>> Pexels(string sorgu, int sayfa, string anahtar, CancellationToken t) =>
        Onbellekli($"px|{sorgu}|{sayfa}", async () => PexelsCoz(await JsonAl(
            $"https://api.pexels.com/v1/search?query={Uri.EscapeDataString(sorgu)}&per_page={SayfaBoyu}&page={sayfa}",
            t, i => i.Headers.TryAddWithoutValidation("Authorization", anahtar), "Pexels")));

    static Task<List<Sonuc>> Pixabay(string sorgu, int sayfa, string anahtar, CancellationToken t) =>
        Onbellekli($"pb|{sorgu}|{sayfa}", async () => PixabayCoz(await JsonAl(
            $"https://pixabay.com/api/?key={Uri.EscapeDataString(anahtar)}&q={Uri.EscapeDataString(sorgu)}&image_type=photo&safesearch=true&per_page={SayfaBoyu}&page={sayfa}",
            t, null, "Pixabay")));

    /// <summary>Web araması: ilk istekte ~100 sonuç alınır, sayfalar bellekten verilir.</summary>
    static async Task<List<Sonuc>> Web(string sorgu, int sayfa, Action<string> log, CancellationToken t)
    {
        var hepsi = await Onbellekli("web|" + sorgu, async () =>
        {
            var r = await Arama.ResimAra(sorgu, 13, log, sorgu, t, yemek: false);
            var gorulen = new HashSet<string>(StringComparer.Ordinal);
            return r.Select(WebSonuc).Where(s => s.Url.Length > 0 && gorulen.Add(s.Url)).ToList();
        });
        return hepsi.Skip((sayfa - 1) * SayfaBoyu).Take(SayfaBoyu).ToList();
    }

    /// <summary>Birden çok kaynağın sonuçlarını sırayla karıştırır (her kaynaktan birer).</summary>
    public static List<Sonuc> Karistir(IList<List<Sonuc>> listeler)
    {
        var l = new List<Sonuc>();
        for (int i = 0; listeler.Any(x => i < x.Count); i++)
            foreach (var x in listeler) if (i < x.Count) l.Add(x[i]);
        return l;
    }

    public static async Task<List<Sonuc>> Ara(string sorgu, string kaynak, int sayfa, bool ticari, string pexels, string pixabay, Action<string> log, CancellationToken t)
    {
        sorgu = Bosluk.Replace(sorgu ?? "", " ").Trim();
        if (sorgu.Length == 0) throw new HataMesaji("Aranacak ürün adını ya da kelimeyi yaz.");
        if (sorgu.Length > 200) sorgu = sorgu[..200];
        sayfa = Math.Clamp(sayfa, 1, 50);
        kaynak = (kaynak ?? "web").Trim().ToLowerInvariant();
        switch (kaynak)
        {
            case "web": return await Web(sorgu, sayfa, log, t);
            case "openverse": return await Openverse(sorgu, sayfa, ticari, t);
            case "wikimedia": return await Wikimedia(sorgu, sayfa, ticari, t);
            case "pexels":
                if (string.IsNullOrWhiteSpace(pexels)) throw new HataMesaji("Pexels için Ayarlar'a kendi ücretsiz anahtarını gir.");
                return await Pexels(sorgu, sayfa, pexels.Trim(), t);
            case "pixabay":
                if (string.IsNullOrWhiteSpace(pixabay)) throw new HataMesaji("Pixabay için Ayarlar'a kendi ücretsiz anahtarını gir.");
                return await Pixabay(sorgu, sayfa, pixabay.Trim(), t);
            case "stok":
            {
                var isler = new List<(string ad, Task<List<Sonuc>> is_)>
                {
                    ("Openverse", Openverse(sorgu, sayfa, ticari, t)), ("Wikimedia Commons", Wikimedia(sorgu, sayfa, ticari, t)),
                };
                if (!string.IsNullOrWhiteSpace(pexels)) isler.Add(("Pexels", Pexels(sorgu, sayfa, pexels.Trim(), t)));
                if (!string.IsNullOrWhiteSpace(pixabay)) isler.Add(("Pixabay", Pixabay(sorgu, sayfa, pixabay.Trim(), t)));
                var listeler = new List<List<Sonuc>>();
                var hatalar = new List<string>();
                foreach (var (ad, i) in isler)
                {
                    try { listeler.Add(await i); }
                    catch (OperationCanceledException) when (t.IsCancellationRequested) { throw; }
                    catch (Exception e) { hatalar.Add(e is HataMesaji ? e.Message : $"{ad}: {e.Message}"); }
                }
                foreach (var h in hatalar) log("  " + h);
                if (listeler.Count == 0) throw new HataMesaji("Stok kaynaklarına ulaşılamadı. " + string.Join(" ", hatalar));
                return Karistir(listeler);
            }
            default: throw new HataMesaji("Bilinmeyen kaynak: " + kaynak);
        }
    }

    // ================================================================== geçici dosyalar
    public static string GeciciKlasor()
    {
        var k = Path.Combine(Path.GetTempPath(), "urun_tek_resim");
        Directory.CreateDirectory(k);
        return k;
    }

    static int _temizlendi;
    static void EskiGecicileriSil()
    {
        if (Interlocked.Exchange(ref _temizlendi, 1) == 1) return;
        try
        {
            foreach (var f in Directory.GetFiles(GeciciKlasor()))
                try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddDays(-1)) File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // ================================================================== komutlar
    static string S(JsonObject a, string k, string v = "") =>
        a[k] is JsonValue j && j.TryGetValue<string>(out var s) ? s : a[k] is JsonValue n ? n.ToJsonString() : v;
    static bool B(JsonObject a, string k, bool v) => a[k] is JsonValue j && j.TryGetValue<bool>(out var b) ? b : v;
    static int I(JsonObject a, string k, int v)
    {
        if (a[k] is not JsonValue j) return v;
        if (j.GetValueKind() == JsonValueKind.Number) return (int)Math.Round(j.GetValue<double>());
        return j.TryGetValue<string>(out var s) && int.TryParse(s, out var n) ? n : v;
    }

    /// <summary>Kaynak (url ya da yerel dosya) baytları.</summary>
    static async Task<byte[]> Kaynak(JsonObject a, Is c)
    {
        var yerel = S(a, "yerelDosya");
        if (yerel.Length > 0)
        {
            if (!File.Exists(yerel)) throw new HataMesaji("Dosya bulunamadı: " + yerel);
            if (new FileInfo(yerel).Length > MaksBayt) throw new HataMesaji("Dosya 15 MB'tan büyük.");
            var v = await File.ReadAllBytesAsync(yerel, c.T);
            if (!ResimMi(v)) throw new HataMesaji("Seçilen dosya resim olarak açılamadı.");
            return v;
        }
        var url = S(a, "url");
        try { return await Indir(url, S(a, "sayfaUrl"), c.T); }
        catch (HataMesaji e) when (S(a, "yedekUrl") is { Length: > 0 } yedek && yedek != url)
        {
            c.Log($"  {e.Message} Küçük hali deneniyor...");
            return await Indir(yedek, S(a, "sayfaUrl"), c.T);
        }
    }

    public static async Task<JsonNode> Yurut(string komut, JsonObject a, Is c)
    {
        EskiGecicileriSil();
        switch (komut)
        {
            case "tek_ara":
            {
                var pexels = S(a, "pexelsAnahtar"); var pixabay = S(a, "pixabayAnahtar");
                Gunluk.GizliEkle(pexels); Gunluk.GizliEkle(pixabay);
                var l = await Ara(S(a, "sorgu"), S(a, "kaynak", "web"), I(a, "sayfa", 1), B(a, "ticari", true), pexels, pixabay, c.Log, c.T);
                return new JsonArray(l.Select(x => (JsonNode)Json(x)).ToArray());
            }

            case "tek_onizle":
            {
                // Seçilen resmi indirip doğrular; önizleme için geçici dosya, gerçek boyut ve kaynak biçimi döner
                var veri = await Kaynak(a, c);
                var bicim = KaynakBicimi(veri);
                using var img = Resim.Coz(veri) ?? throw new HataMesaji("Resim açılamadı.");
                string yol;
                if (bicim is "jpg" or "png" or "gif" or "bmp" or "webp")
                {
                    yol = Path.Combine(GeciciKlasor(), $"onizle_{Guid.NewGuid():N}.{bicim}");
                    await File.WriteAllBytesAsync(yol, veri, c.T);
                }
                else
                {
                    yol = Path.Combine(GeciciKlasor(), $"onizle_{Guid.NewGuid():N}.png");
                    using var im = SKImage.FromBitmap(img);
                    using var d = im.Encode(SKEncodedImageFormat.Png, 100);
                    await File.WriteAllBytesAsync(yol, d.ToArray(), c.T);
                }
                return new JsonObject
                {
                    ["yol"] = yol, ["genislik"] = img.Width, ["yukseklik"] = img.Height, ["boyut"] = veri.Length, ["bicim"] = bicim,
                    // "Asıl biçim"de kaydedilecek uzantı (JPG/PNG aynen, diğerleri PNG)
                    ["uzanti"] = bicim is "jpg" or "png" ? bicim : "png",
                };
            }

            case "tek_kaydet":
            {
                // Varsayılan: asıl çözünürlük ve biçim. boyutlandir=true ise isteğe bağlı 600×600 (dolgu ya da kırpma).
                var bicim = S(a, "bicim", "asil");
                bool boyutlandir = B(a, "boyutlandir", false), dolgu = B(a, "dolgu", false);
                var hedef = S(a, "hedef");
                var kutuphane = a["kutuphane"] as JsonObject;
                string kok = null;
                if (kutuphane != null)
                {
                    // Ortak resim kütüphanesi: <kök>/<kategori>/<ad>.jpg (kütüphane .jpg arar; boyut değişmez)
                    kok = S(kutuphane, "kok"); var kat = S(kutuphane, "kategori").Trim().Trim('/'); var ad = Metin.GuvenliAd(S(kutuphane, "ad"));
                    if (kok.Length == 0) throw new HataMesaji("Resim kütüphanesi klasörü ayarlanmamış (Ayarlar → Klasörler).");
                    if (ad.Length == 0) throw new HataMesaji("Ürün adını yaz.");
                    var parcalar = kat.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Metin.GuvenliAd)
                        .Where(x => x.Length > 0 && x != ".." && x != ".").ToList();
                    if (parcalar.Count == 0) throw new HataMesaji("Kategori seç ya da yaz.");
                    var klasor = Sql.KlasorYolu(kok, string.Join("/", parcalar));
                    hedef = Path.Combine(klasor, ad + ".jpg");
                    bicim = "jpg";
                }
                var veri = await Kaynak(a, c);
                var (cikti, uzanti) = Isle(veri, boyutlandir, dolgu, bicim);
                hedef = hedef.Length == 0 ? Path.Combine(GeciciKlasor(), $"tek_{Guid.NewGuid():N}.{uzanti}") : UzantiUydur(hedef, uzanti);
                hedef = AdKisalt(hedef);
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(hedef)));
                // Kütüphanedeki eski resim ancak yenisi indirilip işlendikten sonra değişir (inmezse eskisi kalır)
                if (kok != null)
                {
                    var (klasor, ad) = (Path.GetDirectoryName(hedef), Path.GetFileNameWithoutExtension(hedef));
                    Arama.ResimDegistir(klasor, ad, cikti);
                    Arama.IsaretleriKaldir(kok, Path.GetRelativePath(kok, klasor), ad);
                }
                else await File.WriteAllBytesAsync(hedef, cikti, c.T);
                using var son = Resim.Coz(cikti);
                // Stok resimlerde atıf: dosyanın yanına <ad>_atif.txt (kütüphanede kökteki _atiflar.txt listesine eklenir)
                string atifDosya = null;
                if (a["atif"] is JsonObject at && S(at, "lisans").Length > 0 && B(a, "atifDosyasi", true))
                {
                    var metin = AtifMetni(at);
                    if (kok != null)
                    {
                        atifDosya = Path.Combine(kok, "_atiflar.txt");
                        await File.AppendAllTextAsync(atifDosya, $"[{DateTime.Now:yyyy-MM-dd}] {Path.GetRelativePath(kok, hedef)}{Environment.NewLine}{metin}{Environment.NewLine}{Environment.NewLine}",
                            new System.Text.UTF8Encoding(true), c.T);
                    }
                    else
                    {
                        atifDosya = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(hedef)), Path.GetFileNameWithoutExtension(hedef) + "_atif.txt");
                        await File.WriteAllTextAsync(atifDosya, metin + Environment.NewLine, new System.Text.UTF8Encoding(true), c.T);
                    }
                }
                return new JsonObject
                {
                    ["yol"] = hedef, ["genislik"] = son?.Width ?? 0, ["yukseklik"] = son?.Height ?? 0, ["boyut"] = cikti.Length,
                    ["bicim"] = uzanti, ["atifDosyasi"] = atifDosya,
                };
            }

            case "tek_atif":
                return new JsonObject { ["metin"] = AtifMetni(a) };

            case "tek_kategoriler":
            {
                // Kütüphanedeki kategori klasörleri (en çok 3 seviye), "Döner/Izgara" biçiminde
                var kok = S(a, "kok");
                var l = new List<string>();
                if (kok.Length > 0 && Directory.Exists(kok))
                {
                    void Gez(string k, string on, int seviye)
                    {
                        if (seviye > 3) return;
                        string[] alt;
                        try { alt = Directory.GetDirectories(k); } catch (IOException) { return; } catch (UnauthorizedAccessException) { return; }
                        foreach (var d in alt.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase))
                        {
                            var ad = Path.GetFileName(d);
                            if (ad.StartsWith('.') || ad.StartsWith('_')) continue;
                            var yol = on.Length == 0 ? ad : on + "/" + ad;
                            l.Add(yol);
                            Gez(d, yol, seviye + 1);
                        }
                    }
                    Gez(kok, "", 1);
                }
                return new JsonArray(l.Take(500).Select(x => (JsonNode)x).ToArray());
            }

            default:
                throw new HataMesaji($"Bilinmeyen komut: {komut}");
        }
    }
}
