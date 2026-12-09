using UrunMotor;
using Xunit;

namespace Motor.Tests;

/// <summary>v4.2: alaka puanı, temizlik, şifreli günlük ve müzik indirici yardımcıları.</summary>
public class AlakaTestleri
{
    static Dictionary<string, string> R(string baslik, string sayfa, string resim = "https://site.com/a.jpg", string w = "", string h = "") =>
        new() { ["title"] = baslik, ["url"] = sayfa, ["image"] = resim, ["width"] = w, ["height"] = h };

    [Fact]
    public void AdKelimeleriEslesinceYuksekPuan()
    {
        var iyi = R("Tavuk Dürüm Tarifi", "https://www.lezzet.com.tr/tavuk-durum");
        var kotu = R("Akşam yemeği", "https://www.site.com/yemek");
        Assert.True(Arama.AlakaPuani(iyi, "Tavuk Dürüm") > Arama.AlakaPuani(kotu, "Tavuk Dürüm"));
        Assert.Equal(4, Arama.AlakaPuani(iyi, "Tavuk Dürüm"));
    }

    [Fact]
    public void TurkceKarakterlerSadelesir()
    {
        // "Çiğ Köfte" ↔ "cig-kofte" adresi
        Assert.Equal(4, Arama.AlakaPuani(R("", "https://x.com/cig-kofte-durum"), "Çiğ Köfte"));
    }

    [Fact]
    public void StokSiteleriCezaAlir()
    {
        var foto = R("Lahmacun", "https://www.yemek.com/lahmacun");
        foreach (var site in new[] { "https://www.shutterstock.com/image-photo/lahmacun", "https://www.istockphoto.com/photo/lahmacun",
                     "https://www.freepik.com/free-photo/lahmacun", "https://pngtree.com/so/lahmacun", "https://www.dreamstime.com/lahmacun" })
            Assert.True(Arama.AlakaPuani(R("Lahmacun", site), "Lahmacun") <= Arama.AlakaPuani(foto, "Lahmacun") - 4, site);
    }

    [Fact]
    public void LogoVektorKelimeleriCezaAlir()
    {
        var a = Arama.AlakaPuani(R("Kola", "https://x.com/kola"), "Kola");
        Assert.True(Arama.AlakaPuani(R("Kola logo vector icon", "https://x.com/kola"), "Kola") < a);
        Assert.True(Arama.AlakaPuani(R("Kola PNG transparent", "https://x.com/kola"), "Kola") < a);
    }

    [Fact]
    public void KareVeBuyukResimTercihEdilir()
    {
        var kare = R("Ayran", "https://x.com/ayran", w: "800", h: "800");
        var uzun = R("Ayran", "https://x.com/ayran", w: "1600", h: "400");
        var kucuk = R("Ayran", "https://x.com/ayran", w: "120", h: "120");
        var boyutsuz = R("Ayran", "https://x.com/ayran");
        Assert.True(Arama.AlakaPuani(kare, "Ayran") > Arama.AlakaPuani(boyutsuz, "Ayran"));
        Assert.True(Arama.AlakaPuani(boyutsuz, "Ayran") > Arama.AlakaPuani(kucuk, "Ayran"));
        Assert.True(Arama.AlakaPuani(kare, "Ayran") > Arama.AlakaPuani(uzun, "Ayran"));
    }

    [Fact]
    public void IkinciSorguYemegeGoreDegisir()
    {
        Assert.Equal("adana kebap porsiyon", Arama.IkinciSorgu("adana kebap", true));
        Assert.Equal("adana kebap porsiyon tabak", Arama.IkinciSorgu("adana kebap porsiyon", true));
        Assert.Equal("domates ürün", Arama.IkinciSorgu("domates", false));
    }

    [Fact]
    public void BosVeEksikAlanlardaPatlamaz()
    {
        Assert.Equal(0, Arama.AlakaPuani(new Dictionary<string, string>(), ""));
        Assert.True(Arama.AlakaPuani(new Dictionary<string, string> { ["title"] = null }, "Su") <= 0);
    }
}

