using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace UrunMotor;

/// <summary>İnternette ürün fotoğrafı arama (DuckDuckGo, yedek Bing) ve indirme.</summary>
public static class Arama
{
    public const string Ua = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0 Safari/537.36";

    public static readonly HttpClient Http = YeniIstemci();

    static HttpClient YeniIstemci()
    {
        var h = new HttpClient(new SocketsHttpHandler
        {
            AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            ConnectCallback = Baglan,
        }) { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.ParseAdd(Ua);
        h.DefaultRequestHeaders.AcceptLanguage.ParseAdd("tr-TR,tr;q=0.9,en;q=0.8");
        return h;
    }

    /// <summary>
    /// Resim adresleri arama sonuçlarından gelir: bir site adresi (ya da yönlendirmeyi) modem, yazıcı gibi yerel ağdaki
    /// bir aygıta çevirebilir. Bu istemci yalnızca internete bağlanır. Vekil sunucu (proxy) kullanılıyorsa ona dokunulmaz.
    /// </summary>
    internal static async ValueTask<Stream> Baglan(SocketsHttpConnectionContext b, CancellationToken t)
    {
        var s = new Socket(SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        try
        {
            var host = b.DnsEndPoint.Host;
            // Vekil sunucuya bağlanılırken HTTPS'te istek CONNECT'tir (adresi vekilin kendisi), HTTP'de ise adres vekilinkinden farklıdır
            if (b.InitialRequestMessage.Method != HttpMethod.Connect
                && string.Equals(b.InitialRequestMessage.RequestUri?.IdnHost, host, StringComparison.OrdinalIgnoreCase))
            {
                var adresler = (await Dns.GetHostAddressesAsync(host, t)).Where(a => !YerelAdresMi(a)).ToArray();
                if (adresler.Length == 0) throw new HttpRequestException($"{host} yerel ağa çıkıyor, bağlanılmadı.");
                await s.ConnectAsync(adresler, b.DnsEndPoint.Port, t);
            }
            else await s.ConnectAsync(b.DnsEndPoint, t);
            return new NetworkStream(s, ownsSocket: true);
        }
        catch { s.Dispose(); throw; }
    }

    /// <summary>Bu bilgisayar, yerel ağ ya da bağlantı-yerel adres mi (internet adresi değil)?</summary>
    internal static bool YerelAdresMi(IPAddress a)
    {
        if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
        if (IPAddress.IsLoopback(a)) return true;
        if (a.AddressFamily == AddressFamily.InterNetworkV6)
            return a.IsIPv6LinkLocal || a.IsIPv6SiteLocal || a.IsIPv6UniqueLocal || a.Equals(IPAddress.IPv6Any);
        var b = a.GetAddressBytes();
        return b[0] is 0 or 10 or 127 || (b[0] == 172 && b[1] is >= 16 and <= 31) || (b[0] == 192 && b[1] == 168) || (b[0] == 169 && b[1] == 254);
    }

    /// <summary>Cevap gövdesini en çok <paramref name="azami"/> bayt okur; daha büyükse null (bellek dolmasın).</summary>
    internal static async Task<byte[]> SinirliOku(HttpResponseMessage c, int azami, CancellationToken t)
    {
        if (c.Content.Headers.ContentLength > azami) return null;
        await using var akis = await c.Content.ReadAsStreamAsync(t);
        using var ms = new MemoryStream();
        var tampon = new byte[81920];
        int n;
        while ((n = await akis.ReadAsync(tampon, t)) > 0)
        {
            if (ms.Length + n > azami) return null;
            ms.Write(tampon, 0, n);
        }
        return ms.ToArray();
    }

    const int AzamiResimBayt = 25 * 1024 * 1024;

    static readonly (string, string)[] KategoriIpucu =
    {
        ("yesillik", "yeşillik demet"), ("sebze", "sebze"), ("meyve", "meyve"), ("kuruyemis", "kuruyemiş"),
        ("baharat", "baharat"), ("et urun", "kasap"), ("sarkuteri", "şarküteri"), ("icecek", "içecek"), ("tatli", "tatlı"),
    };

    static readonly Dictionary<string, string> AramaDuzelt = new()
    {
        ["turp"] = "kırmızı turp sebze", ["roka"] = "roka yeşillik demet", ["tere"] = "tere otu demet",
        ["nane"] = "taze nane demet", ["dereotu"] = "dereotu demet", ["maydanoz"] = "maydanoz demet",
        ["kabak"] = "sakız kabak sebze", ["pancar"] = "kırmızı pancar sebze", ["kereviz"] = "kereviz kökü sebze",
        ["sogan"] = "kuru soğan sebze", ["taze sogan"] = "taze soğan demet", ["arpacik sogan"] = "arpacık soğan",
        ["patates"] = "patates sebze", ["ispanak"] = "ıspanak sebze", ["domates"] = "domates sebze",
        ["limon"] = "limon meyve", ["limon lamas yatak"] = "lamas limonu meyve", ["lamas limon"] = "lamas limonu",
        ["nar"] = "nar meyvesi", ["ayva"] = "ayva meyvesi", ["kivi"] = "kivi meyvesi",
        ["muz ithal"] = "muz meyvesi salkım", ["yerli muz"] = "yerli anamur muzu",
        ["elma arjantin"] = "arjantin elması", ["elma amasya"] = "amasya elması",
        ["elma starking"] = "starking elma", ["elma golden"] = "golden elma",
        ["armut deveci"] = "deveci armut", ["armut santamaria"] = "santa maria armut",
        ["topan patlican"] = "topan patlıcan yuvarlak", ["altin cilek"] = "altın çilek physalis meyve",
        ["uzum kavacik"] = "kavacık üzümü", ["uzum sultaniye"] = "sultaniye üzüm",
        ["cennet hurmasi"] = "cennet hurması trabzon hurması", ["sarimsak kastamonu"] = "kastamonu taşköprü sarımsak",
        ["mor lahana"] = "mor lahana sebze", ["duz marul"] = "göbek marul sebze",
        ["kivircik marul"] = "kıvırcık marul sebze", ["portakal"] = "portakal meyve",
        ["mandalina"] = "mandalina meyve", ["greyfurt"] = "greyfurt meyve",
    };

    static readonly string[] YasakKelimeler =
    {
        "yatak", "ortu", "nevresim", "carsaf", "yorgan", "yastig", "yastik", "gozlu", "sunglass",
        "eyewear", "ameliyat", "prostat", "surgery", "resection", "hastal", "tedavi", "urolog",
        "kilif", "telefon", "ayakkabi", "elbise", "tisort", "t-shirt", "canta", "kitap", "oyuncak",
        "kolye", "parfum", "sabun", "kumas", "perde", "mobilya", "otomobil", "logo",
        "oyuncu", "clipart", "cizim", "drawing", "cartoon", "karikatur", "emoji", "vector",
        "memorial", "acibadem", "medicalpark", "medical", "medikal", "hastane", "hospital",
        "klinik", "clinic", "doktor", "doctor", "opdr", "op-dr", "uroloji", "endoskop",
        "saglik", "health", "lybrate", "anatomy", "anatomi", "mesane", "bladder",
    };

    static readonly Dictionary<string, string[]> AramaHaric = new()
    {
        ["turp"] = new[] { "ameliyat", "prostat", "hastane", "urology" },
        ["roka"] = new[] { "gözlük", "güneş" },
        ["limon lamas yatak"] = new[] { "yatak", "örtü", "nevresim" },
        ["kabak"] = new[] { "tadı" },
    };

    /// <summary>Ürün adı + kategori ipucu ile doğru resmi bulduracak arama cümlesi.</summary>
    public static string AramaOlustur(string ad, string arama, string kategoriYolu)
    {
        var n = Metin.Norm(ad);
        if (!string.IsNullOrEmpty(arama) && Metin.Norm(arama) != n) return arama;
        if (AramaDuzelt.TryGetValue(n, out var duz))
        {
            var haric = string.Join(" ", (AramaHaric.GetValueOrDefault(n) ?? Array.Empty<string>()).Select(k => "-" + k));
            return Py.Strip($"{duz} {haric}");
        }
        var temiz = string.Join(" ", Py.SplitWs(ad).Where(k => Metin.Norm(k) != "yatak"));
        var ust = string.IsNullOrEmpty(kategoriYolu) ? "" : Metin.Norm(kategoriYolu.Split('/')[0]);
        var ipucu = KategoriIpucu.FirstOrDefault(x => ust.Contains(x.Item1)).Item2 ?? "";
        if (ipucu.Length > 0 && !Metin.Norm(temiz).Contains(Metin.Norm(Py.SplitWs(ipucu)[0]))) return $"{temiz} {ipucu}";
        return temiz;
    }

    static int SayiAl(string v)
    {
        var s = Regex.Replace(v ?? "", "[^0-9]", "");
        return s.Length == 0 ? 0 : int.TryParse(s, out var n) ? n : 0;
    }

    /// <summary>Arama sonucu puanı: yasak kelime → -1; ad kelimeleri +2; kareye yakın büyük resim +1.</summary>
    public static int SonucPuani(IReadOnlyDictionary<string, string> r, string ad)
    {
        var metin = Metin.Norm(string.Join(" ", new[] { "title", "url", "image", "source" }.Select(k => r.TryGetValue(k, out var v) ? v ?? "None" : "")));
        if (YasakKelimeler.Any(y => metin.Contains(Metin.Norm(y)))) return -1;
        var anahtarlar = Py.SplitWs(Metin.Norm(ad)).Where(k => k.Length >= 3);
        int puan = anahtarlar.Sum(k => metin.Contains(k) ? 2 : 0);
        int w = SayiAl(r.GetValueOrDefault("width")), h = SayiAl(r.GetValueOrDefault("height"));
        if (w > 0 && h > 0 && (double)w / h >= 0.6 && (double)w / h <= 1.7 && Math.Min(w, h) >= 400) puan++;
        return puan;
    }

    // ------------------------------------------------------------------ alaka puanı (ucuz, kurala dayalı)
    // Hazır görsel (stok, çizim, logo, dekupe PNG) siteleri: ürün fotoğrafı yerine filigranlı / çizim resim verir.
    static readonly string[] StokSite =
    {
        "shutterstock", "istockphoto", "istock", "freepik", "dreamstime", "alamy", "depositphotos", "123rf", "vecteezy",
        "pngtree", "pngwing", "pngegg", "pngimg", "pngitem", "kisspng", "cleanpng", "favpng", "stickpng", "pngfind",
        "seekpng", "clipart", "vectorstock", "gettyimages", "canstockphoto", "bigstockphoto", "stock.adobe", "adobestock",
        "pixabay", "flaticon", "iconfinder", "icons8", "craiyon",
    };
    // Başlık / adreste geçerse ürün fotoğrafı olmadığını gösteren kelimeler
    static readonly string[] StokKelime =
    {
        "logo", "vector", "vektor", "illustration", "illustrasyon", "icon", "ikon", "clipart", "clip art", "cartoon", "cizim",
        "png", "transparent", "seffaf", "cutout", "dekupe", "isolated", "mockup", "stock photo", "stok foto", "royalty",
        "drawing", "sketch", "emoji", "sticker",
    };
    static readonly HashSet<string> AlakaBos = new() { "ve", "ile", "and", "the", "with", "adet", "gr", "ml", "lt", "kg", "cl" };
    static readonly Regex HarfDisi = new("[^a-z0-9]+", RegexOptions.CultureInvariant);

    static string AlakaMetin(string s) => " " + HarfDisi.Replace(Metin.Norm(s ?? ""), " ").Trim() + " ";

    /// <summary>
    /// Bir arama sonucunun ürünle ne kadar ilgili olduğu (yaklaşık -8 … +6):
    ///  ürün adının kelimeleri başlık/sayfa adresinde geçiyorsa +4'e kadar; stok/çizim/logo sitesi -4,
    ///  stok kelimeleri -2'ye kadar; kareye yakın ve en az 300 px resim +2, küçük resim -2.
    /// </summary>
    public static int AlakaPuani(IReadOnlyDictionary<string, string> r, string ad)
    {
        string Al(string k) => r != null && r.TryGetValue(k, out var v) ? v ?? "" : "";
        var metin = AlakaMetin(Al("title") + " " + Al("url"));
        var kelimeler = Py.SplitWs(AlakaMetin(ad)).Where(k => k.Length >= 3 && !AlakaBos.Contains(k)).Distinct().ToList();
        int puan = 0;
        if (kelimeler.Count > 0)
        {
            // Kelime tam ya da Türkçe ekli halde geçerse ("burger" → "burgerler") eşleşmiş sayılır
            int eslesen = kelimeler.Count(k => metin.Contains(" " + k + " ") || metin.Contains(" " + k));
            puan += (int)Math.Round(4.0 * eslesen / kelimeler.Count);
        }
        var adresler = Py.Lower(Al("image") + " " + Al("url") + " " + Al("source"));
        if (StokSite.Any(adresler.Contains)) puan -= 4;
        var stokMetin = AlakaMetin(Al("title") + " " + Al("url") + " " + Al("image"));
        puan -= Math.Min(2, StokKelime.Count(k => stokMetin.Contains(" " + k + " ")));
        int w = SayiAl(Al("width")), h = SayiAl(Al("height"));
        if (w > 0 && h > 0)
        {
            double oran = (double)w / h;
            if (Math.Min(w, h) < 300) puan -= 2;
            else if (oran >= 0.75 && oran <= 1.34) puan += 2;
            else if (oran >= 0.6 && oran <= 1.7) puan += 1;
        }
        return puan;
    }

    /// <summary>İlk aramanın en iyi sonucu bu puanın altındaysa ikinci bir arama cümlesi denenir.</summary>
    public const int DusukAlaka = 3;

    /// <summary>İlk arama zayıf kalırsa denenecek ikinci arama cümlesi (yemek: "porsiyon"/"tabak", diğer: "ürün").</summary>
    public static string IkinciSorgu(string sorgu, bool yemek)
    {
        var n = AlakaMetin(sorgu);
        if (yemek) return n.Contains(" porsiyon ") ? $"{sorgu} tabak" : $"{sorgu} porsiyon";
        return n.Contains(" urun ") ? $"{sorgu} fotoğraf" : $"{sorgu} ürün";
    }

    /// <summary>Sonuçları eski sıralama puanı + alaka puanıyla sıralar (eski elemeler aynen kalır).</summary>
    static List<Dictionary<string, string>> AlakayaGoreSirala(List<Dictionary<string, string>> sonuc, string ad, bool yemek) =>
        sonuc.Select((r, i) => (p: Puan(r, ad) + (yemek ? YemekPuani(r) : 0), a: AlakaPuani(r, ad), i, r)).Where(x => x.p >= 0)
            .OrderByDescending(x => x.p + x.a).ThenBy(x => x.i).Select(x => x.r).ToList();

    /// <summary>
    /// Ürün için aday resimler: önce normal arama; en iyi sonucun alaka puanı düşükse ikinci arama cümlesi de
    /// denenir ve iki sonuç birleştirilip yeniden sıralanır.
    /// </summary>
    static async Task<List<Dictionary<string, string>>> Adaylar(string sorgu, int adet, Action<string> log, string ad, CancellationToken t, bool yemek)
    {
        var sonuc = await ResimAra(sorgu, adet, log, ad, t, yemek);
        int enIyi = sonuc.Count == 0 ? int.MinValue : sonuc.Take(5).Max(r => AlakaPuani(r, ad));
        if (enIyi >= DusukAlaka) return sonuc;
        var ikinci = IkinciSorgu(sorgu, yemek);
        log($"     (sonuçlar zayıf, bir de \"{ikinci}\" aranıyor)");
        List<Dictionary<string, string>> ek;
        try { ek = await ResimAra(ikinci, adet, log, ad, t, yemek); }
        catch (Exception e) when (e is not OperationCanceledException || !t.IsCancellationRequested) { return sonuc; }
        var gorulen = new HashSet<string>(StringComparer.Ordinal);
        var birlesik = new List<Dictionary<string, string>>();
        foreach (var r in sonuc.Concat(ek))
            if (gorulen.Add(r.GetValueOrDefault("image") ?? "")) birlesik.Add(r);
        return AlakayaGoreSirala(birlesik, ad, yemek);
    }

    // ------------------------------------------------------------------ arama motorları
    static async Task<string> MetinAl(string url, CancellationToken t, int sn = 20, string referer = null, bool json = false)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(t);
        cts.CancelAfter(TimeSpan.FromSeconds(sn));
        using var istek = new HttpRequestMessage(HttpMethod.Get, url);
        if (referer != null) istek.Headers.Referrer = new Uri(referer);
        if (json)
        {
            istek.Headers.Accept.ParseAdd("*/*");
            istek.Headers.TryAddWithoutValidation("Sec-Fetch-Dest", "empty");
            istek.Headers.TryAddWithoutValidation("Sec-Fetch-Mode", "cors");
            istek.Headers.TryAddWithoutValidation("Sec-Fetch-Site", "same-origin");
        }
        else istek.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        using var c = await Http.SendAsync(istek, cts.Token);
        if (!c.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)c.StatusCode}");
        return await c.Content.ReadAsStringAsync(cts.Token);
    }

