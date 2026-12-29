using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UrunMotor;

/// <summary>Menü / broşür okuma: Gemini (ücretsiz AI Studio anahtarı), yedekler Groq, NVIDIA, Mistral; yerel Ollama.</summary>
public static class Yapay
{
    public const string MenuPrompt = """
Bu bir restoran menüsü. Menüdeki TÜM satılan ürünleri çıkar ve SADECE aşağıdaki formatta düz metin yaz, başka hiçbir açıklama yazma:

# Kategori
## Pişme Şekli
### Menü
Ürün Adı | arama terimi | fiyat | porsiyonlar
### Sadece Yemek
Ürün Adı | arama terimi | fiyat | porsiyonlar

Kurallar:
- Kategori: menüdeki ana grup (Döner, Burger, Pizza, Ramen, Tatlılar, İçecekler, Alkollü İçecekler vb.). Menüdeki başlıkları kullan.
- Pişme Şekli: Izgara, Kızartma, Fırın, Haşlama, Tava, Ocakbaşı, Soğuk gibi. Pişme şekli olmayan ürünlerde (içecek, hazır tatlı vb.) "Hazır" yaz.
- Ürün yanında patates, içecek vb. ile birlikte set/menü olarak satılıyorsa "Menü", tek başına ise "Sadece Yemek" altına koy.
- Ürün Adı: menüde yazdığı gibi (fiyat, gramaj açıklaması ve emoji olmadan). Aynı ürünü tekrar yazma.
- arama terimi: o ürünün internette doğru fotoğrafını bulduracak 2-6 kelimelik Türkçe arama (ör. "tavuk döner dürüm", "efes pilsen 50 cl şişe", "cheeseburger menü patates kola").
- fiyat: menüde yazan fiyat, sadece sayı (ör. 250 veya 87.50; TL/₺ yazma). Fiyat yoksa "| fiyat" kısmını hiç yazma.
- PORSİYONLAR: Bir ürünün Az / Yarım / Tam / 1,5 / Duble / Küçük / Orta / Büyük gibi porsiyon seçenekleri varsa
  bunları AYRI ÜRÜN YAZMA. Ürünü bir kez yaz; "fiyat" kısmına normal porsiyonun (Tam / Normal / 1 Porsiyon,
  yoksa en ucuz) fiyatını, "porsiyonlar" kısmına diğerlerini "ad=fiyat" şeklinde noktalı virgülle yaz.
  Örnek: "Et Döner Porsiyon | et döner porsiyon | 250 | Az=180; 1,5=350; Duble=450"
  Porsiyonu olmayan üründe "| porsiyonlar" kısmını hiç yazma. Ondalıklı porsiyonları virgülle yaz (1,5).
- Okunamayan veya emin olmadığın ürünleri atlama, en iyi tahminini yaz.
- ÖDEME: Menüde kabul edilen ödeme yöntemleri / yemek kartları (yazı ya da logo: Sodexo, Pluxee, Multinet,
  Ticket, Edenred, Setcard, Metropol, Paye, Tokenflex, Kredi Kartı, Nakit vb.) görünüyorsa EN SONA tek satır yaz:
  ÖDEME: Sodexo, Multinet, Ticket
  Sadece "yemek kartı geçerlidir" gibi genel bir ifade varsa:  ÖDEME: Yemek Kartı
  Ödeme bilgisi yoksa bu satırı hiç yazma.

""";

    public const string ListePrompt = """
Aşağıda bir işletmenin düz ürün listesi var. Bu ürünleri gruplayıp SADECE aşağıdaki formatta düz metin yaz, başka açıklama yazma:

Restoran/kafe ürünleri (yemek, içecek, tatlı) ise:
# Kategori
## Pişme Şekli
### Menü   (veya ### Sadece Yemek)
Ürün Adı | arama terimi | fiyat | porsiyonlar

Manav, market, kasap gibi pişmemiş/ham ürünler ise sadece kategori kullan:
# Kategori   (ör. Sebzeler, Meyveler, Yeşillikler, Kuruyemiş, Et Ürünleri)
Ürün Adı | arama terimi | fiyat

Listede ürünün yanında fiyat varsa sadece sayı olarak "| fiyat" kısmına yaz; yoksa o kısmı yazma.
Aynı ürünün Az / Tam / 1,5 / Duble / Küçük / Büyük gibi porsiyonları ayrı satırlarda yazılmışsa onları
TEK ürün yap: "fiyat" = normal (Tam/Normal) porsiyonun fiyatı, "porsiyonlar" = diğerleri "ad=fiyat; ad=fiyat".
Örnek: "Tavuk Döner | tavuk döner porsiyon | 200 | Az=150; 1,5=280"

Kurallar:
- Pişme Şekli: Izgara, Kızartma, Fırın, Haşlama, Tava, Ocakbaşı, Soğuk; pişme şekli olmayan restoran ürünlerinde "Hazır".
- Menü: patates/içecek ile set olarak satılan ürünler; diğerleri "Sadece Yemek".
- Ürün Adı: listede yazdığı gibi, sadece yazım hatalarını düzelt (Havuc→Havuç, Mandalin→Mandalina) ve sondaki noktayı sil. Tekrarlananları bir kez yaz. Hiçbir ürünü atlama.
- arama terimi: ürünün internette doğru fotoğrafını bulduracak 2-6 kelimelik Türkçe arama. Yerel/yöresel çeşit isimlerini anlaşılır yaz (ör. "Topan patlıcan" → "topan yuvarlak patlıcan", "Elma starking" → "starking kırmızı elma").
- ÖDEME: Listede kabul edilen ödeme yöntemleri / yemek kartları (yazı ya da logo: Sodexo, Pluxee, Multinet,
  Ticket, Edenred, Setcard, Metropol, Paye, Tokenflex, Kredi Kartı, Nakit vb.) görünüyorsa EN SONA tek satır yaz:
  ÖDEME: Sodexo, Multinet, Ticket
  Sadece "yemek kartı geçerlidir" gibi genel bir ifade varsa:  ÖDEME: Yemek Kartı
  Ödeme bilgisi yoksa bu satırı hiç yazma.

Liste:

""";

    const string BirlesikPrompt = """
Sana bir işletmenin menüsüyle ilgili {n} resim veriyorum (sırayla 1, 2, ...).
Resimlerin bazıları ürün fotoğraflı tasarımlı broşür/menü, bazıları düz yazı liste (ör. WhatsApp mesajı
ekran görüntüsü) olabilir.{liste_notu}

GÖREV: Tüm kaynakları KARŞILAŞTIR ve satılan TÜM ürünleri tek bir listede birleştir.
- Bir kaynakta olup diğerinde olmayan ürünleri de ekle; HİÇBİR ürünü atlama.
- Aynı ürün farklı adla geçiyorsa (ör. "Ciğerli Pilav" / "Nohutlu Ciğerli Pilav") tek ürün yap.
- Fiyatlar farklıysa YAZILI LİSTEDEKİ fiyatı kullan (daha güncel); listede yoksa broşürdeki.
- kategori: menüdeki başlık (ör. "Izgara & Et Ürünleri", "Pilav Çeşitleri", "İçecekler", "Menüler"), kısa ve düzgün.
- pisme: Izgara, Kızartma, Fırın, Haşlama, Tava, Ocakbaşı, Soğuk; pişme şekli yoksa "Hazır".
- tip: patates/içecekle birlikte set olarak satılanlar "Menü", diğerleri "Sadece Yemek".
- PORSİYON: aynı ürünün boy/miktar seçenekleri (Yarım Ekmek / 3 Parça, Tek / Buçuk / Duble, Az / Tam / 1,5,
  Küçük / Büyük) AYRI ÜRÜN DEĞİL: ürünü bir kez yaz, "fiyat" = ilk/normal seçeneğin fiyatı, diğerleri
  "porsiyonlar". Servis şekli tamamen farklıysa (ekmek arası vs. 200 gr porsiyon tabak) ayrı ürün yap.
  Tat/çeşit seçenekleri (Fuse Tea Mango / Şeftali, Acılı / Acısız Şalgam) ayrı ürün.
- ad: düzgün Türkçe ürün adı, fiyat ve emoji olmadan.
- arama: ürünün internette doğru fotoğrafını bulduracak 2-6 kelimelik Türkçe arama.
- resim: Ürünün broşürde KENDİNE AİT ayrı bir fotoğrafı varsa {"sayfa": resim no, "kutu": [ymin, xmin, ymax, xmax]}
  (0-1000 arası normalize koordinat). Kutu sadece yemek fotoğrafını kapsasın: yazı, fiyat etiketi, logo hariç.
  Fotoğraf birden fazla farklı ürünü birlikte gösteriyorsa (ör. içecek şişeleri grubu) ya da emin değilsen null.
- odeme: menüde/listede geçen ödeme yöntemleri ve yemek kartları (logo ya da yazı: Ticket, Setcard, Metropol,
  Sodexo, Multinet, Tokenflex, Visa/Mastercard → "Kredi Kartı"...). Sadece "tüm yemek kartları geçerli" gibi
  genel bir ifade varsa "Yemek Kartı" da ekle.
- farklar: kısa Türkçe notlar — sadece listede olanlar, sadece broşürde olanlar, fiyatı farklı olanlar,
  ekstralar (ör. "Patates Kızartması sadece listede", "cheddar/ranch sos +10 TL").

SADECE şu JSON'u döndür:
{"urunler":[{"kategori":"","pisme":"","tip":"Sadece Yemek","ad":"","arama":"","fiyat":0,
"porsiyonlar":[{"ad":"","fiyat":0}],"resim":null}],"odeme":[],"farklar":[]}

""";

    public static readonly string[] GeminiYedek = { "gemini-flash-latest", "gemini-flash-lite-latest" };
    /// <summary>Google'ın açık modeli: aynı anahtarla, Flash'tan ayrı kotayla çalışır, düşünme yapmaz.</summary>
    public static readonly string[] GemmaYedek = { "gemma-4-31b-it", "gemma-4-26b-a4b-it" };
    public const string GroqModel = "qwen/qwen3.8-27b";
    public const int GroqResimSiniri = 3;
    static readonly HashSet<string> UcretsizKapali = new();
    const string UcretsizKapaliMesaj = "Bu Gemini anahtarının Google projesinde ücretsiz kullanım kapalı (Google ödeme istiyor). " +
        "Kişisel bir Gmail hesabıyla aistudio.google.com/apikey adresinden yeni anahtar al; bu arada Groq kullanılıyor.";
    public const string OllamaModel = "qwen2.5vl:7b";
    public const string OllamaUrl = "http://localhost:11434";
    static readonly HashSet<string> GeminiKapali = new();
    static readonly Dictionary<string, List<string>> ModelOnbellek = new();
    static readonly string[] MistralModeller = { "mistral-small-latest", "mistral-medium-latest" };