[Collection("Statik")]
public class TemizlikTestleri
{
    static string GeciciKlasor()
    {
        var k = Path.Combine(Path.GetTempPath(), "temizlik_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(k);
        return k;
    }

    [Fact]
    public void FirmaCiktilariListelenirCanliDbVeYanDosyalarListelenmez()
    {
        var kok = GeciciKlasor();
        try
        {
            var firmalar = Path.Combine(kok, "Firmalar");
            var kutuphane = Path.Combine(kok, "Urun_Resimleri");
            var gecici = Path.Combine(kok, "temp");
            var a = Path.Combine(firmalar, "Eski Firma");
            var b = Path.Combine(firmalar, "Acik Pro");
            foreach (var d in new[] { a, b, kutuphane, gecici, Path.Combine(a, "product-images") }) Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(a, "db_siparismatik.sql"), "x");
            File.WriteAllText(Path.Combine(a, "siparismatik.db"), "x");
            File.WriteAllText(Path.Combine(a, "siparismatik.db.yedek_20261201_101010"), "x");
            File.WriteAllText(Path.Combine(a, "siparismatik.db.yedek-20261208-101010"), "x");
            File.WriteAllText(Path.Combine(a, "product-images", "1.jpg"), "xx");
            // Açık / canlı veritabanı: yanında -wal / -shm var
            File.WriteAllText(Path.Combine(b, "siparismatik.db"), "x");
            File.WriteAllText(Path.Combine(b, "siparismatik.db-wal"), "x");
            File.WriteAllText(Path.Combine(b, "siparismatik.db-shm"), "x");
            File.WriteAllText(Path.Combine(b, "siparismatik.db-journal"), "x");
            File.WriteAllText(Path.Combine(kutuphane, ".kullanilan_resimler.json"), "{}");
            Directory.CreateDirectory(Path.Combine(gecici, "menu_pdf_0123abcd"));
            Directory.CreateDirectory(Path.Combine(gecici, "menu_0123456789"));
            Directory.CreateDirectory(Path.Combine(gecici, "menu_baska_klasor"));

            var liste = Temizlik.Tara(firmalar, kutuphane, gecici);
            var adlar = liste.Select(o => Path.GetFileName(o.Yol)).ToList();
            Assert.Contains("db_siparismatik.sql", adlar);
            Assert.Contains("product-images", adlar);
            Assert.Contains("menu_pdf_0123abcd", adlar);
            Assert.Contains("menu_0123456789", adlar);
            Assert.DoesNotContain("menu_baska_klasor", adlar);
            Assert.DoesNotContain(liste, o => o.Yol.EndsWith("-wal") || o.Yol.EndsWith("-shm") || o.Yol.EndsWith("-journal"));
            Assert.DoesNotContain(liste, o => o.Yol.Contains(".yedek"));
            Assert.DoesNotContain(liste, o => o.Yol == Path.Combine(b, "siparismatik.db"));   // canlı db
            Assert.Contains(liste, o => o.Yol == Path.Combine(a, "siparismatik.db") && o.Tur == "pro_db" && o.Firma == "Eski Firma");
            Assert.DoesNotContain(liste, o => o.Yol.StartsWith(kutuphane));
        }
        finally { try { Directory.Delete(kok, true); } catch { } }
    }

    [Fact]
    public void ProVeriKlasoruVeKutuphaneHicListelenmez()
    {
        var kok = GeciciKlasor();
        try
        {
            // Firma çıktıları yanlışlıkla Pro'nun veri klasörüne ya da kütüphanenin içine ayarlanmış olsa bile
            var pro = Path.Combine(kok, "siparismatik-pro");
            Directory.CreateDirectory(Path.Combine(pro, "Firma"));
            File.WriteAllText(Path.Combine(pro, "Firma", "siparismatik.db"), "x");
            Assert.Empty(Temizlik.Tara(pro, "", Path.Combine(kok, "yok")));
            Assert.True(Temizlik.Korunan(Path.Combine(pro, "siparismatik.db")));

            var kutuphane = Path.Combine(kok, "Urun_Resimleri");
            Directory.CreateDirectory(Path.Combine(kutuphane, "Icecekler"));
            File.WriteAllText(Path.Combine(kutuphane, "Icecekler", "liste.txt"), "x");
            Assert.Empty(Temizlik.Tara(kutuphane, kutuphane, Path.Combine(kok, "yok")));
        }
        finally { try { Directory.Delete(kok, true); } catch { } }
    }

