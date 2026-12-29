using System.Text;
using System.Text.Json.Nodes;
using SkiaSharp;
using UrunMotor;
using Xunit;

namespace Motor.Tests;

/// <summary>Veritabanı resimleri: arayüzün kullandığı komut ve Satış butonunun çizimi.</summary>
[Collection("DbResim")]
public class DbResimKomutTestleri
{
    static string Yedek(params string[] adlar) => DbResimTestleri.UrunTablosu +
        string.Concat(adlar.Select((a, i) => $"INSERT INTO `tbl_urun` VALUES ({i + 1},'{a}',NULL,1,X'{Convert.ToHexString(DbResimTestleri.Renkli(new SKColor(200, 30, 30)))}');\n"));

    [Fact]
    public async Task EslesenVeCakisanUrunlerSayilir()
    {
        using var ortam = new DbResimTestleri.Ortam();
        var dosya = ortam.Dosya("a.sql", Yedek("ADANA", "URFA", "AYRAN", "LİSTEDE YOK"));
        void Kutuphane(string kat, string ad) => Resim.KareJpegKaydet(DbResimTestleri.Renkli(new SKColor(30, 160, 60)), Path.Combine(Sql.KlasorYolu(ortam.Kutuphane, kat), ad + ".jpg"));
        Kutuphane("Kebap", "Adana");
        Kutuphane("Kebap", "Urfa");
        async Task<JsonNode> Sor(string metin, params string[] elle) => await Komutlar.Yurut("db_resimleri", new JsonObject
        {
            ["vtDosyalar"] = new JsonArray(dosya), ["metin"] = metin, ["cikti"] = ortam.Kutuphane,
            ["elle"] = new JsonArray(elle.Select(x => (JsonNode)x).ToArray()),
        }, new Is(1, CancellationToken.None));

        var liste = "# Kebap\nAdana | adana | 200\nUrfa | urfa | 200\nBeyti | beyti | 250\n# İçecek\nAyran | ayran | 20";
        var r = await Sor(liste);
        Assert.Equal(4, r["dosyalar"][0]["adet"].GetValue<int>());
        Assert.Equal(3, r["eslesen"].GetValue<int>());
        Assert.Equal(2, r["cakisan"].GetValue<int>());                                             // Ayran'ın resmi yok: soruya gerek yok
        Assert.Equal(new[] { "Adana", "Urfa" }, r["ornek"].AsArray().Select(x => x.GetValue<string>()).ToArray());
        Assert.Equal(1, (await Sor(liste, "Kebap/Adana"))["cakisan"].GetValue<int>());              // elle seçilen sorulmaz
        Assert.Equal(r["kimlik"].GetValue<string>(), (await Sor(liste))["kimlik"].GetValue<string>());
        Assert.Equal(-1, (await Sor("Adana\nUrfa"))["cakisan"].GetValue<int>());                    // kategorisiz liste: yeri belli değil
    }

    [Fact]
    public void SatisButonundaDikdortgenResimKuculmez()
    {
        using var ortam = new DbResimTestleri.Ortam();
        static (int en, int boy) Dolu(string butonHex)
        {
            using var b = SKBitmap.Decode(Convert.FromBase64String(Encoding.ASCII.GetString(Convert.FromHexString(butonHex[2..^1]))));
            Assert.Equal((217, 123), (b.Width, b.Height));
            bool Beyaz(int x, int y) { var p = b.GetPixel(x, y); return p.Red > 235 && p.Green > 235 && p.Blue > 235; }
            return (Enumerable.Range(0, 217).Count(x => !Beyaz(x, 61)), Enumerable.Range(0, 123).Count(y => !Beyaz(108, y)));
        }
        var yol = Path.Combine(ortam.Kok, "x.jpg");
        // Satış yedeğinden gelen 217×123 resim kütüphanede 600×600'e tamamlanır; butona yine tam oturmalı
        Resim.KareJpegKaydet(DbResimTestleri.Renkli(new SKColor(200, 30, 30), 217, 123), yol, kucukDeOlur: true);
        var (en, boy) = Dolu(Satis.ButonResmi(yol));
        Assert.True(en >= 208 && boy >= 118, $"{en}×{boy}");
        // Kare resim eskisi gibi ortalanır
        Resim.KareJpegKaydet(DbResimTestleri.Renkli(new SKColor(200, 30, 30), 400, 400), yol);
        (en, boy) = Dolu(Satis.ButonResmi(yol));
        Assert.True(en is >= 119 and <= 127 && boy >= 120, $"{en}×{boy}");
        // Beyaz zeminli ürün fotoğrafının (dört yanı beyaz) kenarları kırpılmaz
        using (var bmp = new SKBitmap(600, 600))
        {
            using (var c = new SKCanvas(bmp)) { c.Clear(SKColors.White); using var p = new SKPaint { Color = SKColors.DarkGreen }; c.DrawRect(200, 200, 200, 200, p); }
            File.WriteAllBytes(yol, Resim.Jpeg(bmp, 95));
        }
        (en, boy) = Dolu(Satis.ButonResmi(yol));
        Assert.True(en is >= 38 and <= 46 && boy is >= 38 and <= 46, $"{en}×{boy}");
    }
}
