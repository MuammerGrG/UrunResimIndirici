using System.Text.Json.Nodes;
using SkiaSharp;
using UrunMotor;
using Xunit;

namespace Motor.Tests;

/// <summary>Tek Resim: kaynak ayrıştırıcıları (ağsız), asıl boyutla kaydetme, isteğe bağlı boyutlandırma, resim olmayan baytlar.</summary>
public class TekResimTestleri
{
    static byte[] Resim(int w, int h, SKEncodedImageFormat bicim, SKColor? renk = null)
    {
        using var b = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
        using (var c = new SKCanvas(b)) c.Clear(renk ?? new SKColor(200, 40, 40));
        using var im = SKImage.FromBitmap(b);
        using var d = im.Encode(bicim, 90);
        return d.ToArray();
    }

    static (int w, int h, SKEncodedImageFormat f) Bilgi(byte[] v)
    {
        using var kod = SKCodec.Create(new MemoryStream(v));
        return (kod.Info.Width, kod.Info.Height, kod.EncodedFormat);
    }

    // ------------------------------------------------------------------ ayrıştırıcılar
    [Fact]
    public void OpenverseCevabiAyrisir()
    {
        var l = TekResim.OpenverseCoz(File.ReadAllText(Fx.Yol("tek_openverse.json")));
        Assert.Equal(2, l.Count);   // adresi olmayan atlanır
        var a = l[0];
        Assert.Equal("https://live.staticflickr.com/1/123_b.jpg", a.Url);
        Assert.Equal("https://api.openverse.org/v1/images/0aff3595-8168-440b-83ff-7a80b65dea42/thumb/", a.Kucuk);
        Assert.Equal(1024, a.Genislik);
        Assert.Equal(768, a.Yukseklik);
        Assert.Equal("CC BY-SA 2.0", a.Lisans);
        Assert.Equal("Ayşe Örnek", a.Yazar);
        Assert.Equal("https://www.flickr.com/photos/ornek/123", a.SayfaUrl);
        Assert.Equal("Openverse · flickr", a.Kaynak);
        Assert.Equal("https://creativecommons.org/licenses/by-sa/2.0/", a.LisansUrl);
        var b = l[1];
        Assert.Equal("CC0 1.0", b.Lisans);
        Assert.Equal("", b.Yazar);
        Assert.Equal(b.Url, b.Kucuk);   // küçük resim yoksa asıl adres
        Assert.Equal(0, b.Genislik);
    }

    [Fact]
    public void OpenverseLisansAdlari()
    {
        Assert.Equal("CC BY 4.0", TekResim.OpenverseLisans("by", "4.0"));
        Assert.Equal("CC BY-NC-ND 3.0", TekResim.OpenverseLisans("by-nc-nd", "3.0"));
        Assert.Equal("Kamu malı (Public Domain Mark)", TekResim.OpenverseLisans("pdm", "1.0"));
        Assert.Equal("Bilinmiyor", TekResim.OpenverseLisans("", ""));
    }

    [Fact]
    public void WikimediaCevabiAyrisir()
    {
        var l = TekResim.WikimediaCoz(File.ReadAllText(Fx.Yol("tek_wikimedia.json")));
        Assert.Equal(2, l.Count);   // SVG atlanır
        // Arama sırası (index) korunur
        Assert.Equal("Ayran", l[0].Baslik);
        Assert.Equal("https://upload.wikimedia.org/wikipedia/commons/c/cd/Ayran.png", l[0].Url);   // küçük dosya: asıl adres
        Assert.Equal("Public domain", l[0].Lisans);
        var b = l[1];
        Assert.Equal("Ayran glass", b.Baslik);
        // Büyük dosya: 1280 px hali indirilir
        Assert.Equal("https://upload.wikimedia.org/wikipedia/commons/thumb/a/ab/Ayran_glass.jpg/1280px-Ayran_glass.jpg", b.Url);
        Assert.Equal(1280, b.Genislik);
        Assert.Equal(1707, b.Yukseklik);
        Assert.Equal("https://upload.wikimedia.org/wikipedia/commons/thumb/a/ab/Ayran_glass.jpg/330px-Ayran_glass.jpg", b.Kucuk);
        Assert.Equal("CC BY-SA 4.0", b.Lisans);
        Assert.Equal("Ornek & Arkadaşı", b.Yazar);   // HTML temizlenir
        Assert.Equal("https://commons.wikimedia.org/wiki/File:Ayran_glass.jpg", b.SayfaUrl);
        Assert.Equal("Wikimedia Commons", b.Kaynak);
    }