    [Fact]
    public void YalnizcaTaramadakiYollarSilinir()
    {
        var kok = GeciciKlasor();
        try
        {
            var firmalar = Path.Combine(kok, "Firmalar");
            var a = Path.Combine(firmalar, "Firma A");
            Directory.CreateDirectory(a);
            var sql = Path.Combine(a, "db.sql");
            var wal = Path.Combine(a, "x.db-wal");
            var disari = Path.Combine(kok, "onemli.txt");
            File.WriteAllText(sql, "x"); File.WriteAllText(wal, "x"); File.WriteAllText(disari, "x");
            var r = Temizlik.Yap(new[] { sql, wal, disari }, firmalar, "", Path.Combine(kok, "yok"));
            if (!OperatingSystem.IsWindows()) Assert.False(File.Exists(sql));
            Assert.True(File.Exists(wal));
            Assert.True(File.Exists(disari));
            Assert.Equal(2, r.Hatali.Count);
        }
        finally { try { Directory.Delete(kok, true); } catch { } }
    }
}

[Collection("Statik")]
public class GunlukTestleri
{
    [Fact]
    public void SifreleCozGidisDonus()
    {
        foreach (var m in new[] { "", "Merhaba", "Türkçe: ığüşöç İĞÜŞÖÇ ✓ ♪", new string('x', 5000) })
        {
            var s = Gunluk.Sifrele(m);
            Assert.DoesNotContain("Merhaba", s);
            Assert.Equal(m, Gunluk.Coz(s));
        }
        Assert.NotEqual(Gunluk.Sifrele("aynı"), Gunluk.Sifrele("aynı"));   // her satır ayrı nonce
    }

    [Fact]
    public void BozukSatirCozulmez()
    {
        var s = Gunluk.Sifrele("deneme");
        var b = Convert.FromBase64String(s);
        b[^1] ^= 0xff;
        Assert.Null(Gunluk.Coz(Convert.ToBase64String(b)));
        Assert.Null(Gunluk.Coz("bu base64 değil"));
    }

    [Fact]
    public void AnahtarlarMaskelenir()
    {
        Gunluk.GizliEkle("benim-ozel-anahtarim-123");
        var m = Gunluk.Maskele("Gemini AIzaSyA1234567890abcdefghijklmnopqrst Groq gsk_ABCDEFGHIJKLMNOPQRSTUVWX12 key=abcdef1234567890 benim-ozel-anahtarim-123");
        Assert.DoesNotContain("AIzaSy", m);
        Assert.DoesNotContain("gsk_ABC", m);
        Assert.DoesNotContain("abcdef1234567890", m);
        Assert.DoesNotContain("benim-ozel", m);
        Assert.Contains("Gemini", m);
    }

    [Fact]
    public void DosyayaYazOkuVeEskileriSil()
    {
        var eski = Gunluk.Klasor;
        var k = Path.Combine(Path.GetTempPath(), "gunluk_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            Gunluk.Klasor = k;
            Directory.CreateDirectory(k);
            var cokEski = Path.Combine(k, DateTime.Now.AddDays(-45).ToString("yyyy-MM-dd") + Gunluk.Uzanti);
            var yeni = Path.Combine(k, DateTime.Now.AddDays(-3).ToString("yyyy-MM-dd") + Gunluk.Uzanti);
            File.WriteAllText(cokEski, ""); File.WriteAllText(yeni, "");
            Gunluk.Yaz("birinci satır AIzaSyA1234567890abcdefghijklmnopqrst");
            Gunluk.Yaz("ikinci satır");
            var dosya = Gunluk.DosyaYolu(DateTime.Now);
            var ham = File.ReadAllText(dosya);
            Assert.DoesNotContain("birinci", ham);
            var duz = Gunluk.DosyaCoz(dosya);
            Assert.Contains("birinci satır", duz);
            Assert.Contains("ikinci satır", duz);
            Assert.DoesNotContain("AIzaSy", duz);
            Assert.False(File.Exists(cokEski));
            Assert.True(File.Exists(yeni));
            Assert.Contains(DateTime.Now.ToString("yyyy-MM-dd"), Gunluk.Gunler());
        }
        finally { Gunluk.Klasor = eski; try { Directory.Delete(k, true); } catch { } }
    }
}