    static HttpClient Http => Arama.Http;
    // Ollama bu bilgisayarda çalışır; ortak istemci (Arama.Http) yalnızca internete bağlanır
    static readonly HttpClient OllamaHttp = new() { Timeout = Timeout.InfiniteTimeSpan };

    // ------------------------------------------------------------------ nabız (uzun beklemelerde log)
    sealed class Nabiz : IDisposable
    {
        readonly CancellationTokenSource _c = new();
        public int Gelen, Dusunce;
        public Nabiz(Action<string> log, Func<Nabiz, int, string> mesaj)
        {
            var sw = Stopwatch.StartNew();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        await Task.Delay(20000, _c.Token);
                        log(mesaj(this, (int)sw.Elapsed.TotalSeconds));
                    }
                }
                catch (OperationCanceledException) { }
            });
        }
        public void Dispose() { _c.Cancel(); _c.Dispose(); }
    }

    sealed class ZamanAsimi : Exception { public ZamanAsimi(string m) : base(m) { } }

    /// <summary>Satır satır okur; okumaSn boyunca HİÇ veri gelmezse ZamanAsimi.</summary>
    static async IAsyncEnumerable<string> Satirlar(Stream s, int okumaSn, int toplamSn, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken t)
    {
        using var r = new StreamReader(s, Encoding.UTF8);
        var sw = Stopwatch.StartNew();
        while (true)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(t);
            cts.CancelAfter(TimeSpan.FromSeconds(okumaSn));
            string satir;
            try { satir = await r.ReadLineAsync(cts.Token); }
            catch (OperationCanceledException) when (!t.IsCancellationRequested) { throw new ZamanAsimi("veri gelmedi"); }
            if (satir == null) yield break;
            if (sw.Elapsed.TotalSeconds > toplamSn) throw new ZamanAsimi("toplam süre aşıldı");
            yield return satir;
        }
    }

    // ------------------------------------------------------------------ Gemini
    static async Task<(int kod, string metin, string ham, string neden)> GeminiAkis(string model, string anahtar, JsonObject govde,
        Action<string> log, CancellationToken t, int okumaSn = 120, int toplamSn = 600)
    {
        using var nabiz = new Nabiz(log, (n, sn) => n.Gelen > 0 ? $"   … {model} yazıyor ({sn} sn, {n.Gelen} karakter geldi)"
            : n.Dusunce > 0 ? $"   … {model} düşünüyor ({sn} sn)" : $"   … {model} bekleniyor ({sn} sn)");
        // Anahtar adreste değil başlıkta gider: adresler vekil sunucu / hata kayıtlarına yazılabilir
        var url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:streamGenerateContent?alt=sse";
        using var istek = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(govde.ToJsonString(), Encoding.UTF8, "application/json") };
        istek.Headers.TryAddWithoutValidation("x-goog-api-key", anahtar.Trim());
        using var baglanti = CancellationTokenSource.CreateLinkedTokenSource(t);
        baglanti.CancelAfter(TimeSpan.FromSeconds(okumaSn));
        HttpResponseMessage c;
        try { c = await Http.SendAsync(istek, HttpCompletionOption.ResponseHeadersRead, baglanti.Token); }
        catch (OperationCanceledException) when (!t.IsCancellationRequested) { throw new ZamanAsimi("bağlantı"); }
        using (c)
        {
            if (c.StatusCode != HttpStatusCode.OK) return ((int)c.StatusCode, "", await c.Content.ReadAsStringAsync(t), "");
            var parcalar = new StringBuilder();
            string neden = "";
            await foreach (var satir in Satirlar(await c.Content.ReadAsStreamAsync(t), okumaSn, toplamSn, t))
            {
                if (!satir.StartsWith("data:", StringComparison.Ordinal)) continue;
                JsonNode veri;
                try { veri = JsonNode.Parse(satir[5..].Trim()); } catch (JsonException) { continue; }
                if (veri?["candidates"] is JsonArray adaylar)
                    foreach (var aday in adaylar)
                    {
                        if (aday?["content"]?["parts"] is JsonArray ps)
                            foreach (var p in ps)
                            {
                                var metin = p?["text"]?.GetValue<string>() ?? "";
                                if (p?["thought"]?.GetValueKind() == JsonValueKind.True) nabiz.Dusunce += Math.Max(1, metin.Length);
                                else if (metin.Length > 0) { parcalar.Append(metin); nabiz.Gelen += metin.Length; }
                            }
                        var fr = aday?["finishReason"]?.GetValue<string>();
                        if (!string.IsNullOrEmpty(fr)) neden = fr;
                    }
                var blok = veri?["promptFeedback"]?["blockReason"]?.GetValue<string>();
                if (!string.IsNullOrEmpty(blok)) neden = blok;
            }
            return (200, parcalar.ToString(), "", neden);
        }
    }

    /// <summary>Anahtarın kullanabildiği güncel 'flash' modelleri (en yeni numaralı önce).</summary>
    public static async Task<List<string>> GeminiModelleri(string anahtar, CancellationToken t)
    {
        lock (ModelOnbellek) if (ModelOnbellek.TryGetValue(anahtar, out var o)) return o;
        var adaylar = new HashSet<string>();
        var gemmalar = new HashSet<string>();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(t);
            cts.CancelAfter(TimeSpan.FromSeconds(20));
            using var istek = new HttpRequestMessage(HttpMethod.Get, "https://generativelanguage.googleapis.com/v1beta/models?pageSize=200");
            istek.Headers.TryAddWithoutValidation("x-goog-api-key", anahtar.Trim());
            using var c = await Http.SendAsync(istek, cts.Token);
            c.EnsureSuccessStatusCode();
            var js = await c.Content.ReadAsStringAsync(cts.Token);
            if (JsonNode.Parse(js)?["models"] is JsonArray ms)
                foreach (var m in ms)
                {
                    var ad = (m?["name"]?.GetValue<string>() ?? "").Split('/').Last();
                    var yontem = m?["supportedGenerationMethods"] as JsonArray;
                    if (yontem != null && yontem.Any(x => x?.GetValue<string>() == "generateContent") && ad.Contains("flash") &&
                        !new[] { "image", "tts", "audio", "live", "embedding", "thinking", "exp", "preview", "8b" }.Any(ad.Contains))
                        adaylar.Add(ad);
                    else if (yontem != null && yontem.Any(x => x?.GetValue<string>() == "generateContent") &&
                             Regex.IsMatch(ad, @"^gemma-([4-9]|\d\d)") && ad.EndsWith("-it", StringComparison.Ordinal) && !Regex.IsMatch(ad, @"-e\d+b"))
                        gemmalar.Add(ad);
                }
        }
        catch (Exception) when (!t.IsCancellationRequested) { }
        var liste = ModelSirala(adaylar, gemmalar);
        lock (ModelOnbellek) ModelOnbellek[anahtar] = liste;
        return liste;
    }

    /// <summary>Gemini anahtarıyla denenecek sıra: en iyi 2 Flash + 1 Flash-Lite, ardından Gemma (aynı anahtar, ayrı kota).</summary>
    internal static List<string> ModelSirala(IEnumerable<string> adaylarG, IEnumerable<string> gemmalarG)
    {
        var adaylar = new HashSet<string>(adaylarG);
        var gemmalar = new HashSet<string>(gemmalarG);
        var sirali = adaylar.OrderBy(x => x, StringComparer.Ordinal).OrderByDescending(x => x, new ModelSirasi()).ToList();
        // En yeni Flash'lar yoğunlukta takılabiliyor: en iyi 2 Flash + 1 Lite, sonra Gemma (ayrı kota).
        var flash = sirali.Where(m => !m.Contains("lite")).Take(2).Concat(sirali.Where(m => m.Contains("lite")).Take(1)).ToList();
        if (flash.Count == 0) flash.AddRange(GeminiYedek);
        else if (!flash.Contains("gemini-flash-latest") && !adaylar.Any(m => !m.Contains("lite") && m.EndsWith("-latest", StringComparison.Ordinal)))
            flash.Add("gemini-flash-latest");
        var gemma = gemmalar.OrderByDescending(m => Regex.Match(m, @"(\d+)b").Success ? int.Parse(Regex.Match(m, @"(\d+)b").Groups[1].Value) : 0)
            .ThenBy(m => m, StringComparer.Ordinal).Take(2).ToList();
        if (gemma.Count == 0) gemma.AddRange(GemmaYedek);
        return flash.Concat(gemma).Distinct().ToList();
    }

    sealed class ModelSirasi : IComparer<string>
    {
        static (bool, bool, List<int>) Anahtar(string ad)
        {
            var s = Regex.Matches(ad, @"\d+").Take(2).Select(m => int.TryParse(m.Value, out var n) ? n : 0).ToList();
            if (s.Count == 0) s.Add(0);
            return (!ad.Contains("lite"), !ad.EndsWith("-latest", StringComparison.Ordinal), s);
        }
        public int Compare(string a, string b)
        {
            var (a1, a2, a3) = Anahtar(a); var (b1, b2, b3) = Anahtar(b);
            int c = a1.CompareTo(b1); if (c != 0) return c;
            c = a2.CompareTo(b2); if (c != 0) return c;
            for (int i = 0; i < Math.Min(a3.Count, b3.Count); i++) { c = a3[i].CompareTo(b3[i]); if (c != 0) return c; }
            return a3.Count.CompareTo(b3.Count);
        }
    }

    public sealed class AnahtarHatasi : Exception { public AnahtarHatasi(string m) : base(m) { } }

    public static async Task<string> Gemini(IList<string> grup, string anahtar, string modelTercih, string istem, Action<string> log,
        CancellationToken t, bool jsonMod = false, int resimBoyu = 1600)
    {
        lock (UcretsizKapali) if (UcretsizKapali.Contains(anahtar)) throw new HataMesaji(UcretsizKapaliMesaj);
        var parcalar = new JsonArray();
        if (grup.Count > 0) log($"   {grup.Count} resim hazırlanıyor...");
        foreach (var g in grup)
        {
            var (mime, veri) = Resim.DosyaHazirla(g, resimBoyu);
            parcalar.Add(new JsonObject { ["inline_data"] = new JsonObject { ["mime_type"] = mime, ["data"] = veri } });
        }
        parcalar.Add(new JsonObject { ["text"] = istem });
        log("   Uygun Gemini modelleri soruluyor...");
        var modeller = new List<string>(await GeminiModelleri(anahtar, t));
        if (!string.IsNullOrWhiteSpace(modelTercih)) { modeller.Remove(modelTercih.Trim()); modeller.Insert(0, modelTercih.Trim()); }
        List<string> acik;
        lock (GeminiKapali) acik = modeller.Where(m => !GeminiKapali.Contains(m)).ToList();
        if (acik.Count > 0) modeller = acik;
        var hatalar = new List<string>();
        for (int i = 0; i < modeller.Count; i++)
        {
            var model = modeller[i];
            bool gemmaMi = model.StartsWith("gemma", StringComparison.Ordinal);
            var config = new JsonObject { ["temperature"] = 0.1, ["maxOutputTokens"] = gemmaMi ? 8192 : 32768 };
            if (jsonMod && !gemmaMi) config["responseMimeType"] = "application/json";
            if (gemmaMi) log($"   (Gemini Flash olmadı; Google'ın Gemma modeli deneniyor, kotası ayrı)");
            var dusunme = gemmaMi ? new List<JsonObject>() : model.Contains("2.5")
                ? new List<JsonObject> { new() { ["thinkingBudget"] = 0 } }
                : new List<JsonObject>
                {
                    new() { ["thinkingLevel"] = "minimal", ["includeThoughts"] = true },
                    new() { ["thinkingLevel"] = "low", ["includeThoughts"] = true },
                    new() { ["thinkingLevel"] = "low" },
                };
            dusunme.Add(null);
            int mesgul = 0;
            while (true)
            {
                t.ThrowIfCancellationRequested();
                config.Remove("thinkingConfig");
                if (dusunme[0] != null) config["thinkingConfig"] = dusunme[0].DeepClone();
                var govde = new JsonObject
                {
                    ["contents"] = new JsonArray(new JsonObject { ["parts"] = parcalar.DeepClone() }),
                    ["generationConfig"] = config.DeepClone(),
                };
                log($"   → {model} deneniyor" + (mesgul > 0 ? $" (tekrar {mesgul})" : "") + "...");
                var sw = Stopwatch.StartNew();
                (int kod, string metin, string ham, string neden) c;
                try { c = await GeminiAkis(model, anahtar, govde, log, t); }
                catch (ZamanAsimi)
                {
                    log($"   {model}: 2 dakika boyunca hiç veri gelmedi, sonraki modele geçiliyor.");
                    hatalar.Add($"{model}: zaman aşımı");
                    break;
                }
                catch (HttpRequestException e)
                {
                    log($"   {model}: bağlantı hatası ({e.GetType().Name}), sonraki modele geçiliyor.");
                    hatalar.Add($"{model}: bağlantı");
                    break;
                }
                int sure = (int)sw.Elapsed.TotalSeconds;
                if (c.kod == 200)
                {
                    if (c.metin.Trim().Length > 0) { log($"   ✓ {model} cevap verdi ({sure} sn)."); return c.metin; }
                    log($"   {model}: boş cevap ({(c.neden.Length > 0 ? c.neden : "bilinmiyor")}), sonraki modele geçiliyor.");
                    hatalar.Add($"{model}: {(c.neden.Length > 0 ? c.neden : "boş")}");
                    break;
                }
                var hamK = c.ham.ToLowerInvariant();
                if (c.kod == 400 && config.ContainsKey("responseMimeType") && (hamK.Contains("mime") || hamK.Contains("json mode")))
                {
                    config.Remove("responseMimeType");
                    continue;
                }
                if (c.kod == 400 && (hamK.Contains("thinking") || hamK.Contains("thought")) && dusunme.Count > 1)
                {
                    dusunme.RemoveAt(0);
                    log($"   ({model} bu düşünme ayarını desteklemiyor, bir sonrakiyle deneniyor)");
                    continue;
                }
                if (c.kod == 403 && hamK.Contains("free tier is not available"))
                {
                    lock (UcretsizKapali) UcretsizKapali.Add(anahtar);
                    throw new HataMesaji(UcretsizKapaliMesaj);
                }
                if (c.kod is 400 or 401 or 403 && c.ham.Contains("API key"))
                    throw new AnahtarHatasi("Gemini anahtarı geçersiz — Ayarlar'dan yeniden gir.");
                if (c.kod == 404)
                {
                    lock (GeminiKapali) GeminiKapali.Add(model);
                    var m = Regex.Match(c.ham, @"use (?:models/)?([\w.\-]+)");
                    var oneri = m.Success ? m.Groups[1].Value.TrimEnd('.') : "";
                    log($"   {model}: Google bu modeli kapatmış" + (oneri.Length > 0 ? $", önerdiği {oneri} deneniyor." : "."));
                    hatalar.Add($"{model}: kapalı");
                    if (oneri.Length > 0 && !modeller.Skip(i + 1).Contains(oneri)) modeller.Insert(i + 1, oneri);
                    break;
                }
                if (c.kod == 429)
                {
                    bool gun = hamK.Contains("per day") || c.ham.Contains("PerDay");
                    var m = Regex.Match(c.ham, @"""retryDelay"":\s*""(\d+)");
                    int bekle = Math.Min(m.Success ? int.Parse(m.Groups[1].Value) + 2 : 30, 60);
                    if (gun || mesgul >= 2)
                    {
                        log($"   {model}: {(gun ? "günlük" : "dakikalık")} ücretsiz kota doldu, sonraki modele geçiliyor.");
                        hatalar.Add($"{model}: kota");
                        break;
                    }
                    mesgul++;
                    log($"   {model}: dakikalık kota doldu, {bekle} sn bekleniyor...");
                    await Task.Delay(bekle * 1000, t);
                    continue;
                }
                if (c.kod is 500 or 502 or 503 or 504)
                {
                    if (mesgul < 2)
                    {
                        mesgul++;
                        int bekle = 6 * mesgul;
                        log($"   {model}: Google sunucusu yoğun (HTTP {c.kod}), {bekle} sn sonra tekrar...");
                        await Task.Delay(bekle * 1000, t);
                        continue;
                    }
                    log($"   {model}: sunucu hâlâ yoğun, sonraki modele geçiliyor.");
                    hatalar.Add($"{model}: yoğun");
                    break;
                }
                var msg = Regex.Replace(c.ham.Length > 200 ? c.ham[..200] : c.ham, @"\s+", " ");
                log($"   {model}: HTTP {c.kod} — {msg}");
                hatalar.Add($"{model}: HTTP {c.kod}");
                break;
            }
        }
        throw new HataMesaji("Gemini menüyü okuyamadı → " + string.Join(" | ", hatalar.Count > 0 ? hatalar : new List<string> { "model yok" }));
    }

    // ------------------------------------------------------------------ Mistral (yedek)
    public static async Task<string> Mistral(IList<string> grup, string anahtar, string istem, Action<string> log, CancellationToken t,
        bool jsonMod = false, int resimBoyu = 1600)
    {
        var icerik = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = istem });
        foreach (var g in Resim.PdfleriAc(grup))
        {
            icerik.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = "data:image/jpeg;base64," + Resim.DosyaHazirla(g, resimBoyu).b64 });
        }
        var hatalar = new List<string>();
        foreach (var model in MistralModeller)
        {
            for (int deneme = 0; deneme < 3; deneme++)
            {
                var govde = new JsonObject
                {
                    ["model"] = model, ["temperature"] = 0.1, ["max_tokens"] = 16000, ["stream"] = true,
                    ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = icerik.DeepClone() }),
                };
                if (jsonMod) govde["response_format"] = new JsonObject { ["type"] = "json_object" };
                log($"   → Mistral {model} deneniyor" + (deneme > 0 ? $" (tekrar {deneme})" : "") + "...");
                var sw = Stopwatch.StartNew();
                int kod; string ham = "", metin = "";
                using (var nabiz = new Nabiz(log, (n, sn) => $"   … Mistral {model} çalışıyor ({sn} sn{(n.Gelen > 0 ? $", {n.Gelen} karakter geldi" : "")})"))
                {
                    try
                    {
                        using var istek = new HttpRequestMessage(HttpMethod.Post, "https://api.mistral.ai/v1/chat/completions")
                        { Content = new StringContent(govde.ToJsonString(), Encoding.UTF8, "application/json") };
                        istek.Headers.Authorization = new("Bearer", anahtar);
                        istek.Headers.Accept.ParseAdd("text/event-stream");
                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(t);
                        cts.CancelAfter(TimeSpan.FromSeconds(120));
                        using var c = await Http.SendAsync(istek, HttpCompletionOption.ResponseHeadersRead, cts.Token);
                        kod = (int)c.StatusCode;
                        if (kod != 200) ham = await c.Content.ReadAsStringAsync(t);
                        else
                        {
                            var sb = new StringBuilder();
                            await foreach (var satir in Satirlar(await c.Content.ReadAsStreamAsync(t), 120, 900, t))
                            {
                                if (!satir.StartsWith("data:", StringComparison.Ordinal)) continue;
                                var v = satir[5..].Trim();
                                if (v == "[DONE]") break;
                                JsonNode d;
                                try { d = JsonNode.Parse(v); } catch (JsonException) { continue; }
                                if (d?["choices"] is JsonArray ch)
                                    foreach (var x in ch)
                                    {
                                        var ct = x?["delta"]?["content"];
                                        string s = ct switch
                                        {
                                            JsonValue jv when jv.GetValueKind() == JsonValueKind.String => jv.GetValue<string>(),
                                            JsonArray ja => string.Concat(ja.Select(y => y?["text"]?.GetValue<string>() ?? "")),
                                            _ => "",
                                        };
                                        if (s.Length > 0) { sb.Append(s); nabiz.Gelen += s.Length; }
                                    }
                            }
                            metin = sb.ToString();
                        }
                    }
                    catch (Exception e) when (e is HttpRequestException or ZamanAsimi || (e is OperationCanceledException && !t.IsCancellationRequested))
                    {
                        log($"   Mistral {model}: bağlantı/zaman aşımı ({e.GetType().Name}).");
                        hatalar.Add($"{model}: bağlantı");
                        break;
                    }
                }
                if (kod == 200)
                {
                    if (metin.Trim().Length > 0) { log($"   ✓ Mistral {model} cevap verdi ({(int)sw.Elapsed.TotalSeconds} sn)."); return metin; }
                    hatalar.Add($"{model}: boş");
                    break;
                }
                if (kod is 401 or 403) throw new AnahtarHatasi("Mistral anahtarı geçersiz — Ayarlar'dan yeniden gir.");
                if (kod == 429 || kod >= 500)
                {
                    int bekle = 8 * (deneme + 1);
                    log($"   Mistral {model}: {(kod == 429 ? "kota" : "sunucu yoğun")} (HTTP {kod}), {bekle} sn sonra tekrar...");
                    await Task.Delay(bekle * 1000, t);
                    continue;
                }
                log($"   Mistral {model}: HTTP {kod} — {Regex.Replace(ham.Length > 200 ? ham[..200] : ham, @"\s+", " ")}");
                hatalar.Add($"{model}: HTTP {kod}");
                break;
            }
        }
        throw new HataMesaji("Mistral de okuyamadı → " + string.Join(" | ", hatalar.Count > 0 ? hatalar : new List<string> { "?" }));
    }

    // ------------------------------------------------------------------ Groq (ücretsiz, hızlı yedek)
    static readonly Regex Dusunce = new(@"<think>.*?</think>", RegexOptions.Singleline | RegexOptions.CultureInvariant);

    /// <summary>Ücretsiz Groq: dakikada 8000 jeton (istenen cevap uzunluğu dahil), dakikada 30 istek.</summary>
    internal const int GroqDakikaJeton = 7800, GroqDakikaIstek = 30;
    internal const int GroqResimJeton = 1100;
    static readonly List<(DateTime zaman, int jeton)> GroqGecmis = new();

    /// <summary>Türkçe metin için kaba jeton tahmini (≈2,5 karakter / jeton).</summary>
    internal static int JetonTahmini(string metin) => (int)Math.Ceiling((metin?.Length ?? 0) / 2.5);

    /// <summary>İstenecek cevap uzunluğu: 7700 − girdi, en az 512 (maksCikti daha küçükse o), en fazla maksCikti.</summary>
    internal static int GroqCikti(int girdi, int maksCikti) =>
        Math.Min(maksCikti, Math.Max(Math.Min(512, maksCikti), 7700 - girdi));

    /// <summary>Son 60 sn'deki isteklere göre yeni isteğin (jeton) beklemesi gereken süre.</summary>
    internal static TimeSpan GroqBekleme(IList<(DateTime zaman, int jeton)> gecmis, DateTime simdi, int jeton,
        int sinir = GroqDakikaJeton, int istekSiniri = GroqDakikaIstek)
    {
        var son = gecmis.Where(g => simdi - g.zaman < TimeSpan.FromSeconds(60)).OrderBy(g => g.zaman).ToList();
        int toplam = son.Sum(g => g.jeton);
        int adet = son.Count;
        var bekle = TimeSpan.Zero;
        // En eskiler pencereden düştükçe yer açılır
        foreach (var g in son)
        {
            if (toplam + jeton <= sinir && adet < istekSiniri) break;
            toplam -= g.jeton; adet--;
            bekle = g.zaman.AddSeconds(60) - simdi;
        }
        return bekle < TimeSpan.Zero ? TimeSpan.Zero : bekle;
    }

    static async Task GroqSiraBekle(int jeton, Action<string> log, CancellationToken t)
    {
        while (true)
        {
            TimeSpan bekle;
            lock (GroqGecmis)
            {
                var simdi = DateTime.UtcNow;
                GroqGecmis.RemoveAll(g => simdi - g.zaman >= TimeSpan.FromSeconds(60));
                bekle = GroqBekleme(GroqGecmis, simdi, Math.Min(jeton, GroqDakikaJeton));
                if (bekle <= TimeSpan.Zero) { GroqGecmis.Add((simdi, jeton)); return; }
            }
            var sn = (int)Math.Ceiling(bekle.TotalSeconds);
            log($"   Groq dakikalık sınır: {sn} sn bekleniyor...");
            await Task.Delay(bekle + TimeSpan.FromMilliseconds(250), t);
        }
    }

    /// <summary>"7.66s", "2m59.5s", "120ms", "1h2m" gibi Groq süresi → saniye.</summary>
    internal static double? GroqSure(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var duz)) return duz;
        var ms = Regex.Matches(s, @"(\d+(?:\.\d+)?)(ms|h|m|s)");
        if (ms.Count == 0) return null;
        double toplam = 0;
        foreach (Match m in ms)
        {
            var v = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            toplam += m.Groups[2].Value switch { "ms" => v / 1000, "h" => v * 3600, "m" => v * 60, _ => v };
        }
        return toplam;
    }

    /// <summary>429 cevabı günlük sınır mı (o gün beklemenin anlamı yok)?</summary>
    internal static bool GroqGunlukMu(string ham, double? retryAfterSn)
    {
        var k = (ham ?? "").ToLowerInvariant();
        return k.Contains("per day") || (ham ?? "").Contains("TPD") || (ham ?? "").Contains("RPD") || retryAfterSn > 120;
    }

    public static async Task<string> Groq(IList<string> grup, string anahtar, string istem, Action<string> log, CancellationToken t,
        bool jsonMod = false, int maksCikti = 6000, int resimBoyu = 1280)
    {
        grup = Resim.PdfleriAc(grup);
        if (grup.Count > GroqResimSiniri) throw new HataMesaji($"Groq bir istekte en fazla {GroqResimSiniri} resim alır.");
        int boy = resimBoyu;
        // Ücretsiz Groq dakikada 8000 jeton sayar; istenen cevap uzunluğu da buna dahil (yoksa HTTP 413)
        int girdi = JetonTahmini(istem) + grup.Count * GroqResimJeton + 200;
        if (girdi > 7000) throw new HataMesaji("Groq için metin çok uzun (ücretsiz sınır dakikada 8000 jeton).");
        int cikti = GroqCikti(girdi, maksCikti);
        bool dusunmeAyari = true, jsonAyari = jsonMod;
        int duzeltme = 0, bekleme = 0, yogun = 0;
        while (true)
        {
            t.ThrowIfCancellationRequested();
            var icerik = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = istem });
            foreach (var g in grup)
                icerik.Add(new JsonObject
                {
                    ["type"] = "image_url",
                    ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + Resim.DosyaHazirla(g, boy).b64 },
                });
            var govde = new JsonObject
            {
                ["model"] = GroqModel, ["temperature"] = 0.1, ["max_completion_tokens"] = cikti,
                ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = icerik }),
            };
            if (dusunmeAyari) govde["reasoning_effort"] = "none";
            if (jsonAyari) govde["response_format"] = new JsonObject { ["type"] = "json_object" };
            await GroqSiraBekle(girdi + cikti, log, t);
            int tekrar = duzeltme + bekleme + yogun;
            log($"   → Groq {GroqModel} deneniyor" + (tekrar > 0 ? $" (tekrar {tekrar})" : "") + "...");
            var sw = Stopwatch.StartNew();
            int kod; string ham; HttpResponseMessage c;
            using (var nabiz = new Nabiz(log, (n, sn) => $"   … Groq çalışıyor ({sn} sn)"))
            {
                try
                {
                    using var istek = new HttpRequestMessage(HttpMethod.Post, "https://api.groq.com/openai/v1/chat/completions")
                    { Content = new StringContent(govde.ToJsonString(), Encoding.UTF8, "application/json") };
                    istek.Headers.Authorization = new("Bearer", anahtar.Trim());
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(t);
                    cts.CancelAfter(TimeSpan.FromSeconds(150));
                    c = await Http.SendAsync(istek, cts.Token);
                    kod = (int)c.StatusCode;
                    ham = await c.Content.ReadAsStringAsync(cts.Token);
                }
                catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !t.IsCancellationRequested))
                {
                    throw new HataMesaji($"Groq'a ulaşılamadı ({e.GetType().Name})");
                }
            }
            using (c)
            {
                if (kod == 200)
                {
                    var metin = JsonNode.Parse(ham)?["choices"]?[0]?["message"]?["content"]?.GetValue<string>() ?? "";
                    metin = Dusunce.Replace(metin, "").Trim();
                    if (metin.Length == 0) throw new HataMesaji("Groq boş cevap verdi");
                    log($"   ✓ Groq cevap verdi ({(int)sw.Elapsed.TotalSeconds} sn).");
                    return metin;
                }
                var hamK = ham.ToLowerInvariant();
                if (kod is 401 or 403) throw new AnahtarHatasi("Groq anahtarı geçersiz — Ayarlar'dan yeniden gir.");
                if (kod is 400 or 413)
                {
                    if (++duzeltme > 5) throw new HataMesaji($"Groq isteği kabul etmedi (HTTP {kod})");
                    if (kod == 400 && dusunmeAyari && hamK.Contains("reasoning")) { dusunmeAyari = false; continue; }
                    if (kod == 400 && jsonAyari && (hamK.Contains("json") || hamK.Contains("response_format"))) { jsonAyari = false; continue; }
                    if (kod == 413 || hamK.Contains("too large") || hamK.Contains("size"))
                    {
                        if (cikti > 1024) { cikti = cikti * 2 / 3; continue; }
                        if (boy > 700) { boy = boy * 2 / 3; continue; }
                        throw new HataMesaji("Groq: istek ücretsiz sınır için çok büyük");
                    }
                }
                if (kod == 429)
                {
                    double? ra = c.Headers.RetryAfter?.Delta?.TotalSeconds;
                    if (ra == null && c.Headers.TryGetValues("retry-after", out var rav)) ra = GroqSure(rav.FirstOrDefault());
                    if (GroqGunlukMu(ham, ra)) throw new HataMesaji("Groq günlük ücretsiz sınırı doldu");
                    if (++bekleme > 4) throw new HataMesaji("Groq dakikalık sınırı aşılamadı (HTTP 429)");
                    double? reset = c.Headers.TryGetValues("x-ratelimit-reset-tokens", out var rt) ? GroqSure(rt.FirstOrDefault()) : null;
                    var bekle = (int)Math.Ceiling(Math.Min(ra ?? reset ?? 30, 120)) + 1;
                    log($"   Groq dakikalık sınır: {bekle} sn bekleniyor...");
                    await Task.Delay(bekle * 1000, t);
                    continue;
                }
                if (kod >= 500)
                {
                    if (++yogun > 2) throw new HataMesaji($"Groq yoğun (HTTP {kod})");
                    var bekle = 6 * yogun;
                    log($"   Groq yoğun (HTTP {kod}), {bekle} sn bekleniyor...");
                    await Task.Delay(bekle * 1000, t);
                    continue;
                }
                throw new HataMesaji($"Groq HTTP {kod}: {Regex.Replace(ham.Length > 200 ? ham[..200] : ham, @"\s+", " ")}");
            }
        }
    }

    // ------------------------------------------------------------------ NVIDIA (build.nvidia.com, ücretsiz yedek)
    // OpenAI uyumlu uç: ücretsiz "nvapi-..." anahtarı, dakikada ~40 istek. Modeller sırayla denenir (biri kapanırsa sonraki):
    // değiştirmek için yalnızca bu listeler düzenlenir. Kaynak: build.nvidia.com model sayfaları / docs.api.nvidia.com.
    public const string NvidiaUrl = "https://integrate.api.nvidia.com/v1/chat/completions";
    /// <summary>Resim okuyabilen (görsel) modeller: menü / broşür okuma ve resim kontrolü.</summary>
    public static readonly string[] NvidiaGorselModeller = { "meta/llama-3.2-90b-vision-instruct", "meta/llama-3.2-11b-vision-instruct" };
    /// <summary>Yalnızca metin: arama terimleri ve düz liste düzenleme.</summary>
    public static readonly string[] NvidiaMetinModeller = { "meta/llama-3.3-70b-instruct", "meta/llama-3.2-90b-vision-instruct" };
    /// <summary>NVIDIA barındırılan uçları istek içindeki base64 resmi ≈180 000 karakterle sınırlar (daha büyüğü için ayrı yükleme API'si).</summary>
    internal const int NvidiaB64Siniri = 180_000;
    /// <summary>Llama 3.2 Vision bir istekte tek resim alır: çok sayfalı menü sayfa sayfa okunur, resim kontrolünde adaylar kolaja dizilir.</summary>
    internal const int NvidiaResimSiniri = 1;
    internal const int NvidiaMaksCikti = 8192;

    /// <summary>OpenAI biçiminde istek gövdesi. Resimler data URL olarak (data:image/jpeg;base64,...) eklenir.</summary>
    internal static JsonObject NvidiaGovde(string model, string istem, IList<string> resimB64, bool jsonMod, int maksCikti = 4096)
    {
        JsonNode icerik;
        if (resimB64 == null || resimB64.Count == 0) icerik = istem;
        else
        {
            var a = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = istem });
            foreach (var b in resimB64)
                a.Add(new JsonObject { ["type"] = "image_url", ["image_url"] = new JsonObject { ["url"] = "data:image/jpeg;base64," + b } });
            icerik = a;
        }
        var g = new JsonObject
        {
            ["model"] = model, ["temperature"] = 0.1, ["top_p"] = 0.7, ["max_tokens"] = Math.Min(maksCikti, NvidiaMaksCikti), ["stream"] = false,
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = icerik }),
        };
        if (jsonMod) g["response_format"] = new JsonObject { ["type"] = "json_object" };
        return g;
    }

    /// <summary>Cevaptan metni çıkarır (içerik dizi de olabilir; &lt;think&gt; blokları atılır).</summary>
    internal static string NvidiaCevapCoz(string ham)
    {
        JsonNode d;
        try { d = JsonNode.Parse(ham); } catch (JsonException) { throw new HataMesaji("NVIDIA cevabı okunamadı"); }
        var ct = d?["choices"] is JsonArray ch && ch.Count > 0 ? ch[0]?["message"]?["content"] : null;
        string metin = ct switch
        {
            JsonValue v when v.GetValueKind() == JsonValueKind.String => v.GetValue<string>(),
            JsonArray a => string.Concat(a.Select(x => x?["text"]?.GetValue<string>() ?? "")),
            _ => "",
        };
        return Dusunce.Replace(metin, "").Trim();
    }

    /// <summary>Retry-After başlığı (saniye ya da tarih) → saniye; yoksa null.</summary>
    internal static double? NvidiaBekleme(HttpResponseMessage c)
    {
        var ra = c.Headers.RetryAfter;
        if (ra?.Delta is TimeSpan d) return d.TotalSeconds;
        if (ra?.Date is DateTimeOffset t) return Math.Max(0, (t - DateTimeOffset.UtcNow).TotalSeconds);
        if (c.Headers.TryGetValues("retry-after", out var v)) return GroqSure(v.FirstOrDefault());
        return null;
    }

    /// <summary>Test için değiştirilebilir HTTP gönderici (varsayılan: ortak HttpClient).</summary>
    internal static Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> NvidiaGonder = (i, t) => Http.SendAsync(i, t);

    public static async Task<string> Nvidia(IList<string> grup, string anahtar, string istem, Action<string> log, CancellationToken t,
        bool jsonMod = false, int maksCikti = 4096, int resimBoyu = 1280)
    {
        grup = Resim.PdfleriAc(grup);
        if (grup.Count > NvidiaResimSiniri) throw new HataMesaji($"NVIDIA bir istekte en fazla {NvidiaResimSiniri} resim alır.");
        var resimler = grup.Select(g => Resim.SinirliJpegB64(g, resimBoyu, NvidiaB64Siniri)).ToList();
        var modeller = resimler.Count > 0 ? NvidiaGorselModeller : NvidiaMetinModeller;
        var hatalar = new List<string>();
        foreach (var model in modeller)
        {
            bool json = jsonMod;
            int bekleme = 0, yogun = 0, duzeltme = 0;
            while (true)
            {
                t.ThrowIfCancellationRequested();
                var govde = NvidiaGovde(model, istem, resimler, json, maksCikti);
                int tekrar = bekleme + yogun + duzeltme;
                log($"   → NVIDIA {model} deneniyor" + (tekrar > 0 ? $" (tekrar {tekrar})" : "") + "...");
                var sw = Stopwatch.StartNew();
                int kod; string ham; double? ra;
                using (var nabiz = new Nabiz(log, (n, sn) => $"   … NVIDIA {model} çalışıyor ({sn} sn)"))
                {
                    try
                    {
                        using var istek = new HttpRequestMessage(HttpMethod.Post, NvidiaUrl)
                        { Content = new StringContent(govde.ToJsonString(), Encoding.UTF8, "application/json") };
                        istek.Headers.Authorization = new("Bearer", anahtar.Trim());
                        istek.Headers.Accept.ParseAdd("application/json");
                        using var cts = CancellationTokenSource.CreateLinkedTokenSource(t);
                        cts.CancelAfter(TimeSpan.FromSeconds(180));
                        using var c = await NvidiaGonder(istek, cts.Token);
                        kod = (int)c.StatusCode;
                        ham = await c.Content.ReadAsStringAsync(cts.Token);
                        ra = NvidiaBekleme(c);
                    }
                    catch (Exception e) when (e is HttpRequestException || (e is OperationCanceledException && !t.IsCancellationRequested))
                    {
                        log($"   NVIDIA {model}: bağlantı/zaman aşımı ({e.GetType().Name}).");
                        hatalar.Add($"{model}: bağlantı");
                        break;
                    }
                }
                if (kod == 200)
                {
                    var metin = NvidiaCevapCoz(ham);
                    if (metin.Length > 0) { log($"   ✓ NVIDIA {model} cevap verdi ({(int)sw.Elapsed.TotalSeconds} sn)."); return metin; }
                    hatalar.Add($"{model}: boş");
                    break;
                }
                var hamK = (ham ?? "").ToLowerInvariant();
                if (kod is 401 or 403) throw new AnahtarHatasi("NVIDIA anahtarı geçersiz — Ayarlar'dan yeniden gir (build.nvidia.com → ücretsiz anahtar).");
                if (kod == 400 && json && (hamK.Contains("response_format") || hamK.Contains("json")) && ++duzeltme <= 1) { json = false; continue; }
                if (kod == 429)
                {
                    if (++bekleme > 3) { hatalar.Add($"{model}: kota"); log($"   NVIDIA {model}: dakikalık sınır aşılamadı, sonraki modele geçiliyor."); break; }
                    var bekle = (int)Math.Ceiling(Math.Min(ra ?? 15 * bekleme, 90)) + 1;
                    log($"   NVIDIA dakikalık sınır (HTTP 429): {bekle} sn bekleniyor...");
                    await Task.Delay(bekle * 1000, t);
                    continue;
                }
                if (kod >= 500)
                {
                    if (++yogun > 2) { hatalar.Add($"{model}: yoğun"); break; }
                    log($"   NVIDIA {model} yoğun (HTTP {kod}), {6 * yogun} sn bekleniyor...");
                    await Task.Delay(6000 * yogun, t);
                    continue;
                }
                // 404 (model kapandı), 400 / 413 / 422 (istek bu modele uymadı): sonraki model
                log($"   NVIDIA {model}: HTTP {kod} — {Regex.Replace(ham.Length > 200 ? ham[..200] : ham, @"\s+", " ")}");
                hatalar.Add($"{model}: HTTP {kod}");
                break;
            }
        }
        throw new HataMesaji("NVIDIA okuyamadı → " + string.Join(" | ", hatalar.Count > 0 ? hatalar : new List<string> { "?" }));
    }

    /// <summary>Birden çok sayfayı NVIDIA ile tek tek okur (model bir istekte tek resim alır).</summary>
    static async Task<string> NvidiaSayfaSayfa(IList<string> grup, string anahtar, string istem, Action<string> log, CancellationToken t)
    {
        var sayfalar = Resim.PdfleriAc(grup);
        if (sayfalar.Count <= 1) return await Nvidia(sayfalar, anahtar, istem, log, t);
        var parca = new List<string>();
        foreach (var sayfa in sayfalar) parca.Add((await Nvidia(new[] { sayfa }, anahtar, istem, log, t)).Trim());
        return string.Join("\n\n", parca);
    }

    // ------------------------------------------------------------------ Ollama (yerel)
    public static async Task<string> Ollama(IList<string> grup, string model, string istem, CancellationToken t)
    {
        var resimler = new JsonArray();
        foreach (var g in Resim.PdfleriAc(grup))
        {
            resimler.Add(Resim.DosyaHazirla(g).b64);
        }
        var govde = new JsonObject
        {
            ["model"] = string.IsNullOrWhiteSpace(model) ? OllamaModel : model, ["stream"] = false,
            ["options"] = new JsonObject { ["temperature"] = 0.1, ["num_ctx"] = 8192 },
            ["messages"] = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = istem, ["images"] = resimler }),
        };
        HttpResponseMessage c;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(t);
        cts.CancelAfter(TimeSpan.FromSeconds(900));
        try { c = await OllamaHttp.PostAsync(OllamaUrl + "/api/chat", new StringContent(govde.ToJsonString(), Encoding.UTF8, "application/json"), cts.Token); }
        catch (HttpRequestException) { throw new HataMesaji("Ollama çalışmıyor. ollama.com'dan kur, sonra: ollama pull " + OllamaModel); }
        using (c)
        {
            var js = await c.Content.ReadAsStringAsync(t);
            if (!c.IsSuccessStatusCode) throw new HataMesaji("Ollama hatası: " + (js.Length > 300 ? js[..300] : js));
            return JsonNode.Parse(js)?["message"]?["content"]?.GetValue<string>() ?? "";
        }
    }

    // ------------------------------------------------------------------ üst seviye
    public sealed record Saglayici(string Ad, string GeminiAnahtar, string Model, string MistralAnahtar, string GroqAnahtar = "", string NvidiaAnahtar = "")
    {
        /// <summary>Ollama dışında, anahtarı girilmiş bir bulut sağlayıcısı var mı?</summary>
        public bool AnahtarVar => !string.IsNullOrWhiteSpace(GeminiAnahtar) || !string.IsNullOrWhiteSpace(GroqAnahtar) ||
                                  !string.IsNullOrWhiteSpace(NvidiaAnahtar) || !string.IsNullOrWhiteSpace(MistralAnahtar);
    }

    /// <summary>
    /// Sırayla: Gemini Flash → Gemma (aynı Gemini anahtarı, <see cref="GeminiModelleri"/>) → Groq → NVIDIA → Mistral.
    /// Anahtarı girilmemiş sağlayıcı atlanır; biri olmazsa sonrakine geçilir.
    /// </summary>
    internal static List<(string ad, Func<Task<T>> f)> ZincirAdimlari<T>(Saglayici s,
        Func<Task<T>> gemini, Func<Task<T>> groq, Func<Task<T>> nvidia, Func<Task<T>> mistral)
    {
        var adimlar = new List<(string ad, Func<Task<T>> f)>();
        if (!string.IsNullOrWhiteSpace(s.GeminiAnahtar)) adimlar.Add(("Gemini", gemini));
        if (!string.IsNullOrWhiteSpace(s.GroqAnahtar)) adimlar.Add(("Groq", groq));
        if (!string.IsNullOrWhiteSpace(s.NvidiaAnahtar)) adimlar.Add(("NVIDIA", nvidia));
        if (!string.IsNullOrWhiteSpace(s.MistralAnahtar)) adimlar.Add(("Mistral", mistral));
        return adimlar;
    }

    internal static async Task<T> Zincir<T>(Saglayici s, Action<string> log, CancellationToken t,
        Func<Task<T>> gemini, Func<Task<T>> groq, Func<Task<T>> nvidia, Func<Task<T>> mistral)
    {
        var adimlar = ZincirAdimlari(s, gemini, groq, nvidia, mistral);
        if (adimlar.Count == 0) throw new AnahtarHatasi("Yapay zekâ anahtarı yok — Ayarlar'dan ücretsiz Gemini (ya da Groq / NVIDIA) anahtarını gir.");
        var hatalar = new List<string>();
        AnahtarHatasi anahtarHatasi = null;
        bool ucretsizKapali = false;
        static string Kisa(string h, int n) => h == UcretsizKapaliMesaj || h.Length <= n ? h : h[..n];
        for (int i = 0; i < adimlar.Count; i++)
        {
            var (ad, f) = adimlar[i];
            if (i > 0) log($"   Yedek: {ad} ile okunuyor...");
            try { return await f(); }
            catch (OperationCanceledException) when (t.IsCancellationRequested) { throw; }
            catch (AnahtarHatasi e) { anahtarHatasi = e; hatalar.Add(e.Message); log("   " + e.Message); }
            catch (HataMesaji e)
            {
                if (e.Message == UcretsizKapaliMesaj) ucretsizKapali = true;
                hatalar.Add(e.Message);
                log($"   {ad} okuyamadı ({Kisa(e.Message, 160)}).");
            }
            catch (Exception e) when (!t.IsCancellationRequested)
            {
                hatalar.Add($"{ad}: {e.GetType().Name}");
                log($"   {ad} okuyamadı ({e.GetType().Name}: {e.Message}).");
            }
        }
        if (anahtarHatasi != null && hatalar.Count == 1) throw anahtarHatasi;
        // Tek sağlayıcı ücretsiz kullanımı kapalı Gemini anahtarıysa: ayarlar açılsın, yeni anahtar girilsin
        if (ucretsizKapali && adimlar.Count == 1) throw new AnahtarHatasi(UcretsizKapaliMesaj);
        throw new HataMesaji("Yapay zekâ okuyamadı: " + string.Join(" | ", hatalar.Select(h => Kisa(h, 120))));
    }

    static async Task<string> Sor(IList<string> grup, Saglayici s, string istem, Action<string> log, CancellationToken t)
    {
        if (s.Ad == "ollama") return await Ollama(grup, s.Model, istem, t);
        return await Zincir(s, log, t,
            () => Gemini(grup, s.GeminiAnahtar, s.Model, istem, log, t),
            async () =>
            {
                var sayfalar = Resim.PdfleriAc(grup);
                if (sayfalar.Count <= 1) return await Groq(sayfalar, s.GroqAnahtar, istem, log, t);
                var parca = new List<string>();
                foreach (var sayfa in sayfalar)
                    parca.Add((await Groq(new[] { sayfa }, s.GroqAnahtar, istem, log, t)).Trim());
                return string.Join("\n\n", parca);
            },
            () => NvidiaSayfaSayfa(grup, s.NvidiaAnahtar, istem, log, t),
            () => Mistral(grup, s.MistralAnahtar, istem, log, t));
    }

    public static async Task<string> MenuyuOku(IList<string> dosyalar, Saglayici s, Action<string> log, CancellationToken t,
        Action<int, int> ilerleme = null)
    {
        var sonuc = new List<string>();
        for (int i = 0; i < dosyalar.Count; i++)
        {
            ilerleme?.Invoke(i, dosyalar.Count);
            log($"Menü okunuyor ({i + 1}/{dosyalar.Count}): {Path.GetFileName(dosyalar[i])}");
            sonuc.Add((await Sor(new[] { dosyalar[i] }, s, MenuPrompt, log, t)).Trim());
        }
        return string.Join("\n\n", sonuc);
    }

    public static async Task<string> ListeyiDuzenle(string metin, Saglayici s, Action<string> log, CancellationToken t)
    {
        log("Liste düz yazılmış, kategorilere ayrılıyor...");
        return (await Sor(Array.Empty<string>(), s, ListePrompt + metin.Trim(), log, t)).Trim();
    }

    // ------------------------------------------------------------------ arama terimleri
    const string AramaPrompt = """
Aşağıda bir işletmenin (restoran, kafe, market, nalbur, mağaza…) ürünleri numaralı olarak var (kategori yolu → ürün adı).
Her ürün için internette o ürünün DOĞRU fotoğrafını bulduracak 2-6 kelimelik Türkçe görsel arama cümlesi yaz.

Kurallar:
- Ürün adı uydurma ya da İngilizce bir isim olabilir ("Hot Chick", "Munchy Chips", "Truffle Mayo"). Kategoriye bakıp ürünün
  NE OLDUĞUNU yaz: "acılı tavuk burger", "baharatlı patates kızartması", "trüflü mayonez sos".
- Her aramada yemeğin/ürünün türü mutlaka geçsin (burger, patates kızartması, sos, dürüm, içecek, tatlı...). İnsan, yer,
  film, futbolcu, giysi ile karışabilecek kelimeleri tek başına bırakma ("mayo" yerine "mayonez").
- Bilinen markalı ürünlerde markayı koru ("coca cola kutu", "ülker çikolatalı gofret", "efes pilsen şişe").
- Yiyecek değilse (hırdavat, elektrik, inşaat malzemesi…) ürünün ne olduğunu açıkça yaz ki ürün fotoğrafı gelsin:
  "Sunta vidası (YHB, RYSB)" → "sunta vidası yıldız başlı", "kelebek somun" → "kelebek somun metal",
  "Kontrol kalemi (neon/dijital)" → "elektrikçi kontrol kalemi tornavida".

SADECE şu JSON'u döndür: {"aramalar":[{"no":1,"arama":"..."}]}

Ürünler:
""";

    public static async Task<Dictionary<int, string>> AramaTerimleri(IList<(string kategori, string ad)> urunler, Saglayici s,
        Action<string> log, CancellationToken t)
    {
        var istem = AramaPrompt + string.Join("\n", urunler.Select((u, i) => $"{i + 1}. {u.kategori} → {u.ad}"));
        Dictionary<int, string> Coz(string cevap)
        {
            var d = new Dictionary<int, string>();
            if (JsonCoz(cevap)?["aramalar"] is JsonArray a)
                foreach (var x in a)
                    if (x is JsonObject o && PyInt(o["no"]) is int no && o["arama"] is JsonValue v && v.GetValueKind() == JsonValueKind.String)
                        d[no] = v.GetValue<string>();
            if (d.Count == 0) throw new HataMesaji("arama terimi gelmedi");
            return d;
        }
        var bos = Array.Empty<string>();
        return await Zincir(s, log, t,
            async () => Coz(await Gemini(bos, s.GeminiAnahtar, s.Model, istem, log, t, jsonMod: true)),
            async () => Coz(await Groq(bos, s.GroqAnahtar, istem, log, t, jsonMod: true)),
            async () => Coz(await Nvidia(bos, s.NvidiaAnahtar, istem, log, t, jsonMod: true)),
            async () => Coz(await Mistral(bos, s.MistralAnahtar, istem, log, t, jsonMod: true)));
    }

    // ------------------------------------------------------------------ resim kontrolü
    /// <summary>Aday resimlerden ürünü gösterenin numarası (1..n); hiçbiri değilse 0; kontrol yapılamazsa -1.</summary>
    public static async Task<int> ResimSec(IList<string> dosyalar, string ad, string arama, string kategori, Saglayici s, CancellationToken t,
        bool yemek = true)
    {
        if (s.Ad == "ollama" || dosyalar.Count == 0) return -1;
        var istem = (yemek ? "Bir restoran menüsüne" : "Bir mağazanın satış programına") + $" ürün fotoğrafı seçiyorum. Ürün adı: \"{ad}\". Kategori: {kategori}. " +
                    (Metin.Norm(arama) != Metin.Norm(ad) ? $"Ürün şu: {arama}. " : "") +
                    $"Sana {dosyalar.Count} aday resim verdim (sırayla 1-{dosyalar.Count}). " +
                    (yemek
                        ? "Bu ürünü (yemeği, içeceği ya da paketli ürünü) en iyi gösteren resmin numarasını seç. İnsan, manzara, eşya, alet, logo, yazı ağırlıklı ya da BAŞKA bir yemeği gösteren resimleri seçme."
                        : "Bu ürünü en iyi gösteren (tercihen düz zeminde ürün fotoğrafı) resmin numarasını seç. İnsan, manzara, logo, yazı ağırlıklı ya da BAŞKA bir ürünü gösteren resimleri seçme.") +
                    " Hiçbiri uygun değilse 0 yaz.\nSADECE şu JSON'u döndür: {\"secim\": numara}";
        int Coz(string cevap)
        {
            var n = PyInt(JsonCoz(cevap)?["secim"]);
            if (n == null || n < 0 || n > dosyalar.Count) throw new HataMesaji("geçersiz seçim");
            return n.Value;
        }
        Action<string> sessiz = _ => { };
        var sira = new List<Func<Task<int>>>();
        if (!string.IsNullOrWhiteSpace(s.GroqAnahtar)) sira.Add(async () => Coz(await Groq(dosyalar, s.GroqAnahtar, istem, sessiz, t, jsonMod: true, maksCikti: 200, resimBoyu: 512)));
        if (!string.IsNullOrWhiteSpace(s.GeminiAnahtar)) sira.Add(async () => Coz(await Gemini(dosyalar, s.GeminiAnahtar, s.Model, istem, sessiz, t, jsonMod: true, resimBoyu: 512)));
        if (!string.IsNullOrWhiteSpace(s.NvidiaAnahtar)) sira.Add(async () => Coz(await NvidiaKolajla(dosyalar, s.NvidiaAnahtar, istem, sessiz, t)));
        if (!string.IsNullOrWhiteSpace(s.MistralAnahtar)) sira.Add(async () => Coz(await Mistral(dosyalar, s.MistralAnahtar, istem, sessiz, t, jsonMod: true, resimBoyu: 512)));
        foreach (var f in sira)
        {
            try { return await f(); }
            catch (OperationCanceledException) when (t.IsCancellationRequested) { throw; }
            catch (Exception) { }
        }
        return -1;
    }

    /// <summary>NVIDIA tek resim alır: adaylar numaralı tek kolaja dizilip öyle sorulur.</summary>
    static async Task<string> NvidiaKolajla(IList<string> dosyalar, string anahtar, string istem, Action<string> log, CancellationToken t)
    {
        if (dosyalar.Count <= 1) return await Nvidia(dosyalar, anahtar, istem, log, t, jsonMod: true, maksCikti: 200, resimBoyu: 512);
        var yol = Path.Combine(Path.GetTempPath(), $"urun_kolaj_{Guid.NewGuid():N}.jpg");
        try
        {
            using (var k = Resim.Kolaj(dosyalar)) File.WriteAllBytes(yol, Resim.Jpeg(k, 85));
            var ist = istem + $"\n(Aday resimler TEK resimde numaralı kareler olarak dizili: kırmızı etiketteki numara 1-{dosyalar.Count}.)";
            return await Nvidia(new[] { yol }, anahtar, ist, log, t, jsonMod: true, maksCikti: 200, resimBoyu: 1024);
        }
        finally { try { File.Delete(yol); } catch { } }
    }

    // ------------------------------------------------------------------ broşür (JSON)
    public static JsonNode JsonCoz(string metin)
    {
        var t = Regex.Replace(Py.Strip(metin ?? ""), @"^```(?:json)?\s*|\s*```\z", "");
        try { return JsonNode.Parse(t); } catch (JsonException) { }
        var m = Regex.Match(t, @"\{.*\}", RegexOptions.Singleline);
        if (!m.Success) throw new HataMesaji("Menü okunamadı: geçerli veri gelmedi.");
        t = Regex.Replace(m.Value, @",\s*([}\]])", "$1");
        try { return JsonNode.Parse(t); }
        catch (JsonException) { throw new HataMesaji("Menü okunamadı: yapay zekânın cevabı bozuk geldi, tekrar dene."); }
    }

    /// <summary>JSON sayısı; metinden okunmuş da olsa kodda yazılmış (int) da olsa.</summary>
    static double Sayisal(JsonValue v) => v.TryGetValue<double>(out var d) ? d : double.Parse(v.ToJsonString(), Py.CI);

    // Python truthiness / str() taklidi
    static bool Dolu(JsonNode n) => n switch
    {
        null => false,
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        JsonValue v => v.GetValueKind() switch
        {
            JsonValueKind.String => v.GetValue<string>().Length > 0,
            JsonValueKind.Number => Sayisal(v) != 0,
            JsonValueKind.True => true,
            _ => false,
        },
        _ => false,
    };

    static bool TamSayiMi(JsonValue v) { var s = v.ToJsonString(); return !s.Contains('.') && !s.Contains('e') && !s.Contains('E'); }

    public static string PyStr(JsonNode n)
    {
        switch (n)
        {
            case null: return "None";
            case JsonValue v:
                switch (v.GetValueKind())
                {
                    case JsonValueKind.String: return v.GetValue<string>();
                    case JsonValueKind.True: return "True";
                    case JsonValueKind.False: return "False";
                    case JsonValueKind.Number:
                        return TamSayiMi(v) ? v.ToJsonString() : Py.FloatRepr(Sayisal(v));
                }
                return v.ToJsonString();
            default: return n.ToJsonString();
        }
    }

    static string Str(JsonNode n, string varsayilan) => Dolu(n) ? PyStr(n) : varsayilan;

    static double? F(JsonNode v)
    {
        if (v is JsonValue jv)
        {
            var k = jv.GetValueKind();
            if (k == JsonValueKind.Number) { var d = Sayisal(jv); return d > 0 ? d : null; }
            if (k is JsonValueKind.True) return 1.0;
            if (k is JsonValueKind.False) return null;
            if (k == JsonValueKind.String && jv.GetValue<string>() == "") return null;
        }
        if (v == null) return null;
        return Metin.FiyatCoz(PyStr(v));
    }

    static int? PyInt(JsonNode n)
    {
        if (n is not JsonValue v) return null;
        switch (v.GetValueKind())
        {
            case JsonValueKind.Number: return (int)Math.Truncate(Sayisal(v));
            case JsonValueKind.True: return 1;
            case JsonValueKind.False: return 0;
            case JsonValueKind.String:
                var s = Py.Strip(v.GetValue<string>());
                return Regex.IsMatch(s, @"^[+-]?\d+$") ? int.Parse(s, Py.CI) : null;
        }
        return null;
    }

    static double? PyFloat(JsonNode n)
    {
        if (n is not JsonValue v) return null;
        switch (v.GetValueKind())
        {
            case JsonValueKind.Number: return Sayisal(v);
            case JsonValueKind.True: return 1;
            case JsonValueKind.False: return 0;
            case JsonValueKind.String:
                return double.TryParse(Py.Strip(v.GetValue<string>()), System.Globalization.NumberStyles.Float, Py.CI, out var d) ? d : null;
        }
        return null;
    }

    // Yapay zekânın cevabındaki satır sonu, satır satır okunan listeye yeni ürün / başlık eklemesin
    static readonly Regex SatirSonu = new(@"[\r\n\v\f\x1c-\x1e\x85\u2028\u2029]+", RegexOptions.CultureInvariant);
    static string TekSatir(string s) => SatirSonu.Replace(s, " ");

    public sealed record Brosur(string Metin, Dictionary<string, Arama.Kirpma> Kirpmalar, List<string> Farklar);

    /// <summary>JSON → liste metni + broşürden kesilecek resimler + farklar</summary>
    public static Brosur BrosurJsonMetne(JsonNode veri, IList<string> dosyalar)
    {
        var sira = new List<(string, string, string)>();
        var gruplar = new Dictionary<(string, string, string), List<string>>();
        var kirp = new Dictionary<string, Arama.Kirpma>();
        var vo = veri as JsonObject;
        foreach (var u in (Dolu(vo?["urunler"]) ? vo["urunler"] as JsonArray : null) ?? new JsonArray())
        {
            if (u is not JsonObject uo) continue;
            var ad = Metin.GuvenliAd(Py.Strip(Str(uo["ad"], "")));
            if (ad.Length == 0) continue;
            var kat = Metin.GuvenliAd(Str(uo["kategori"], "Genel")); if (kat.Length == 0) kat = "Genel";
            var pisme = Metin.GuvenliAd(Str(uo["pisme"], "Hazır")); if (pisme.Length == 0) pisme = "Hazır";
            var tip = Metin.Norm(Str(uo["tip"], "")).Contains("men") ? "Menü" : "Sadece Yemek";
            var anahtar = (kat, pisme, tip);
            if (!gruplar.ContainsKey(anahtar)) { gruplar[anahtar] = new(); sira.Add(anahtar); }
            var fiyat = F(uo["fiyat"]);
            var pors = new List<Porsiyon>();
            if (Dolu(uo["porsiyonlar"]) && uo["porsiyonlar"] is JsonArray pa)
                foreach (var p in pa)
                    if (p is JsonObject po && Dolu(po["ad"]))
                    {
                        var e = Metin.PorsiyonEtiketi(Str(po["ad"], ""));
                        if (e.Length > 0) pors.Add(new Porsiyon(e, F(po["fiyat"])));
                    }
            var satir = ad + " | " + TekSatir(Str(uo["arama"], ad).Replace("|", " "));
            bool fv = fiyat.HasValue && fiyat.Value != 0;
            if (fv || pors.Count > 0) satir += " | " + (fv ? Py.G(fiyat.Value) : "");
            if (pors.Count > 0) satir += " | " + Metin.PorsiyonlariYaz(pors);
            gruplar[anahtar].Add(satir);
            if (uo["resim"] is JsonObject r && r["kutu"] is JsonArray kutuJ && kutuJ.Count == 4)
            {
                var sayfa = Dolu(r["sayfa"]) ? PyInt(r["sayfa"]) : 1;
                var kutu = kutuJ.Select(PyFloat).ToList();
                if (sayfa.HasValue && kutu.All(x => x.HasValue) && sayfa >= 1 && sayfa <= dosyalar.Count)
                    kirp[Metin.Norm(ad)] = new Arama.Kirpma(dosyalar[sayfa.Value - 1], kutu.Select(x => x.Value).ToArray());
            }
        }
        var cikti = new List<string>();
        (string, string) onceki = (null, null);
        foreach (var (kat, pisme, tip) in sira)
        {
            if (onceki.Item1 != kat)
            {
                if (cikti.Count > 0) cikti.Add("");
                cikti.Add("# " + kat);
                onceki = (kat, null);
            }
            if (onceki.Item2 != pisme) { cikti.Add("## " + pisme); onceki = (kat, pisme); }
            cikti.Add("### " + tip);
            cikti.AddRange(gruplar[(kat, pisme, tip)]);
        }
        List<string> Dizi(string k) => (Dolu(vo?[k]) && vo[k] is JsonArray a ? a : new JsonArray())
            .Select(x => TekSatir(PyStr(x))).Where(x => Py.Strip(x).Length > 0).ToList();
        var odeme = Dizi("odeme");
        if (odeme.Count > 0) { cikti.Add(""); cikti.Add("ÖDEME: " + string.Join(", ", odeme)); }
        return new Brosur(string.Join("\n", cikti), kirp, Dizi("farklar"));
    }

    internal const int GroqListeSiniri = 3000;

    /// <summary>Listeyi satır sınırında en fazla n karaktere kısaltır.</summary>
    internal static string ListeKisalt(string liste, int n)
    {
        liste ??= "";
        if (liste.Length <= n) return liste;
        var k = liste[..n];
        var i = k.LastIndexOf('\n');
        return (i > n / 2 ? k[..i] : k).TrimEnd();
    }

    /// <summary>Sayfa sayfa gelen broşür JSON'larını birleştirir: aynı kategori|tip|ad tek ürün (boş fiyat/porsiyon
    /// sonrakinden doldurulur), ödeme yöntemleri tekrarsız; resim kutuları <paramref name="resimKoru"/> değilse atılır.</summary>
    internal static JsonObject BrosurBirlestir(IEnumerable<JsonNode> sayfalar, bool farklarKoru = false, bool resimKoru = false)
    {
        var urunler = new JsonArray();
        var odeme = new JsonArray();
        var farklar = new JsonArray();
        var gorulen = new Dictionary<string, JsonObject>();
        var odemeGorulen = new HashSet<string>();
        static string Yazi(JsonNode n) => n is JsonValue v && v.GetValueKind() == JsonValueKind.String ? v.GetValue<string>() : "";
        foreach (var sayfa in sayfalar)
        {
            if (sayfa is not JsonObject v) continue;
            if (v["urunler"] is JsonArray us)
                foreach (var u in us)
                {
                    if (u is not JsonObject uo) continue;
                    var ad = Metin.Norm(Yazi(uo["ad"]));
                    if (ad.Length == 0) continue;
                    var anahtar = Metin.Norm(Yazi(uo["kategori"])) + "|" + Metin.Norm(Yazi(uo["tip"])) + "|" + ad;
                    if (gorulen.TryGetValue(anahtar, out var eski))
                    {
                        if (!Dolu(eski["fiyat"]) && Dolu(uo["fiyat"])) eski["fiyat"] = uo["fiyat"].DeepClone();
                        if (!Dolu(eski["porsiyonlar"]) && Dolu(uo["porsiyonlar"])) eski["porsiyonlar"] = uo["porsiyonlar"].DeepClone();
                        if (resimKoru && !Dolu(eski["resim"]) && Dolu(uo["resim"])) eski["resim"] = uo["resim"].DeepClone();
                        continue;
                    }
                    var yeni = (JsonObject)uo.DeepClone();
                    if (!resimKoru) yeni["resim"] = null;
                    gorulen[anahtar] = yeni;
                    urunler.Add(yeni);
                }
            if (v["odeme"] is JsonArray od)
                foreach (var x in od)
                {
                    var y = x == null ? "" : Py.Strip(PyStr(x));
                    if (y.Length > 0 && odemeGorulen.Add(Metin.Norm(y))) odeme.Add(y);
                }
            if (farklarKoru && v["farklar"] is JsonArray fk)
                foreach (var x in fk) if (x != null) farklar.Add(x.DeepClone());
        }
        return new JsonObject { ["urunler"] = urunler, ["odeme"] = odeme, ["farklar"] = farklar };
    }

    /// <summary>Bir istekte okunan resim sayısı; daha çok sayfalı menü bu boyda gruplarla okunup birleştirilir.</summary>
    internal const int GrupBoyu = 6;
    const int AzamiPdfSayfasi = 24;

    /// <summary>Gruptaki sayfa numaralarını (1…) bütün dosyalar içindeki sıraya çevirir: broşürden kesme doğru resimden yapılır.</summary>
    internal static void SayfaKaydir(JsonNode cevap, int once)
    {
        if (once == 0 || cevap is not JsonObject o || o["urunler"] is not JsonArray us) return;
        foreach (var u in us.OfType<JsonObject>())
            if (u["resim"] is JsonObject r) r["sayfa"] = (Dolu(r["sayfa"]) ? PyInt(r["sayfa"]) ?? 1 : 1) + once;
    }

    /// <summary>Menü / broşür resimlerini okur. Altıdan çok resim varsa gruplar hâlinde: hiçbir sayfa sessizce atlanmaz.</summary>
    public static async Task<Brosur> BrosurOku(IList<string> dosyalar, string listeMetni, Saglayici s, Action<string> log, CancellationToken t)
    {
        var liste = Py.Strip(listeMetni ?? "");
        var cevaplar = new List<JsonNode>();
        Exception ilkHata = null;
        for (int i = 0; i < dosyalar.Count; i += GrupBoyu)
        {
            var grup = dosyalar.Skip(i).Take(GrupBoyu).ToList();
            log($"Broşür{(liste.Length > 0 ? " + liste" : "")} okunuyor ({(dosyalar.Count > GrupBoyu ? $"{i + 1}-{i + grup.Count}. resim, toplam {dosyalar.Count}" : $"{grup.Count} resim")})...");
            try
            {
                var j = await GrupOku(grup, liste, s, log, t);
                SayfaKaydir(j, i);
                cevaplar.Add(j);
            }
            catch (Exception e) when (dosyalar.Count > GrupBoyu && e is HataMesaji)
            {
                ilkHata ??= e;
                log($"  ! {i + 1}-{i + grup.Count}. resimler okunamadı ({e.Message}); bunları ayrıca okutman gerekecek.");
            }
        }
        if (cevaplar.Count == 0) throw ilkHata ?? new HataMesaji("Menü okunamadı.");
        // Yazılı liste her grupla ayrı karşılaştırıldığından grupların "sadece listede" notları birleşince yanlış olur
        return BrosurJsonMetne(cevaplar.Count == 1 ? cevaplar[0] : BrosurBirlestir(cevaplar, farklarKoru: liste.Length == 0, resimKoru: true), dosyalar);
    }

    /// <summary>En çok <see cref="GrupBoyu"/> resmi, çalışan ilk sağlayıcıyla okur. Resim kutusunu yalnızca Gemini güvenilir verir; ötekilerinki atılır.</summary>
    static async Task<JsonNode> GrupOku(IList<string> grup, string liste, Saglayici s, Action<string> log, CancellationToken t)
    {
        var listeNotu = liste.Length > 0
            ? "\nAyrıca müşterinin YAZILI LİSTESİ aşağıda; broşürle karşılaştır, fiyatlarda bunu esas al:\n-----\n" +
              (liste.Length > 12000 ? liste[..12000] : liste) + "\n-----"
            : "";
        var istem = BirlesikPrompt.Replace("{n}", grup.Count.ToString()).Replace("{liste_notu}", listeNotu);
        if (s.Ad == "ollama") return BrosurBirlestir(new[] { JsonCoz(await Ollama(grup, s.Model, istem, t)) }, farklarKoru: true);
        return await Zincir<JsonNode>(s, log, t,
            async () => JsonCoz(await Gemini(grup, s.GeminiAnahtar, s.Model, istem, log, t, jsonMod: true, resimBoyu: 2048)),
            async () =>
            {
                log("   (Groq ile broşür fotoğrafları kesilmez, resimler internetten bulunur)");
                // Ücretsiz Groq dakikada 8000 jeton: liste notu kısa tutulur ki her sayfanın JSON'una yer kalsın.
                // Listede olup sonuçta olmayanlar sonra yerelde (ListeEksikKontrol) bulunur.
                var kisa = ListeKisalt(liste, GroqListeSiniri);
                var groqNotu = kisa.Length > 0
                    ? "\nAyrıca müşterinin YAZILI LİSTESİ aşağıda; fiyatlarda bunu esas al:\n-----\n" + kisa + "\n-----"
                    : "";
                var sayfalar = Resim.PdfleriAc(grup, AzamiPdfSayfasi, log);
                var cevaplar = new List<JsonNode>();
                Exception sonHata = null;
                for (int i = 0; i < sayfalar.Count; i++)
                {
                    if (sayfalar.Count > 1) log($"   Groq: sayfa {i + 1}/{sayfalar.Count}");
                    var ist = BirlesikPrompt.Replace("{n}", "1").Replace("{liste_notu}", groqNotu);
                    try { cevaplar.Add(JsonCoz(await Groq(new[] { sayfalar[i] }, s.GroqAnahtar, ist, log, t, jsonMod: true))); }
                    catch (OperationCanceledException) when (t.IsCancellationRequested) { throw; }
                    catch (AnahtarHatasi) { throw; }
                    catch (Exception e)
                    {
                        sonHata = e;
                        log($"   Groq sayfa {i + 1} okunamadı ({(e is HataMesaji ? e.Message : e.GetType().Name + ": " + e.Message)}), sonraki sayfaya geçiliyor.");
                    }
                }
                // Model farkları sayfa sayfa yazınca bütün listeyle kıyaslayıp yanlış "sadece listede" notları üretir:
                // yalnızca tek sayfa + kısaltılmamış listede modelin farkları alınır.
                var birlesik = BrosurBirlestir(cevaplar, farklarKoru: sayfalar.Count == 1 && kisa.Length == liste.Length);
                if (((JsonArray)birlesik["urunler"]).Count == 0)
                    throw sonHata as HataMesaji ?? new HataMesaji("Groq broşürden ürün çıkaramadı" + (sonHata != null ? $" ({sonHata.GetType().Name})" : ""));
                return birlesik;
            },
            async () =>
            {
                log("   (NVIDIA ile broşür fotoğrafları kesilmez, resimler internetten bulunur; sayfalar tek tek okunur)");
                var sayfalar = Resim.PdfleriAc(grup, AzamiPdfSayfasi, log);
                var cevaplar = new List<JsonNode>();
                Exception sonHata = null;
                for (int i = 0; i < sayfalar.Count; i++)
                {
                    if (sayfalar.Count > 1) log($"   NVIDIA: sayfa {i + 1}/{sayfalar.Count}");
                    var ist = BirlesikPrompt.Replace("{n}", "1").Replace("{liste_notu}", listeNotu);
                    try { cevaplar.Add(JsonCoz(await Nvidia(new[] { sayfalar[i] }, s.NvidiaAnahtar, ist, log, t, jsonMod: true, maksCikti: NvidiaMaksCikti))); }
                    catch (OperationCanceledException) when (t.IsCancellationRequested) { throw; }
                    catch (AnahtarHatasi) { throw; }
                    catch (Exception e)
                    {
                        sonHata = e;
                        log($"   NVIDIA sayfa {i + 1} okunamadı ({(e is HataMesaji ? e.Message : e.GetType().Name + ": " + e.Message)}), sonraki sayfaya geçiliyor.");
                    }
                }
                var birlesik = BrosurBirlestir(cevaplar, farklarKoru: sayfalar.Count == 1);
                if (((JsonArray)birlesik["urunler"]).Count == 0)
                    throw sonHata as HataMesaji ?? new HataMesaji("NVIDIA broşürden ürün çıkaramadı" + (sonHata != null ? $" ({sonHata.GetType().Name})" : ""));
                return birlesik;
            },
            async () =>
            {
                log("   (Mistral ile broşür fotoğrafları kesilmez, resimler internetten bulunur)");
                var sayfalar = Resim.PdfleriAc(grup, AzamiPdfSayfasi, log);
                var cevaplar = new List<JsonNode>();
                foreach (var parca in sayfalar.Chunk(GrupBoyu))
                    cevaplar.Add(JsonCoz(await Mistral(parca, s.MistralAnahtar,
                        BirlesikPrompt.Replace("{n}", parca.Length.ToString()).Replace("{liste_notu}", listeNotu), log, t, jsonMod: true)));
                return BrosurBirlestir(cevaplar, farklarKoru: cevaplar.Count == 1);
            });
    }
}