    static readonly Regex Vqd = new(@"vqd=[""']([^""']+)[""']|vqd=([^&""'\s]+)", RegexOptions.CultureInvariant);

    static async Task<List<Dictionary<string, string>>> DuckDuckGo(string sorgu, int adet, CancellationToken t)
    {
        var q = Uri.EscapeDataString(sorgu);
        var sayfa = await MetinAl($"https://duckduckgo.com/?q={q}", t);
        var m = Vqd.Match(sayfa);
        if (!m.Success) throw new HttpRequestException("anahtar (vqd) alınamadı");
        var vqd = Uri.EscapeDataString(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        var js = await MetinAl($"https://duckduckgo.com/i.js?o=json&q={q}&l=tr-tr&vqd={vqd}&p=1&ct=AT", t, 20, "https://duckduckgo.com/", json: true);
        using var d = JsonDocument.Parse(js);
        var sonuc = new List<Dictionary<string, string>>();
        if (d.RootElement.TryGetProperty("results", out var rs) && rs.ValueKind == JsonValueKind.Array)
            foreach (var r in rs.EnumerateArray())
            {
                var x = new Dictionary<string, string>();
                foreach (var k in new[] { "image", "title", "url", "source", "width", "height", "thumbnail" })
                    if (r.TryGetProperty(k, out var v)) x[k] = v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString();
                if (!string.IsNullOrEmpty(x.GetValueOrDefault("image"))) sonuc.Add(x);
            }
        return sonuc.Take(Math.Max(20, adet * 8)).ToList();
    }

    // Bing'in sonuç kutuları: <a class="iusc" ... m="{...murl...}"> (öznitelik sırası değişebilir)
    static readonly Regex BingEtiket = new(@"<a\s[^>]*\bclass=""iusc""[^>]*>", RegexOptions.CultureInvariant);
    static readonly Regex BingM = new(@"\sm=""([^""]+)""", RegexOptions.CultureInvariant);

    static List<Dictionary<string, string>> BingCoz(string html, int adet)
    {
        var sonuc = new List<Dictionary<string, string>>();
        foreach (Match e in BingEtiket.Matches(html))
        {
            var m = BingM.Match(e.Value);
            if (!m.Success) continue;
            try
            {
                using var d = JsonDocument.Parse(WebUtility.HtmlDecode(m.Groups[1].Value));
                var r = d.RootElement;
                var murl = r.TryGetProperty("murl", out var mu) ? mu.GetString() : null;
                if (string.IsNullOrEmpty(murl)) continue;
                sonuc.Add(new()
                {
                    ["image"] = murl, ["title"] = r.TryGetProperty("t", out var tt) ? tt.GetString() ?? "" : "",
                    ["url"] = r.TryGetProperty("purl", out var pu) ? pu.GetString() ?? "" : "", ["width"] = "", ["height"] = "",
                });
            }
            catch (JsonException) { }
            if (sonuc.Count >= Math.Max(20, adet * 8)) break;
        }
        return sonuc;
    }

    static async Task<List<Dictionary<string, string>>> Bing(string sorgu, int adet, CancellationToken t)
    {
        var q = Uri.EscapeDataString(sorgu);
        var sonuc = BingCoz(await MetinAl($"https://www.bing.com/images/async?q={q}&async=1&first=1&count=35&mmasync=1&setlang=tr&cc=tr", t), adet);
        if (sonuc.Count == 0)
            sonuc = BingCoz(await MetinAl($"https://www.bing.com/images/search?q={q}&form=HDRSC2&first=1&setlang=tr&cc=tr", t), adet);
        return sonuc;
    }

    // DuckDuckGo arka arkaya cevap vermezse bir süre doğrudan Bing kullanılır (her üründe beklememek için)
    static int _ddgHata;
    static DateTime _ddgAtla = DateTime.MinValue;
    static readonly object AramaKilit = new();

    public static async Task<List<Dictionary<string, string>>> ResimAra(string sorgu, int adet, Action<string> log, string ad, CancellationToken t, bool yemek = true)
    {
        List<Dictionary<string, string>> sonuc = new();
        var hatalar = new List<string>();
        for (int tur = 0; tur < 2 && sonuc.Count == 0; tur++)
        {
            if (tur > 0)
            {
                log($"   Arama sonuç vermedi ({string.Join(", ", hatalar)}), 4 sn sonra bir kez daha deneniyor...");
                await Task.Delay(4000, t);
                hatalar.Clear();
            }
            bool ddgKullan;
            lock (AramaKilit) ddgKullan = DateTime.UtcNow >= _ddgAtla;
            if (ddgKullan)
            {
                try
                {
                    sonuc = await DuckDuckGo(sorgu, adet, t);
                    if (sonuc.Count == 0) hatalar.Add("DuckDuckGo boş");
                    lock (AramaKilit) _ddgHata = sonuc.Count > 0 ? 0 : _ddgHata + 1;
                }
                catch (Exception e) when (e is not OperationCanceledException || !t.IsCancellationRequested)
                {
                    hatalar.Add("DuckDuckGo " + (e is TaskCanceledException ? "zaman aşımı" : e.Message));
                    lock (AramaKilit) _ddgHata++;
                }
                lock (AramaKilit)
                    if (_ddgHata >= 2)
                    {
                        _ddgHata = 0;
                        _ddgAtla = DateTime.UtcNow.AddMinutes(10);
                        log("   (DuckDuckGo şu an cevap vermiyor; 10 dakika Bing ile aranacak)");
                    }
            }
            if (sonuc.Count == 0)
            {
                try
                {
                    sonuc = await Bing(sorgu, adet, t);
                    if (sonuc.Count == 0) hatalar.Add("Bing boş");
                }
                catch (Exception e) when (e is not OperationCanceledException || !t.IsCancellationRequested)
                {
                    hatalar.Add("Bing " + (e is TaskCanceledException ? "zaman aşımı" : e.Message));
                }
            }
        }
        if (sonuc.Count == 0)
        {
            log($"   Arama sonuç vermedi ({string.Join(", ", hatalar)}).");
            return sonuc;
        }
        if (ad != null) sonuc = AlakayaGoreSirala(sonuc, ad, yemek);
        return sonuc;
    }

    // Arama sonucunun yemekle ilgili olup olmadığı (başlık + sayfa adresi). Futbolcu, manzara, alet gibi
    // alakasız sonuçlar elenir; yemek kelimesi geçenler öne alınır.
    static readonly string[] YemekKelime =
    {
        "yemek", "food", "tarif", "recipe", "menu", "restoran", "restaurant", "burger", "tavuk", "chicken", "patates", "fries",
        "sos", "sauce", "mayonez", "mayo", "kebap", "kebab", "doner", "pizza", "salata", "salad", "tatli", "dessert", "icecek",
        "drink", "lezzet", "delicious", "sandvic", "sandwich", "wrap", "nugget", "cips", "chips", "kizartma", "fried", "porsiyon",
        "tabak", "plate", "cafe", "kafe", "mutfak", "kitchen", "snack", "atistirmalik", "corba", "soup", "pide", "lahmacun",
        "durum", "tost", "kofte", "et ", "steak", "ayran", "kola", "cola", "soda", "gazoz", "meze", "pilav", "makarna", "pasta",
    };
    static readonly string[] AlakasizKelime =
    {
        "futbol", "football", "soccer", "oyuncu", "player", "transfer", "galatasaray", "fenerbahce", "besiktas", "trabzonspor",
        "manzara", "landscape", "beach", "plaj", "sahil", "sunset", "gun batimi", "selale", "waterfall", "wallpaper", "duvar kagidi",
        "laptop", "notebook", "bilgisayar", "matkap", "makine", "machine", "tools", "hirdavat", "instagram", "tiktok", "youtube",
        "film", "dizi", "movie", "series", "haber", "news", "siyaset", "model", "manken", "bikini", "mayo modelleri", "swimwear",
        "ilac", "araba", "otomobil", "telefon", "phone", "kitap", "book", "oyun", "game", "anime", "meme", "caps",
    };

    public static int YemekPuani(IReadOnlyDictionary<string, string> r)
    {
        var metin = " " + Metin.Norm(string.Join(" ", new[] { "title", "url", "source" }.Select(k => r.TryGetValue(k, out var v) ? v ?? "" : ""))) + " ";
        metin = Regex.Replace(metin, "[^a-z0-9]+", " ");
        int yemek = YemekKelime.Count(k => metin.Contains(k.Trim().Length < 4 ? " " + k.Trim() + " " : k));
        bool alakasiz = AlakasizKelime.Any(k => metin.Contains(" " + k));
        if (alakasiz && yemek == 0) return -100;
        return Math.Min(yemek, 2) * 2 - (alakasiz ? 3 : 0);
    }

    /// <summary>Arama cümlesi: ürüne özel arama terimi yoksa üst kategori adı eklenir ("Hot Chick" → "Hot Chick Burger").</summary>
    public static string Sorgu(string ad, string arama, string yol, string ek, bool klasorArama)
    {
        var temel = AramaOlustur(ad, arama, yol);
        bool ozelTerimYok = Metin.Norm(temel) == Metin.Norm(ad);
        if (ozelTerimYok)
            // Türkçede "mayo" mayo (giysi) demek; İngilizce menü adlarını yemeğe çevir
            temel = string.Join(" ", Py.SplitWs(temel).Select(w => Metin.Norm(w) switch
            {
                "mayo" => "mayonez", "chick" => "chicken", "fries" => "patates kızartması", "patty" => "burger köftesi", _ => w,
            }));
        var parcalar = (yol ?? "").Split('/').Where(p => Py.Lower(p) is not ("genel" or "sadece yemek" or "hazır" or "diğer" or "menü")).ToList();
        string baglam = "";
        if (klasorArama) baglam = string.Join(" ", parcalar);
        else if (ozelTerimYok && parcalar.Count > 0)
        {
            var ust = parcalar[0];
            var adN = Metin.Norm(ad);
            if (!Py.SplitWs(Metin.Norm(ust)).All(w => adN.Contains(w))) baglam = ust;
        }
        return string.Join(" ", new[] { temel, baglam, ek }.Where(x => !string.IsNullOrWhiteSpace(x)));
    }

    static int Puan(Dictionary<string, string> r, string ad) { try { return SonucPuani(r, ad); } catch { return 0; } }

    // ------------------------------------------------------------------ kullanılan resimler kaydı
    public static Dictionary<string, List<string>> KullanilanOku(string kok)
    {
        try
        {
            var js = File.ReadAllText(Path.Combine(kok, ".kullanilan_resimler.json"));
            return JsonSerializer.Deserialize<Dictionary<string, List<string>>>(js) ?? new();
        }
        catch { return new(); }
    }

    static readonly object KayitKilit = new();
    public static void KullanilanYaz(string kok, Dictionary<string, List<string>> veri)
    {
        try
        {
            lock (KayitKilit)
                // Yarım kalan yazma bütün kaydı bozmasın: önce geçici dosya, sonra yerine
                Sql.AtomikYaz(Path.Combine(kok, ".kullanilan_resimler.json"), System.Text.Encoding.UTF8.GetBytes(
                    JsonSerializer.Serialize(veri, new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })));
        }
        catch { }
    }