    [Fact]
    public void BosVeyaEksikCevapBosListe()
    {
        Assert.Empty(TekResim.OpenverseCoz("{\"results\":[]}"));
        Assert.Empty(TekResim.OpenverseCoz("{}"));
        Assert.Empty(TekResim.WikimediaCoz("{\"batchcomplete\":true}"));
        Assert.Empty(TekResim.PexelsCoz("{}"));
        Assert.Empty(TekResim.PixabayCoz("{\"hits\":[]}"));
    }

    [Fact]
    public void PexelsVePixabayAyrisir()
    {
        var p = TekResim.PexelsCoz("""{"photos":[{"id":1,"width":4000,"height":3000,"url":"https://www.pexels.com/photo/1/","photographer":"Ali","alt":"Kahve","src":{"original":"https://images.pexels.com/1.jpg","large2x":"https://images.pexels.com/1-l.jpg","medium":"https://images.pexels.com/1-m.jpg"}}]}""");
        Assert.Single(p);
        Assert.Equal("https://images.pexels.com/1-l.jpg", p[0].Url);
        Assert.Equal("Pexels Lisansı", p[0].Lisans);
        Assert.Equal("Ali", p[0].Yazar);
        var x = TekResim.PixabayCoz("""{"hits":[{"id":2,"pageURL":"https://pixabay.com/photos/2/","previewURL":"https://cdn.pixabay.com/2_150.jpg","largeImageURL":"https://pixabay.com/get/2_1280.jpg","imageWidth":5000,"imageHeight":3000,"user":"Veli","tags":"kahve, fincan"}]}""");
        Assert.Single(x);
        Assert.Equal("https://pixabay.com/get/2_1280.jpg", x[0].Url);
        Assert.Equal("Pixabay İçerik Lisansı", x[0].Lisans);
    }

    [Fact]
    public void WebSonucuLisansiBilinmiyor()
    {
        var s = TekResim.WebSonuc(new Dictionary<string, string>
        {
            ["image"] = "https://site.com/a.jpg", ["thumbnail"] = "https://tse.mm.bing.net/a", ["url"] = "https://www.site.com/urun",
            ["title"] = "Ürün", ["width"] = "800", ["height"] = "600",
        });
        Assert.Equal("Web · site.com", s.Kaynak);
        Assert.Equal(TekResim.WebLisans, s.Lisans);
        Assert.Equal(800, s.Genislik);
        Assert.Equal("https://tse.mm.bing.net/a", s.Kucuk);
    }

    [Fact]
    public void KaynaklarSirayilaKaristirilir()
    {
        TekResim.Sonuc S(string u) => new(u, u, 0, 0, "", "", "", "");
        var l = TekResim.Karistir(new List<List<TekResim.Sonuc>> { new() { S("a1"), S("a2"), S("a3") }, new() { S("b1") } });
        Assert.Equal(new[] { "a1", "b1", "a2", "a3" }, l.Select(x => x.Url));
    }

    [Fact]
    public void AtifMetniLisansVeYazariIcerir()
    {
        var m = TekResim.AtifMetni(new JsonObject
        {
            ["baslik"] = "Ayran", ["yazar"] = "Ornek", ["lisans"] = "CC BY-SA 4.0", ["lisansUrl"] = "https://creativecommons.org/licenses/by-sa/4.0",
            ["kaynak"] = "Wikimedia Commons", ["sayfaUrl"] = "https://commons.wikimedia.org/wiki/File:Ayran.jpg",
        });
        Assert.Contains("Yazar: Ornek", m);
        Assert.Contains("Lisans: CC BY-SA 4.0 (https://creativecommons.org/licenses/by-sa/4.0)", m);
        Assert.Contains("Sayfa: https://commons.wikimedia.org/wiki/File:Ayran.jpg", m);
    }