public class MuzikTestleri
{
    [Fact]
    public void IstenmeyenSurumlerElenir()
    {
        Assert.True(Muzik.IstenmeyenSurum("Tarkan - Kuzu Kuzu (Live)"));
        Assert.True(Muzik.IstenmeyenSurum("Tarkan - Kuzu Kuzu Remix 2024"));
        Assert.True(Muzik.IstenmeyenSurum("Sezen Aksu 1 Saat Kesintisiz"));
        Assert.True(Muzik.IstenmeyenSurum("Müslüm Gürses Canlı"));
        Assert.False(Muzik.IstenmeyenSurum("Tarkan - Kuzu Kuzu (Official Video)"));
        // Kullanıcı özellikle remix aradıysa elenmez
        Assert.False(Muzik.IstenmeyenSurum("Tarkan - Kuzu Kuzu Remix", "tarkan kuzu kuzu remix"));
    }

    [Fact]
    public void SureSiniri()
    {
        Assert.True(Muzik.SureUygun(200));
        Assert.True(Muzik.SureUygun(null));
        Assert.False(Muzik.SureUygun(30));
        Assert.False(Muzik.SureUygun(3600));
    }

    [Fact]
    public void IsimTemizlenirVeSanatciAyrilir()
    {
        Assert.Equal("Tarkan - Kuzu Kuzu", Muzik.IsimTemizle("Tarkan - Kuzu Kuzu (Official Video) 4K"));
        Assert.Equal(("Tarkan", "Kuzu Kuzu"), Muzik.SanatciBaslik("Tarkan - Kuzu Kuzu (Official Video)", "TarkanVEVO"));
        Assert.Equal(("Sezen Aksu", "Firuze"), Muzik.SanatciBaslik("Firuze", "Sezen Aksu - Topic"));
        Assert.Equal(("Tarkan", "Şımarık"), Muzik.SanatciBaslik("Tarkan - Şımarık", "kanal", "Tarkan"));
    }

    [Fact]
    public void MukerrerAnahtariAyniSarkiyiYakalar()
    {
        Assert.Equal(Muzik.SarkiAnahtari("Kuzu Kuzu (Official Video)"), Muzik.SarkiAnahtari("KUZU KUZU [Lyrics]"));
        Assert.Equal(Muzik.DosyaAnahtari("Tarkan", "Şımarık"), Muzik.DosyaAnahtari("TARKAN", "Simarik (Official Audio)"));
        var k = Path.Combine(Path.GetTempPath(), "muzik_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(k, "Tarkan"));
            File.WriteAllText(Path.Combine(k, "Tarkan", "Tarkan - Şımarık.mp3"), "");
            File.WriteAllText(Path.Combine(k, "Tarkan", "Dudu.mp3"), "");   // eski programın dosyası
            var m = Muzik.MevcutAnahtarlar(k);
            Assert.Contains(Muzik.DosyaAnahtari("Tarkan", "Şımarık"), m);
            Assert.Contains(Muzik.DosyaAnahtari("Tarkan", "Dudu"), m);
        }
        finally { try { Directory.Delete(k, true); } catch { } }
    }

    [Fact]
    public void GuvenliDosyaAdi()
    {
        Assert.Equal("AC DC - Back In Black", Muzik.GuvenliAd("AC/DC - Back In Black"));
        Assert.Equal("a b", Muzik.GuvenliAd("a:*?\"<>|b."));
        Assert.Equal("adsiz", Muzik.GuvenliAd("..."));
    }