    public static List<string> MevcutResimler(string klasor, string ad)
    {
        if (!Directory.Exists(klasor)) return new();
        var adlar = new HashSet<string> { Py.Lower(ad) };
        for (int i = 1; i <= 10; i++) adlar.Add(Py.Lower($"{ad}_{i}"));
        return Directory.GetFiles(klasor).Select(Path.GetFileName)
            .Where(f => f.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) && adlar.Contains(Py.Lower(f[..^4])))
            .OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    /// <summary>Hazır JPEG'i ürünün resmi yapar: önce yeni dosya yazılır, sonra ürünün eski resimleri (ad_1, ad_2 …) silinir.</summary>
    public static string ResimDegistir(string klasor, string ad, byte[] jpeg)
    {
        Directory.CreateDirectory(klasor);
        var hedef = Path.Combine(klasor, ad + ".jpg");
        var eskiler = MevcutResimler(klasor, ad).Select(f => Path.Combine(klasor, f))
            .Where(f => !string.Equals(f, hedef, StringComparison.OrdinalIgnoreCase)).ToList();
        Sql.AtomikYaz(hedef, jpeg);
        foreach (var f in eskiler) try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return hedef;
    }

    public enum Durum { Var, Indi, Yedek, Yok, Brosur, Yerel, Vt, Arsiv }
    /// <summary>.kullanilan_resimler.json işaretleri: ürünün resmi adı yazılı yedek kart / müşterinin broşüründen kesilmiş.</summary>
    public const string YedekIsareti = "#yedek", BrosurIsareti = "#brosur";