    // ------------------------------------------------------------------ kaydetme: varsayılan asıl boyut
    [Fact]
    public void JpgVePngAsilHaliyleKalir()
    {
        var jpg = Resim(1234, 567, SKEncodedImageFormat.Jpeg);
        var (v1, u1) = TekResim.Isle(jpg);
        Assert.Equal("jpg", u1);
        Assert.Same(jpg, v1);   // bayt bayt aynı, yeniden sıkıştırılmaz

        var png = Resim(300, 900, SKEncodedImageFormat.Png);
        var (v2, u2) = TekResim.Isle(png);
        Assert.Equal("png", u2);
        Assert.Same(png, v2);
    }

    [Fact]
    public void WebpPngyeCevrilirBoyutDegismez()
    {
        var webp = Resim(1000, 400, SKEncodedImageFormat.Webp);
        Assert.Equal("webp", TekResim.KaynakBicimi(webp));
        var (v, u) = TekResim.Isle(webp);
        Assert.Equal("png", u);
        var (w, h, f) = Bilgi(v);
        Assert.Equal((1000, 400, SKEncodedImageFormat.Png), (w, h, f));
    }

    [Fact]
    public void IstenenBicimeCevrilirBoyutDegismez()
    {
        var (v, u) = TekResim.Isle(Resim(800, 500, SKEncodedImageFormat.Png), bicim: "jpg");
        Assert.Equal("jpg", u);
        Assert.Equal((800, 500, SKEncodedImageFormat.Jpeg), Bilgi(v));
        var (v2, u2) = TekResim.Isle(Resim(640, 480, SKEncodedImageFormat.Webp), bicim: "jpg");
        Assert.Equal("jpg", u2);
        Assert.Equal((640, 480, SKEncodedImageFormat.Jpeg), Bilgi(v2));
    }

    // ------------------------------------------------------------------ isteğe bağlı "Boyutlandır" (600×600)
    [Fact]
    public void BoyutlandirKirpmaVeDolgu600()
    {
        // Yatay kırmızı resim: kırpmada kenarlar da kırmızı, dolguda üst/alt beyaz
        var yatay = Resim(1200, 400, SKEncodedImageFormat.Png, new SKColor(220, 0, 0));
        var (kirp, _) = TekResim.Isle(yatay, boyutlandir: true, dolgu: false, bicim: "jpg");
        var (dolgu, _) = TekResim.Isle(yatay, boyutlandir: true, dolgu: true, bicim: "jpg");
        using var a = SKBitmap.Decode(kirp);
        using var b = SKBitmap.Decode(dolgu);
        Assert.Equal((600, 600), (a.Width, a.Height));
        Assert.Equal((600, 600), (b.Width, b.Height));
        Assert.True(a.GetPixel(300, 5).Red > 180 && a.GetPixel(300, 5).Green < 60);   // kırpılmış: üst kenar kırmızı
        var ust = b.GetPixel(300, 5);
        Assert.True(ust.Red > 240 && ust.Green > 240 && ust.Blue > 240);              // dolgu: üst kenar beyaz
        Assert.True(b.GetPixel(300, 300).Green < 60);                                 // orta yine kırmızı
    }

    [Fact]
    public void UzantiCiktiyaUyar()
    {
        Assert.Equal(Path.Combine("x", "a.png"), TekResim.UzantiUydur(Path.Combine("x", "a.jpg"), "png"));
        Assert.Equal(Path.Combine("x", "a.jpeg"), TekResim.UzantiUydur(Path.Combine("x", "a.jpeg"), "jpg"));
        Assert.Equal(Path.Combine("x", "a.jpg"), TekResim.UzantiUydur(Path.Combine("x", "a"), "jpg"));
    }

