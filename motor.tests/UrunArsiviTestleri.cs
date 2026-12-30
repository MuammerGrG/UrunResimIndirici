using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using SkiaSharp;
using UrunMotor;
using Xunit;

namespace Motor.Tests;

/// <summary>Ürün arşivi: kütüphanede başka kategoride duran aynı ürünün resmi internette aranmadan kullanılır. Veriler sentetiktir.</summary>
[Collection("DbResim")]
public class UrunArsiviTestleri
{
    static readonly SKColor Kirmizi = new(200, 30, 30), Yesil = new(30, 160, 60), Mavi = new(30, 60, 200);

    static string Koy(string kok, string kategori, string ad, SKColor renk, int boyut = 600)
    {
        var y = Path.Combine(Sql.KlasorYolu(kok, kategori), ad + ".jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(y));
        File.WriteAllBytes(y, DbResimTestleri.Renkli(renk, boyut, boyut));
        return y;
    }

    static string Anahtar(string kategori, string ad) => $"{kategori.Replace('/', Path.DirectorySeparatorChar)}/{ad}";

    static UrunArsivi Oku(string kok) => UrunArsivi.Oku(kok);

    /// <summary>Arama başlamadan durur: internete çıkılmaz. Dönen: ürünlerin durumu + internette aranacak ürünler.</summary>
    static async Task<(List<(string yol, string ad, Arama.Durum durum, string resim)> olay, List<string> aranacak)> Indir(
        string kok, string liste, UrunArsivi arsiv, bool yenile = false, int adet = 1, DbResim.Secim vt = null)
    {
        var olay = new List<(string, string, Arama.Durum, string)>();
        var aranacak = new List<string>();
        try
        {
            await Arama.HepsiniIndir(Metin.ListeyiAyristir(liste), kok, adet, "", _ => { }, (y, u, d, r) => olay.Add((y, u.Ad, d, r)), false, yenile, null,
                CancellationToken.None, "test", vt: vt, arsiv: arsiv,
                aramadanOnce: k => { aranacak.AddRange(k.Select(u => u.Ad)); throw new OperationCanceledException(); });
        }
        catch (OperationCanceledException) { }
        return (olay, aranacak);
    }

    [Fact]
    public async Task BaskaKategorideDuranResimInternetteAranmadanKullanilir()
    {
        using var ortam = new DbResimTestleri.Ortam();
        var kok = ortam.Kutuphane;
        var ayran = Koy(kok, "İçecekler", "Ayran", Kirmizi);
        Koy(kok, "Kebap/Izgara/Sadece Yemek", "Adana", Yesil);
        Koy(kok, "Çorbalar", "MERCİMEK ÇORBASI", Mavi, 800);
        Arama.KullanilanYaz(kok, new() { [Anahtar("İçecekler", "Ayran")] = new() { "https://ornek.test/ayran.jpg" } });
        var kopya = File.ReadAllBytes(ayran);

        const string Liste = "# Soğuk İçecekler\nAyran | ayran | 20\n# Izgaralar\nAdana | adana | 200\n# Dürümler\nAdana | adana | 150\n# Başlangıç\nMercimek Çorba | çorba | 80\nHumus | humus | 90";
        var (olay, aranacak) = await Indir(kok, Liste, Oku(kok));
        // Arşivdekiler arama başlamadan kondu; dürüm olan Adana'ya porsiyon Adana'nın resmi gelmez, o internette aranır
        Assert.Equal(new[] { ("Soğuk İçecekler", "Ayran"), ("Izgaralar", "Adana"), ("Başlangıç", "Mercimek Çorba") }, olay.Select(x => (x.yol, x.ad)).ToArray());
        Assert.All(olay, x => Assert.Equal(Arama.Durum.Arsiv, x.durum));
        Assert.Equal(new[] { "Adana", "Humus" }, aranacak.ToArray());
        // 600×600 JPEG yeniden sıkıştırılmadan kopyalanır, başka boydaki 600×600 yapılır
        Assert.Equal(kopya, File.ReadAllBytes(Path.Combine(kok, "Soğuk İçecekler", "Ayran.jpg")));
        Assert.Equal((600, 600), Resim.Boyutlar(File.ReadAllBytes(olay[2].resim)));
        // Resmin adresi de taşınır: "Farklı resim" aynısını getirmez
        Assert.Contains("https://ornek.test/ayran.jpg", Arama.KullanilanOku(kok)[Anahtar("Soğuk İçecekler", "Ayran")]);

        // İkinci çalıştırmada resimleri artık kendi kategorisindedir; seçenek kapalıyken de öyle kalır
        (olay, aranacak) = await Indir(kok, Liste, null);
        Assert.All(olay, x => Assert.Equal(Arama.Durum.Var, x.durum));
        Assert.Equal(2, aranacak.Count);
    }

    [Fact]
    public async Task SecenekKapaliyken_YenidenIndirmede_ve_ResmiVarkenArsivKullanilmaz()
    {
        using var ortam = new DbResimTestleri.Ortam();
        var kok = ortam.Kutuphane;
        Koy(kok, "İçecekler", "Ayran", Kirmizi);
        const string Liste = "# Soğuk İçecekler\nAyran | ayran | 20";
        Assert.Equal(new[] { "Ayran" }, (await Indir(kok, Liste, null)).aranacak.ToArray());
        Assert.Equal(new[] { "Ayran" }, (await Indir(kok, Liste, Oku(kok), yenile: true)).aranacak.ToArray());
        var kendi = Koy(kok, "Soğuk İçecekler", "Ayran", Mavi);
        var once = File.ReadAllBytes(kendi);
        Assert.Equal(Arama.Durum.Var, Assert.Single((await Indir(kok, Liste, Oku(kok))).olay).durum);
        Assert.Equal(once, File.ReadAllBytes(kendi));
        // Müşterinin seçili veritabanındaki resim arşivden önce gelir
        File.Delete(kendi);
        var yedek = ortam.Dosya("a.sql", DbResimTestleri.UrunTablosu + $"INSERT INTO `tbl_urun` VALUES (1,'AYRAN',NULL,1,X'{Convert.ToHexString(DbResimTestleri.Renkli(Yesil))}');\n");
        Assert.Equal(Arama.Durum.Vt, Assert.Single((await Indir(kok, Liste, Oku(kok), vt: DbResim.Hazirla(new[] { yedek }))).olay).durum);
    }

    [Fact]
    public async Task AdiYaziliKartVeBrosurParcasiArsivdenGelmez()
    {
        using var ortam = new DbResimTestleri.Ortam();
        var kok = ortam.Kutuphane;
        Koy(kok, "İçecekler", "Ayran", Kirmizi);
        Koy(kok, "İçecekler", "Kola", Kirmizi);
        Koy(kok, "İçecekler", "Fanta", Kirmizi);
        Arama.KullanilanYaz(kok, new()
        {
            [Anahtar("İçecekler", "Ayran")] = new() { Arama.YedekIsareti }, [Anahtar("İçecekler", "Kola")] = new() { Arama.BrosurIsareti },
        });
        var a = Oku(kok);
        Assert.Equal(1, a.Sayi);
        Assert.Null(a.Bul("Ayran", "Meşrubat"));
        Assert.Null(a.Bul("Kola", "Meşrubat"));
        Assert.NotNull(a.Bul("Fanta", "Meşrubat"));
        // Listedeki ürünün kendi kartı varsa yerine arşivdeki resim konur ve "kart" işareti kalkar
        Koy(kok, "Meşrubat", "Fanta", Mavi);
        var kayit = Arama.KullanilanOku(kok);
        kayit[Anahtar("Meşrubat", "Fanta")] = new() { Arama.YedekIsareti };
        Arama.KullanilanYaz(kok, kayit);
        var (olay, _) = await Indir(kok, "# Meşrubat\nFanta | fanta | 40", Oku(kok));
        Assert.Equal(Arama.Durum.Arsiv, Assert.Single(olay).durum);
        Assert.Equal(File.ReadAllBytes(Path.Combine(kok, "İçecekler", "Fanta.jpg")), File.ReadAllBytes(Path.Combine(kok, "Meşrubat", "Fanta.jpg")));
        Assert.DoesNotContain(Arama.YedekIsareti, Arama.KullanilanOku(kok)[Anahtar("Meşrubat", "Fanta")]);
    }

    [Fact]
    public void EskiSurumunIsaretsizKartiGorunusundenTaninir()
    {
        using var ortam = new DbResimTestleri.Ortam();
        var kok = ortam.Kutuphane;
        foreach (var kategori in new[] { "İçecekler", "Tatlılar", "Dönerler", "Pide & Lahmacun", "Kahvaltı", "Yan Ürünler" })      // kartın rengi kategoriye bağlıdır
        {
            var y = Path.Combine(kok, kategori, "Ayran.jpg");
            Directory.CreateDirectory(Path.GetDirectoryName(y));
            Resim.YedekGorsel("Ayran", kategori, y);
            Assert.True(Resim.YedekKartMi(File.ReadAllBytes(y)), kategori);
        }
        Assert.Null(Oku(kok).Bul("Ayran", "Meşrubat"));
        Assert.False(Resim.YedekKartMi(DbResimTestleri.Renkli(SKColors.White, 600, 600)));
        Assert.False(Resim.YedekKartMi(DbResimTestleri.Renkli(new SKColor(232, 245, 233), 600, 600)));
        Koy(kok, "Soğuk", "Ayran", Kirmizi);
        Assert.Equal("Soğuk", Oku(kok).Bul("Ayran", "Meşrubat").Kategori);
    }

    [Fact]
    public void BozukDosyaYerineSaglamOlanSecilir()
    {
        using var ortam = new DbResimTestleri.Ortam();
        var kok = ortam.Kutuphane;
        File.WriteAllText(Koy(kok, "Soğuk İçecekler", "Ayran", Kirmizi), "resim değil");
        Assert.Null(Oku(kok).Bul("Ayran", "İçecekler"));
        Koy(kok, "Yan Ürünler", "Ayran", Kirmizi);
        Assert.Equal("Yan Ürünler", Oku(kok).Bul("Ayran", "İçecekler").Kategori);
    }

    [Theory]
    // Adı kendi başına belli: kategori ne olursa olsun
    [InlineData("Ayran", "İçecekler", "Yan Ürünler", true)]
    [InlineData("Adana Dürüm", "Dürümler", "Kebaplar", true)]
    [InlineData("Kaşarlı Tost", "Tostlar", "Kahvaltılıklar", true)]
    [InlineData("Künefe", "Tatlılarımız", "Ekstralar", true)]
    // Aynı ad, başka ürün
    [InlineData("Karışık", "Tostlar", "Pizzalar", false)]
    [InlineData("Karışık", "Izgaralar", "Ana Yemekler", false)]
    [InlineData("Sosisli", "Pizzalar", "Sandviçler", false)]
    [InlineData("Çilekli", "Milkshake", "Limonatalar", false)]
    [InlineData("Adana", "Dürümler", "Kebaplar", false)]
    [InlineData("Tavuk", "Yarım Ekmek", "Pilav Üstü", false)]
    [InlineData("Et", "Dönerler", "Izgaralar", false)]
    [InlineData("Patates", "Sebzeler", "Yan Ürünler", false)]
    [InlineData("Büyük", "Ana Yemekler", "Ev Yemekleri", false)]
    // Kategorinin yazılışı farklı, ürün aynı
    [InlineData("Karışık", "Tostlar", "Tost Çeşitleri", true)]
    [InlineData("Karışık", "Izgaralar", "Izgara Çeşitleri", true)]
    [InlineData("Kıymalı", "Pideler", "Pidelerimiz", true)]
    [InlineData("Adana", "Kebaplar", "Izgaralar", true)]
    [InlineData("Et Döner", "Dönerler", "Porsiyonlar", true)]
    [InlineData("Karnıyarık", "Ev Yemekleri", "Günün Yemekleri", true)]
    [InlineData("Tavuk Döner", "Döner/Izgara/Menü", "Döner/Izgara/Sadece Yemek", true)]
    [InlineData("iPhone 14", "Telefonlar", "Apple", true)]
    public void AyniAdliUrunKategorisineGoreAyrilir(string ad, string a, string b, bool ayni)
    {
        Assert.Equal(ayni, UrunArsivi.AyniUrun(ad, a, b));
        Assert.Equal(ayni, UrunArsivi.AyniUrun(ad, b, a));
    }

    [Fact]
    public void AdEslestirme()
    {
        using var ortam = new DbResimTestleri.Ortam();
        var kok = ortam.Kutuphane;
        foreach (var (k, ad) in new[] { ("Çorbalar", "Mercimek Çorbası"), ("Yan", "Patates Kızartması"), ("Börekler", "Su Böreği"), ("Kampanya", "Menü 1"),
                     ("İçecekler", "Coca Cola 1 Lt"), ("İçecekler", "Coca Cola 2,5 Lt"), ("İçecekler", "Şalgam 300 ml"), ("Tostlar", "Sucuklu Kaşarlı Tost") }) Koy(kok, k, ad, Kirmizi);
        var a = Oku(kok);
        string Bul(string ad) => a.Bul(ad, "Yeni Kategori")?.Ad;
        Assert.Equal("Mercimek Çorbası", Bul("MERCİMEK ÇORBA"));
        Assert.Equal("Patates Kızartması", Bul("Patates Kızartma"));
        Assert.Equal("Su Böreği", Bul("Su Börek"));
        Assert.Equal("Sucuklu Kaşarlı Tost", Bul("Kaşarlı Sucuklu Tost"));
        Assert.Equal("Coca Cola 2,5 Lt", Bul("Coca-Cola 2.5lt"));
        Assert.Null(Bul("Coca Cola"));                                    // hangi boy olduğu belli değil
        Assert.Equal("Şalgam 300 ml", Bul("Şalgam"));
        Assert.Null(Bul("Menü 1"));                                       // her işletmede başka bir şey
        Assert.Null(Bul("Mercimek"));
        Assert.Null(Bul("Mercimek Köftesi"));
    }

    [Fact]
    public void KategorisiYakinSonraYeniOlanSecilir_CokluResim()
    {
        using var ortam = new DbResimTestleri.Ortam();
        var kok = ortam.Kutuphane;
        var eski = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(Koy(kok, "Soğuk İçecekler", "Ayran", Kirmizi), eski);
        Koy(kok, "Kahvaltı", "Ayran", Yesil);
        Assert.Equal("Soğuk İçecekler", Oku(kok).Bul("Ayran", "İçecekler").Kategori);
        File.SetLastWriteTimeUtc(Koy(kok, "Yan Ürünler", "Ayran", Mavi), eski.AddDays(5));
        Assert.Equal("Kahvaltı", Oku(kok).Bul("Ayran", "Meşrubat").Kategori);
        // Ürün başına çok resim isteniyorsa ancak o kadar resmi olan ürün kullanılır
        Assert.Null(Oku(kok).Bul("Ayran", "Meşrubat", 2));
        Koy(kok, "Sıcaklar", "Çay_1", Kirmizi);
        Koy(kok, "Sıcaklar", "Çay_2", Kirmizi);
        var cay = Oku(kok).Bul("Çay", "İçecekler", 2);
        Assert.Equal(("Çay", 2), (cay.Ad, cay.Yollar.Count));
        Assert.Equal(5, Oku(kok).Sayi);
    }

    [Fact]
    public async Task OncekiFirmaninVeritabanindakiBelirsizAdKullanilmaz()
    {
        using var ortam = new DbResimTestleri.Ortam();
        var resim = Convert.ToHexString(DbResimTestleri.Renkli(Kirmizi));
        var eski = ortam.Dosya("eski.sql", DbResimTestleri.UrunTablosu + $"INSERT INTO `tbl_urun` VALUES (1,'KARIŞIK',NULL,1,X'{resim}');\nINSERT INTO `tbl_urun` VALUES (2,'KARIŞIK TOST',NULL,1,X'{resim}');\n");
        DbResim.Hazirla(new[] { eski });
        var (olay, aranacak) = await Indir(ortam.Kutuphane, "# Pizzalar\nKarışık | karışık | 200\n# Tostlar\nKarışık Tost | tost | 90", null, vt: DbResim.Hazirla(Array.Empty<string>()));
        Assert.Equal(("Karışık Tost", Arama.Durum.Vt), (olay.Single().ad, olay.Single().durum));
        Assert.Equal(new[] { "Karışık" }, aranacak.ToArray());
    }

    [Fact]
    public async Task IndirKomutuArsivdenGelenleriBildirir()
    {
        using var ortam = new DbResimTestleri.Ortam();
        Koy(ortam.Kutuphane, "İçecekler", "Ayran", Kirmizi);
        Koy(ortam.Kutuphane, "İçecekler", "Kola", Kirmizi);
        Assert.Equal(2, (await Komutlar.Yurut("arsiv_say", new JsonObject { ["cikti"] = ortam.Kutuphane }, new Is(1, CancellationToken.None)))["sayi"].GetValue<int>());
        var r = await Komutlar.Yurut("indir", new JsonObject
        {
            ["metin"] = "# Meşrubatlar\nAyran | ayran | 20\nKola | kola | 40", ["cikti"] = ortam.Kutuphane, ["adet"] = 1, ["arsivden"] = true, ["yapayZeka"] = false,
        }, new Is(1, CancellationToken.None));
        Assert.Equal(2, r["arsivden"].GetValue<int>());
        Assert.Empty(r["basarisiz"].AsArray());
        Assert.All(r["kategoriler"][0]["urunler"].AsArray(), u => Assert.NotNull(u["resim"]));
        Assert.Equal(4, Oku(ortam.Kutuphane).Sayi);
    }

    // Kullanıcının elle koyduğu resim: "adı yazılı kart" işareti kalkmazsa sonraki indirme onu kart sanıp değiştirirdi
    [Fact]
    public async Task TekResimdenEklenenResimKartSayilmaz()
    {
        using var ortam = new DbResimTestleri.Ortam();
        var kok = ortam.Kutuphane;
        Koy(kok, "Kebap/Izgara", "Adana", Mavi);
        Arama.KullanilanYaz(kok, new() { [Anahtar("Kebap/Izgara", "Adana")] = new() { "https://ornek.test/a.jpg", Arama.YedekIsareti } });
        var dosya = Path.Combine(ortam.Kok, "benim.jpg");
        File.WriteAllBytes(dosya, DbResimTestleri.Renkli(Kirmizi, 600, 600));
        await Komutlar.Yurut("tek_kaydet", new JsonObject
        {
            ["yerelDosya"] = dosya, ["kutuphane"] = new JsonObject { ["kok"] = kok, ["kategori"] = "Kebap/Izgara", ["ad"] = "Adana" },
        }, new Is(1, CancellationToken.None));
        Assert.Equal(new[] { "https://ornek.test/a.jpg" }, Arama.KullanilanOku(kok)[Anahtar("Kebap/Izgara", "Adana")].ToArray());
        Assert.Equal(Arama.Durum.Var, Assert.Single((await Indir(kok, "# Kebap\n## Izgara\nAdana | adana | 200", null)).olay).durum);
        Assert.NotNull(Oku(kok).Bul("Adana", "Porsiyonlar"));
    }

    // ================================================================== vekil sunucu
    [Theory]
    [InlineData("https://resim.example/a.jpg", "CONNECT resim.example:443 ")]
    [InlineData("http://resim.example/a.jpg", "GET http://resim.example/a.jpg ")]
    public async Task YerelAgdakiVekilSunucuUzerindenInterneteCikilir(string adres, string beklenen)
    {
        using var dinleyici = new TcpListener(IPAddress.Loopback, 0);
        dinleyici.Start();
        var vekil = Task.Run(async () =>
        {
            using var c = await dinleyici.AcceptTcpClientAsync();
            var b = new byte[4096];
            int n = await c.GetStream().ReadAsync(b);
            await c.GetStream().WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 503 Kapali\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"));
            return Encoding.ASCII.GetString(b, 0, n);
        });
        using var h = new HttpClient(new SocketsHttpHandler
        {
            ConnectCallback = Arama.Baglan, UseProxy = true, Proxy = new WebProxy($"http://127.0.0.1:{((IPEndPoint)dinleyici.LocalEndpoint).Port}"),
        }) { Timeout = TimeSpan.FromSeconds(20) };
        try { using var _ = await h.GetAsync(adres); } catch (HttpRequestException) { }
        Assert.StartsWith(beklenen, await vekil.WaitAsync(TimeSpan.FromSeconds(20)));
    }
}