    /// <summary>Ürüne yeni resim kondu: öncekini anlatan işaretler kalkar.</summary>
    static bool IsaretleriKaldir(List<string> kullanilan) => kullanilan.RemoveAll(x => x is YedekIsareti or BrosurIsareti) > 0;

    /// <summary>Kullanıcı ürüne kendi resmini koydu ("Dosya seç", Tek Resim): sonraki indirme onu yedek kart sanıp değiştirmesin.</summary>
    public static void IsaretleriKaldir(string kok, string yol, string ad)
    {
        var kayit = KullanilanOku(kok);
        if (kayit.TryGetValue($"{yol.Replace('/', Path.DirectorySeparatorChar)}/{ad}", out var l) && IsaretleriKaldir(l)) KullanilanYaz(kok, kayit);
    }

    public enum VtSonuc { Yok, Kondu, ZatenVar }

    /// <summary>
    /// Müşterinin seçili veritabanında (SQL yedeği / Satış / Pro) ürünün kendi resmi varsa kütüphaneye koyar.
    ///  - ürünün resmi yoksa (ya da adı yazılı yedek kartsa) her boyda kullanılır;
    ///  - resmi varsa yalnızca kullanıcı "veritabanındakiler" dediyse (ustune) ya da yeniden indirmede, küçük (200 px altı)
    ///    değilse yerine geçer;
    ///  - bu ürüne daha önce konduysa tekrar konmaz: sonradan "Farklı resim" / "Dosya seç" ile değiştirilen resim korunur.
    /// </summary>
    public static VtSonuc VtDene(string ad, string klasor, List<string> kullanilan, bool yenile, DbResim.Secim vt, bool ustune, Action<string> log)
    {
        if (vt?.Bul(ad) is not { } r) return VtSonuc.Yok;
        bool resimVar = MevcutResimler(klasor, ad).Count > 0 && !kullanilan.Contains(YedekIsareti);
        bool kullanildi = kullanilan.Contains(r.Isaret);
        if (kullanildi && yenile) return VtSonuc.Yok;                     // "Farklı resim": aynısını verme
        if (kullanildi && resimVar) return VtSonuc.ZatenVar;
        if (resimVar && (r.Kucuk || !(yenile || ustune))) return VtSonuc.Yok;
        return VtKoy(r, ad, klasor, kullanilan, log, "veritabanındaki resim") ? VtSonuc.Kondu : VtSonuc.Yok;
    }