    // ------------------------------------------------------------------ resim olmayan baytlar
    [Fact]
    public void ResimOlmayanBaytlarReddedilir()
    {
        var html = System.Text.Encoding.UTF8.GetBytes("<!doctype html><html><body>403 Forbidden</body></html>");
        Assert.False(TekResim.ResimMi(html));
        Assert.False(TekResim.ResimMi(Array.Empty<byte>()));
        Assert.False(TekResim.ResimMi(null));
        Assert.False(TekResim.ResimMi(Enumerable.Range(0, 4096).Select(i => (byte)(i * 31 % 251)).ToArray()));   // rastgele çöp
        Assert.True(TekResim.ResimMi(Resim(50, 50, SKEncodedImageFormat.Png)));
        Assert.Throws<HataMesaji>(() => TekResim.Isle(html));
    }

    [Fact]
    public async Task KaydetYerelDosyayiAsilBoyuttaYazarAtifDosyasiyla()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "tek_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var kaynak = Path.Combine(tmp, "kaynak.webp");
            File.WriteAllBytes(kaynak, Resim(900, 300, SKEncodedImageFormat.Webp));
            var ctx = new Is(1, CancellationToken.None);
            var r = (JsonObject)await TekResim.Yurut("tek_kaydet", new JsonObject
            {
                ["yerelDosya"] = kaynak, ["hedef"] = Path.Combine(tmp, "cikti.jpg"),
                ["atif"] = new JsonObject { ["lisans"] = "CC BY 4.0", ["yazar"] = "Ornek" },
            }, ctx);
            var yol = r["yol"]!.GetValue<string>();
            Assert.Equal(Path.Combine(tmp, "cikti.png"), yol);   // WebP → PNG, uzantı uydurulur
            Assert.Equal((900, 300, SKEncodedImageFormat.Png), Bilgi(File.ReadAllBytes(yol)));
            Assert.Contains("Ornek", File.ReadAllText(Path.Combine(tmp, "cikti_atif.txt")));

            // Resim olmayan yerel dosya
            var sahte = Path.Combine(tmp, "sahte.jpg");
            File.WriteAllText(sahte, "bu bir resim değil, bu bir resim değil");
            await Assert.ThrowsAsync<HataMesaji>(() => TekResim.Yurut("tek_kaydet", new JsonObject { ["yerelDosya"] = sahte, ["hedef"] = Path.Combine(tmp, "x.jpg") }, ctx));
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public async Task KutuphaneyeJpgOlarakEklenir()
    {
        var tmp = Path.Combine(Path.GetTempPath(), "tek_kut_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmp);
        try
        {
            var kaynak = Path.Combine(tmp, "k.png");
            File.WriteAllBytes(kaynak, Resim(700, 350, SKEncodedImageFormat.Png));
            var kok = Path.Combine(tmp, "kutuphane");
            var r = (JsonObject)await TekResim.Yurut("tek_kaydet", new JsonObject
            {
                ["yerelDosya"] = kaynak, ["kutuphane"] = new JsonObject { ["kok"] = kok, ["kategori"] = "İçecekler/Soğuk", ["ad"] = "Ayran" },
            }, new Is(1, CancellationToken.None));
            var yol = r["yol"]!.GetValue<string>();
            Assert.Equal(Path.Combine(kok, "İçecekler", "Soğuk", "Ayran.jpg"), yol);
            Assert.Equal((700, 350, SKEncodedImageFormat.Jpeg), Bilgi(File.ReadAllBytes(yol)));   // boyut korunur
            var kat = (JsonArray)await TekResim.Yurut("tek_kategoriler", new JsonObject { ["kok"] = kok }, new Is(2, CancellationToken.None));
            Assert.Equal(new[] { "İçecekler", "İçecekler/Soğuk" }, kat.Select(x => x!.GetValue<string>()));
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public void UzunDosyaAdiKisaltilirSiraNumarasiKalir()
    {
        var uzun = string.Join(" ", Enumerable.Repeat("Statue of Liberty sunset New York skyline", 10)) + "_01.jpg";
        var y = TekResim.AdKisalt(Path.Combine("C:", "Resimler", uzun));
        var ad = Path.GetFileName(y);
        Assert.True(ad.Length <= 104, ad);
        Assert.EndsWith("_01.jpg", ad);
        Assert.DoesNotContain(" _01", ad);
        Assert.Equal(Path.Combine("C:", "Resimler", "kisa_02.png"), TekResim.AdKisalt(Path.Combine("C:", "Resimler", "kisa_02.png")));
    }
}