    [Fact]
    public void IlerlemeSatiriOkunur()
    {
        Assert.Equal(42.5, Muzik.IlerlemeAyikla("[download]  42.5% of    3.20MiB at  1.00MiB/s ETA 00:02"));
        Assert.Equal(100, Muzik.IlerlemeAyikla("[download] 100% of 3.20MiB in 00:00:03"));
        Assert.Null(Muzik.IlerlemeAyikla("[ExtractAudio] Destination: a.mp3"));
    }

    [Fact]
    public void SpotifyBaglantilariTaninir()
    {
        Assert.Equal(("playlist", "37i9dQZF1DXcBWIGoYBM5M"), Muzik.SpotifyLinki("https://open.spotify.com/playlist/37i9dQZF1DXcBWIGoYBM5M?si=abc"));
        Assert.Equal(("album", "1A2B3C"), Muzik.SpotifyLinki("https://open.spotify.com/intl-tr/album/1A2B3C"));
        Assert.Equal(("track", "XyZ"), Muzik.SpotifyLinki("spotify:track:XyZ"));
        Assert.Null(Muzik.SpotifyLinki("https://youtube.com/watch?v=1"));
    }

    [Fact]
    public void SpotifyEmbedSayfasiCozulur()
    {
        const string html = """
            <html><head></head><body><script id="__NEXT_DATA__" type="application/json">
            {"props":{"pageProps":{"state":{"data":{"entity":{"type":"playlist","name":"Türkçe Pop","trackList":[
              {"uri":"spotify:track:1","title":"Kuzu Kuzu","subtitle":"Tarkan","duration":215000},
              {"uri":"spotify:track:2","title":"Firuze","subtitle":"Sezen Aksu, Başka Biri","duration":250000}
            ]}}}}}}
            </script></body></html>
            """;
        var (ad, parcalar) = Muzik.SpotifyCoz(html);
        Assert.Equal("Türkçe Pop", ad);
        Assert.Equal(2, parcalar.Count);
        Assert.Equal(("Tarkan", "Kuzu Kuzu"), parcalar[0]);
        Assert.Equal("Sezen Aksu, Başka Biri", parcalar[1].sanatci);

        const string tek = """<script id="__NEXT_DATA__" type="application/json">{"props":{"pageProps":{"state":{"data":{"entity":{"type":"track","name":"Şımarık","artists":[{"name":"Tarkan"}]}}}}}}</script>""";
        var (_, p2) = Muzik.SpotifyCoz(tek);
        Assert.Equal(("Tarkan", "Şımarık"), p2.Single());
    }

    [Fact]
    public void DuzListeTemizlenir()
    {
        var l = Muzik.DuzListe("1. Tarkan • Kuzu Kuzu\n3:35\nE\nSezen Aksu - Firuze\nSezen Aksu - Firuze\n\nhttps://open.spotify.com/episode/1");
        Assert.Equal(new List<string> { "Tarkan - Kuzu Kuzu", "Sezen Aksu - Firuze" }, l);
    }

    [Fact]
    public void SecimFiltreVeMukerrerUygular()
    {
        var k = new[]
        {
            new System.Text.Json.Nodes.JsonObject { ["title"] = "Tarkan - Dudu (Official Video)", ["duration"] = 240 },
            new System.Text.Json.Nodes.JsonObject { ["title"] = "Tarkan - Dudu [Lyrics]", ["duration"] = 240 },
            new System.Text.Json.Nodes.JsonObject { ["title"] = "Tarkan - Dudu Live", ["duration"] = 240 },
            new System.Text.Json.Nodes.JsonObject { ["title"] = "Tarkan Full Album", ["duration"] = 3600 },
            new System.Text.Json.Nodes.JsonObject { ["title"] = "Tarkan - Şımarık", ["duration"] = 230 },
        };
        var s = Muzik.Sec(k, "Tarkan", 10);
        Assert.Equal(new[] { "Tarkan - Dudu (Official Video)", "Tarkan - Şımarık" }, s.Select(x => x["title"].GetValue<string>()).ToArray());
    }
}