    static bool VtKoy(DbResim.Kayit r, string ad, string klasor, List<string> kullanilan, Action<string> log, string kaynak)
    {
        try { if (!Resim.KareJpegKaydet(File.ReadAllBytes(r.Yol), Path.Combine(klasor, $"{ad}.jpg"), kucukDeOlur: true)) return false; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"   {ad}: veritabanındaki resim konamadı ({e.Message})"); return false; }
        IsaretleriKaldir(kullanilan);
        if (!kullanilan.Contains(r.Isaret)) kullanilan.Add(r.Isaret);
        log($"  ✓ {ad} ({kaynak}{(r.Kucuk ? $", küçük: {r.En}×{r.Boy}" : "")})");
        return true;
    }

    static bool YereldenKoy(Yerel.Eslesme e, string ad, string klasor, List<string> kullanilan, Action<string> log)
    {
        try
        {
            if (!Resim.KareJpegKaydet(File.ReadAllBytes(e.Yol), Path.Combine(klasor, $"{ad}.jpg"), kucukDeOlur: true)) return false;
            IsaretleriKaldir(kullanilan);
            kullanilan.Add("yerel:" + e.Yol);
            log($"  ✓ {ad} (kendi arşivinden: {Path.GetFileName(e.Yol)})");
            return true;
        }
        catch (Exception) { return false; }
    }

    static bool ArsivdenKoy(UrunArsivi.Kayit k, string ad, string klasor, int adet, List<string> kullanilan, Action<string> log)
    {
        var eskiler = MevcutResimler(klasor, ad);
        var yeniler = Enumerable.Range(1, adet).Select(i => adet == 1 ? $"{ad}.jpg" : $"{ad}_{i}.jpg").ToList();
        try
        {
            for (int i = 0; i < adet; i++)
            {
                var veri = File.ReadAllBytes(k.Yollar[i]);
                // Arşivdeki resim zaten 600×600 JPEG'dir: yeniden sıkıştırılıp bozulmadan olduğu gibi kopyalanır
                if (Path.GetExtension(k.Yollar[i]).ToLowerInvariant() != ".jpg" || Resim.Boyutlar(veri) is not (Resim.Boyut, Resim.Boyut))
                    veri = Resim.KareJpeg(veri, kucukDeOlur: true);
                if (veri == null) return false;
                Sql.AtomikYaz(Path.Combine(klasor, yeniler[i]), veri);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { log($"   {ad}: arşivdeki resim konamadı ({e.Message})"); return false; }
        foreach (var f in eskiler.Except(yeniler, StringComparer.OrdinalIgnoreCase)) try { File.Delete(Path.Combine(klasor, f)); } catch { }      // adı yazılı kart
        IsaretleriKaldir(kullanilan);
        kullanilan.AddRange(k.Adresler.Except(kullanilan).ToList());
        log($"  ✓ {ad} (ürün arşivinden: {(k.Kategori.Length > 0 ? k.Kategori.Replace("/", " / ") + " / " : "")}{k.Ad})");
        return true;
    }

    /// <summary>
    /// İnternete çıkmadan konabilen resim: müşterinin veritabanı, hazır resim, kullanıcının kendi klasörü, ürün arşivi, daha önce
    /// okunmuş veritabanları. Hiçbiri yoksa null. yerel: kullanıcının klasöründeki benzer adlı resim (internet bulamazsa kullanılır).
    /// </summary>
    static (Durum durum, int sayi)? InternetsizKoy(string ad, string klasor, int adet, Action<string> log, List<string> kullanilan, bool yenile,
        string yerelArsiv, string kategoriYolu, DbResim.Secim vt, bool vtUstune, UrunArsivi arsiv, out Yerel.Eslesme yerel)
    {
        yerel = null;
        Directory.CreateDirectory(klasor);
        var vtSonuc = VtDene(ad, klasor, kullanilan, yenile, vt, vtUstune, log);
        if (vtSonuc == VtSonuc.Kondu) return (Durum.Vt, 1);
        if (vtSonuc == VtSonuc.ZatenVar)
        {
            log($"  ✓ {ad} (zaten var, atlandı)");
            return (Durum.Var, 1);
        }
        int mevcut = MevcutResimler(klasor, ad).Count;
        bool yedekVar = kullanilan.Contains(YedekIsareti);          // önceki çalıştırmada adı yazılı yedek kart kondu: yeniden aranır
        if (mevcut >= adet && !yenile && !yedekVar)
        {
            log($"  ✓ {ad} (zaten var, atlandı)");
            return (Durum.Var, mevcut);
        }
        if (!string.IsNullOrWhiteSpace(yerelArsiv))
        {
            try { yerel = Yerel.Bul(yerelArsiv, ad, kategoriYolu, log); } catch (Exception e) { log($"   Arşiv okunamadı: {e.Message}"); }
            if (yerel != null && kullanilan.Contains("yerel:" + yerel.Yol) && yenile) yerel = null;   // "Farklı resim": aynısını verme
            // Adı birebir tutan kendi resmin internetten önce gelir
            if (yerel != null && yerel.Birebir && !yenile && YereldenKoy(yerel, ad, klasor, kullanilan, log)) return (Durum.Yerel, 1);
        }
        if (yenile || (mevcut > 0 && !yedekVar)) return null;
        // Ürünün hiç resmi yoksa: ürün arşivinde aynı ürün, sonra daha önce okunmuş başka veritabanlarında adı tutan resim
        if (arsiv?.Bul(ad, kategoriYolu, adet) is { } k && ArsivdenKoy(k, ad, klasor, adet, kullanilan, log)) return (Durum.Arsiv, adet);
        if (vt?.ArsivBul(ad, kategoriYolu) is { } onceki && VtKoy(onceki, ad, klasor, kullanilan, log, "daha önce okunan bir veritabanından")) return (Durum.Vt, 1);
        return null;
    }

    /// <summary>Bir ürünün resmini indirir. kullanilan: daha önce indirilmiş adresler (tekrar gelmesin).</summary>
    public static async Task<(Durum durum, int sayi)> UrunIndir(string ad, string sorgu, string klasor, int adet, Action<string> log,
        List<string> kullanilan, bool yenile, CancellationToken t, string yerelArsiv = null, string kategoriYolu = null,
        Func<List<string>, Task<int>> dogrula = null, bool yemek = true, DbResim.Secim vt = null, bool vtUstune = false, UrunArsivi arsiv = null)
    {
        kullanilan ??= new();
        if (InternetsizKoy(ad, klasor, adet, log, kullanilan, yenile, yerelArsiv, kategoriYolu, vt, vtUstune, arsiv, out var yerel) is { } hazir) return hazir;
        var mevcut = MevcutResimler(klasor, ad);
        bool yedekVardi = kullanilan.Remove(YedekIsareti);
        // Yenilemede eski resim yeni gelene kadar korunur; bulunamazsa yerinde kalır.
        int kaydedilen = 0;
        log($"  … {ad}  [arama: {sorgu}]");
        var adaylar = new List<(string dosya, string url)>();
        void Kaydet(string dosyaYolu, string url)
        {
            var hedef = adet == 1 ? $"{ad}.jpg" : $"{ad}_{kaydedilen + 1}.jpg";
            if (kaydedilen == 0 && (yenile || yedekVardi))
                foreach (var f in mevcut) try { File.Delete(Path.Combine(klasor, f)); } catch { }
            File.Move(dosyaYolu, Path.Combine(klasor, hedef), true);
            if (kaydedilen++ == 0) IsaretleriKaldir(kullanilan);
            kullanilan.Add(url);
        }
        // Yapay zekâ kontrolü: adaylardan ürüne uyanı seçtirir (0 = hiçbiri, -1 = kontrol yapılamadı)
        async Task<bool> AdaylariDegerlendir()
        {
            if (adaylar.Count == 0) return false;
            int secim = -1;
            try { secim = await dogrula(adaylar.Select(x => x.dosya).ToList()); }
            catch (OperationCanceledException) when (t.IsCancellationRequested) { throw; }
            catch { secim = -1; }
            if (secim > 0 && secim <= adaylar.Count)
            {
                Kaydet(adaylar[secim - 1].dosya, adaylar[secim - 1].url);
                log($"     (yapay zekâ {adaylar.Count} resimden {secim}. resmi seçti)");
            }
            else if (secim < 0) Kaydet(adaylar[0].dosya, adaylar[0].url);
            else
            {
                log($"     (yapay zekâ {adaylar.Count} resmi de uygun bulmadı, sonrakilere bakılıyor)");
                foreach (var x in adaylar) kullanilan.Add(x.url);
            }
            foreach (var x in adaylar) try { if (File.Exists(x.dosya)) File.Delete(x.dosya); } catch { }
            adaylar.Clear();
            return kaydedilen >= adet;
        }
        bool kontrollu = dogrula != null && adet == 1;
        int tur = 0;
        try
        {
            foreach (var r in await Adaylar(sorgu, adet, log, ad, t, yemek))
            {
                if (kaydedilen >= adet || tur >= 3) break;
                var url = r.GetValueOrDefault("image");
                if (string.IsNullOrEmpty(url) || kullanilan.Contains(url)) continue;
                byte[] veri;
                try
                {
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(t);
                    cts.CancelAfter(TimeSpan.FromSeconds(12));
                    using var istek = new HttpRequestMessage(HttpMethod.Get, url);
                    istek.Headers.Accept.ParseAdd("image/avif,image/webp,image/apng,image/*,*/*;q=0.8");
                    if (Uri.TryCreate(r.GetValueOrDefault("url"), UriKind.Absolute, out var sayfa)) istek.Headers.Referrer = sayfa;
                    using var c = await Http.SendAsync(istek, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                    if (c.StatusCode != HttpStatusCode.OK) continue;
                    veri = await SinirliOku(c, AzamiResimBayt, cts.Token);
                    if (veri == null) continue;
                }
                catch when (!t.IsCancellationRequested) { continue; }
                var gecici = Path.Combine(klasor, $".yeni_{Guid.NewGuid():N}");
                if (!Resim.KareJpegKaydet(veri, gecici)) continue;
                if (!kontrollu) { Kaydet(gecici, url); continue; }
                adaylar.Add((gecici, url));
                if (adaylar.Count >= 3) { tur++; if (await AdaylariDegerlendir()) break; }
            }
            if (kontrollu && kaydedilen < adet && adaylar.Count > 0) await AdaylariDegerlendir();
        }
        finally
        {
            foreach (var x in adaylar) try { if (File.Exists(x.dosya)) File.Delete(x.dosya); } catch { }
            // Yarıda kalmış eski adaylar. Yeni olanlara dokunulmaz: aynı klasörde başka bir ürün iniyor olabilir ("Farklı resim").
            foreach (var f in Directory.GetFiles(klasor, ".yeni_*"))
                try { if (File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddMinutes(-15)) File.Delete(f); } catch { }
        }
        if (kaydedilen == 0 && yerel != null && YereldenKoy(yerel, ad, klasor, kullanilan, log)) return (Durum.Yerel, 1);
        if (kaydedilen == 0)
        {
            if (yenile && mevcut.Count > 0 && !yedekVardi)
            {
                log($"  ✗ {ad}: farklı resim bulunamadı, eskisi duruyor");
                return (Durum.Yok, 0);
            }
            try
            {
                Resim.YedekGorsel(ad, Path.GetFileName(klasor.TrimEnd(Path.DirectorySeparatorChar)), Path.Combine(klasor, $"{ad}.jpg"));
                kullanilan.Add(YedekIsareti);
                log($"  ~ {ad} (bulunamadı, adı yazılı yedek görsel konuldu)");
                return (Durum.Yedek, -1);
            }
            catch { }
        }
        log($"  {(kaydedilen > 0 ? "✓" : "✗")} {ad} ({kaydedilen}/{adet})");
        return (kaydedilen > 0 ? Durum.Indi : Durum.Yok, kaydedilen);
    }

    public sealed record Kirpma(string Dosya, double[] Kutu);

    /// <summary>
    /// Tüm ürünlerin resimlerini hazırlar; her ürün için olay(kategori, ürün, durum, yol) bir kez çağrılır. Önce internet gerektirmeyen
    /// kaynaklara bakılır, kalanlar internette aranır. arsiv: ürün arşivi (null: kullanılmaz). aramadanOnce: internette aranacak ürünler
    /// belli olunca, arama başlamadan çağrılır.
    /// </summary>
    public static Task<List<string>> HepsiniIndir(List<Kategori> kategoriler, string cikti, int adet, string ek,
        Action<string> log, Action<string, Urun, Durum, string> olay, bool klasorArama, bool yenile,
        Dictionary<string, Kirpma> kirpmalar, CancellationToken t, string surum, string yerelArsiv = null,
        Func<Kategori, Urun, List<string>, Task<int>> dogrula = null, DbResim.Secim vt = null, Func<Kategori, Urun, bool> vtUstune = null,
        Func<Kategori, Urun, bool> elleSecildi = null, UrunArsivi arsiv = null, Func<HashSet<Urun>, Task> aramadanOnce = null) =>
        HepsiniIndir(kategoriler, cikti, adet, ek, log, olay, klasorArama, yenile, kirpmalar, t, surum, yerelArsiv, dogrula,
            Metin.YemekListesiMi(kategoriler), vt, vtUstune, elleSecildi, arsiv, aramadanOnce);

    public static async Task<List<string>> HepsiniIndir(List<Kategori> kategoriler, string cikti, int adet, string ek,
        Action<string> log, Action<string, Urun, Durum, string> olay, bool klasorArama, bool yenile,
        Dictionary<string, Kirpma> kirpmalar, CancellationToken t, string surum, string yerelArsiv,
        Func<Kategori, Urun, List<string>, Task<int>> dogrula, bool yemek, DbResim.Secim vt = null, Func<Kategori, Urun, bool> vtUstune = null,
        Func<Kategori, Urun, bool> elleSecildi = null, UrunArsivi arsiv = null, Func<HashSet<Urun>, Task> aramadanOnce = null)
    {
        int toplam = kategoriler.Sum(k => k.Urunler.Count), yazilamayan = 0;
        Directory.CreateDirectory(cikti);
        var kayit = KullanilanOku(cikti);
        log($"[v{surum}] {kategoriler.Count} klasör, {toplam} ürün. Çıktı: {Resim.Boyut}x{Resim.Boyut} JPEG\n");
        var basarisiz = new List<string>();
        var sayilar = new Dictionary<Durum, int>();
        var kalan = new List<(Kategori k, Urun u)>();
        Kategori yazilan = null;

        // Önce internet gerektirmeyenler. Birkaç saniye sürer: öndeki ürünlerin internette aranması beklenmez, yapay zekâdan da
        // yalnızca gerçekten aranacak ürünler için arama terimi istenir.
        try
        {
            foreach (var k in kategoriler)
            {
                Directory.CreateDirectory(Sql.KlasorYolu(cikti, k.Yol));
                foreach (var u in k.Urunler)
                    if (!await Isle(k, u, (klasor, liste, satir) => Task.FromResult(Internetsiz(k, u, klasor, liste, satir)))) kalan.Add((k, u));
            }
        }
        finally { KullanilanYaz(cikti, kayit); }
        if (toplam > kalan.Count)
            log($"\n{toplam - kalan.Count} ürünün resmi hazır ({Ozet()})." + (kalan.Count > 0 ? $" {kalan.Count} ürün internette aranacak.\n" : "\n"));

        if (kalan.Count > 0 && aramadanOnce != null) await aramadanOnce(kalan.Select(x => x.u).ToHashSet());
        yazilan = null;
        foreach (var (k, u) in kalan)
        {
            var durum = Durum.Var;
            await Isle(k, u, async (klasor, liste, satir) => durum = (await UrunIndir(u.Ad, Sorgu(u.Ad, u.Arama, k.Yol, ek, klasorArama), klasor, adet, satir,
                liste, yenile, t, yerelArsiv, k.Yol, dogrula == null ? null : d => dogrula(k, u, d), yemek, vt, vtUstune?.Invoke(k, u) ?? false, arsiv)).durum);
            KullanilanYaz(cikti, kayit);
            if (durum is not (Durum.Var or Durum.Yerel or Durum.Vt or Durum.Arsiv)) await Task.Delay(1500, t);
        }
        if (kalan.Count > 0) log("");
        log("Bitti. Resimler: " + Path.GetFullPath(cikti));
        if (basarisiz.Count > 0)
        {
            log("\nFotoğrafı bulunamayanlar (yedek görsel kondu; galeriden 'Farklı resim' ya da 'Dosya seç' ile değiştir):");
            foreach (var b in basarisiz) log("  - " + b);
        }
        return basarisiz;

        string Ozet() => string.Join(", ", new[]
        {
            (Durum.Arsiv, "ürün arşivinden"), (Durum.Vt, "veritabanından"), (Durum.Brosur, "broşürden"), (Durum.Yerel, "kendi arşivinden"), (Durum.Var, "zaten vardı"),
        }.Where(x => sayilar.ContainsKey(x.Item1)).Select(x => $"{sayilar[x.Item1]} {x.Item2}"));

        // Bir ürünün bir adımı; adım null döndürürse ürün bitmemiştir (false)
        async Task<bool> Isle(Kategori k, Urun u, Func<string, List<string>, Action<string>, Task<Durum?>> adim)
        {
            t.ThrowIfCancellationRequested();
            var klasor = Sql.KlasorYolu(cikti, k.Yol);
            var anahtar = $"{k.Yol.Replace('/', Path.DirectorySeparatorChar)}/{u.Ad}";
            if (!kayit.TryGetValue(anahtar, out var liste)) kayit[anahtar] = liste = new();
            void Satir(string m)
            {
                if (yazilan != k) { log($"{(yazilan == null ? "" : "\n")}[{k.Yol.Replace("/", " / ")}]"); yazilan = k; }
                log(m);
            }
            Durum durum;
            string resim = null, hata = null;
            try
            {
                if (await adim(klasor, liste, Satir) is not { } d) return false;
                (durum, resim, yazilamayan) = (d, Sql.ResimBul(klasor, u.Ad), 0);
                if (durum is Durum.Indi or Durum.Vt or Durum.Yerel) arsiv?.Ekle(u.Ad, k.Yol, resim, liste);     // listede başka kategoride de olabilir
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException && !t.IsCancellationRequested)
            {
                // Tek ürünün dosyası yazılamadı (başka programda açık, geçersiz ad…): iş sürsün. Üst üste oluyorsa sorun klasörde / disktedir.
                (durum, hata) = (Durum.Yok, e.Message);
                yazilamayan++;
                Satir($"  ✗ {u.Ad}: kaydedilemedi ({hata})");
            }
            sayilar[durum] = sayilar.GetValueOrDefault(durum) + 1;
            if (durum is Durum.Yok or Durum.Yedek) basarisiz.Add($"{k.Yol.Replace("/", " / ")} / {u.Ad}");
            olay(k.Yol, u, durum, resim);
            return hata == null || yazilamayan < 5 ? true : throw new HataMesaji("Resimler kaydedilemiyor: " + hata);
        }

        Durum? Internetsiz(Kategori k, Urun u, string klasor, List<string> liste, Action<string> satir)
        {
            // Kullanıcının bu oturumda seçtiği resim ("Dosya seç" / "Farklı resim") yeniden indirmede ezilmez
            if (!yenile && elleSecildi?.Invoke(k, u) == true && Sql.ResimBul(klasor, u.Ad) != null)
            {
                satir($"  ✓ {u.Ad} (senin seçtiğin resim duruyor)");
                return Durum.Var;
            }
            bool ustune = vtUstune?.Invoke(k, u) ?? false;
            if (kirpmalar != null && kirpmalar.TryGetValue(Metin.Norm(u.Ad), out var kp))
            {
                // Müşterinin veritabanındaki düzgün boyutlu ürün fotoğrafı, broşürden kesilenden önce gelir
                var v = vt?.Bul(u.Ad) is { Kucuk: false } ? VtDene(u.Ad, klasor, liste, yenile, vt, ustune, satir) : VtSonuc.Yok;
                if (v == VtSonuc.ZatenVar) satir($"  ✓ {u.Ad} (zaten var, atlandı)");
                if (v != VtSonuc.Yok) return v == VtSonuc.Kondu ? Durum.Vt : Durum.Var;
                try
                {
                    if (Resim.BrosurdenKes(kp.Dosya, kp.Kutu, Path.Combine(klasor, $"{u.Ad}.jpg")))
                    {
                        satir($"  ✓ {u.Ad} (broşürden alındı)");
                        // "Adı yazılı kart" işareti kalkar: sonraki indirme bu resmi kart sanıp değiştirmesin
                        IsaretleriKaldir(liste);
                        liste.Add(BrosurIsareti);
                        return Durum.Brosur;
                    }
                }
                catch (Exception e) { satir($"  {u.Ad}: broşürden kesilemedi ({e.GetType().Name}), diğer kaynaklara bakılıyor"); }
            }
            return InternetsizKoy(u.Ad, klasor, adet, satir, liste, yenile, yerelArsiv, k.Yol, vt, ustune, arsiv, out _)?.durum;
        }
    }
}
