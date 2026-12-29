using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using UrunMotor;
using Xunit;

namespace Motor.Tests;

/// <summary>Ek testler (3/3): yapay zekâ yardımcıları, alaka puanı, şifreli günlük, temizlik, müzik yardımcıları, motor süreci.</summary>
public class YapayYardimciTestleri
{
    [Fact]
    public void JsonCozCitliVeBozukCevaplar()
    {
        Assert.Equal(1, Yapay.JsonCoz("```json\n{\"urunler\":[], \"a\": 1}\n```")["a"].GetValue<int>());
        Assert.Equal(1, Yapay.JsonCoz("```JSON\n{\"a\": 1}\n```")["a"].GetValue<int>());
        Assert.Equal(1, Yapay.JsonCoz("```\n{\"a\": 1}\n```")["a"].GetValue<int>());
        Assert.Equal(1, Yapay.JsonCoz("Tabii! İşte menü:\n```json\n{\"a\": 1}\n```\nBaşka bir şey?")["a"].GetValue<int>());
        var s = Yapay.JsonCoz("{\"a\": [1, 2, ], \"b\": {\"c\": \"Döner\",},}");
        Assert.Equal(2, s["a"].AsArray().Count);
        Assert.Equal("Döner", s["b"]["c"].GetValue<string>());
        Assert.Equal(2, Yapay.JsonCoz("  [1, 2]  ").AsArray().Count);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Üzgünüm, menüyü okuyamadım.")]
    [InlineData("{\"urunler\": [{\"ad\": \"Kola\"")]
    [InlineData("{\"a\": 1} ve {\"b\": 2}")]
    [InlineData("```json\n{\"a\": tamam}\n```")]
    public void JsonCozOkunamayanCevaptaHataMesaji(string cevap)
    {
        Assert.Throws<HataMesaji>(() => Yapay.JsonCoz(cevap));
        Assert.Throws<HataMesaji>(() => Yapay.JsonCoz(null));
    }

    [Fact]
    public void GroqCiktiSinirlari()
    {
        foreach (var maks in new[] { 1, 100, 511, 512, 513, 1024, 6000, 8000 })
        {
            int onceki = int.MaxValue;
            for (int girdi = 0; girdi <= 20000; girdi += 250)
            {
                int c = Yapay.GroqCikti(girdi, maks);
                Assert.InRange(c, Math.Min(512, maks), maks);
                Assert.True(c <= onceki, $"girdi arttıkça çıktı artmamalı ({girdi}, {maks})");
                if (maks >= 512 && 7700 - girdi >= 512) Assert.True(girdi + c <= 7700, $"dakika sınırı aşıldı ({girdi}, {maks})");
                onceki = c;
            }
        }
    }

    [Fact]
    public void JetonVeListeKisaltma()
    {
        Assert.Equal(0, Yapay.JetonTahmini(null));
        Assert.Equal(0, Yapay.JetonTahmini(""));
        Assert.Equal(2, Yapay.JetonTahmini("abc"));
        Assert.Equal("", Yapay.ListeKisalt(null, 5));
        Assert.Equal("kısa", Yapay.ListeKisalt("kısa", 10));
        Assert.Equal("abcde", Yapay.ListeKisalt("abcdefghij\nk", 5));
        var uzun = string.Join("\n", Enumerable.Range(1, 400).Select(i => $"Ürün {i} | ürün {i} | {i}"));
        var k = Yapay.ListeKisalt(uzun, 1000);
        Assert.True(k.Length <= 1000);
        Assert.StartsWith(k, uzun);
        Assert.True(uzun[k.Length] == '\n', "satır ortasından kesilmemeli");
        Assert.Equal(TimeSpan.Zero, Yapay.GroqBekleme(new List<(DateTime, int)>(), DateTime.UtcNow, 7000));
    }

    [Fact]
    public void SayfaBirlestirmeTurkceHarfVeFiyatDoldurma()
    {
        var s1 = JsonNode.Parse("""
            {"urunler":[{"kategori":"İÇECEKLER","tip":"Sadece Yemek","ad":"IŞIKLI KOLA","fiyat":"","resim":{"sayfa":1,"kutu":[1,2,3,4]}},
                        {"kategori":"Tatlılar","tip":"Sadece Yemek","ad":"Künefe","fiyat":100},
                        {"kategori":"Tatlılar","tip":"Sadece Yemek","ad":"   "},
                        "bozuk"],
             "odeme":[" Sodexo ","SODEXO","","Multinet"],"farklar":["x"]}
            """);
        var s2 = JsonNode.Parse("""
            {"urunler":[{"kategori":"içecekler","tip":"sadece yemek","ad":"ışıklı kola","fiyat":45},
                        {"kategori":"TATLILAR","tip":"Sadece Yemek","ad":"KÜNEFE","fiyat":120,"porsiyonlar":[{"ad":"Duble","fiyat":180}]}],
             "odeme":["multinet","Ticket"]}
            """);
        var once = s1.ToJsonString();
        var b = Yapay.BrosurBirlestir(new JsonNode[] { s1, null, new JsonArray(1, 2), JsonValue.Create("x"), s2 });
        var u = b["urunler"].AsArray();
        Assert.Equal(2, u.Count);
        Assert.Equal("IŞIKLI KOLA", u[0]["ad"].GetValue<string>());
        Assert.Equal(45, u[0]["fiyat"].GetValue<double>());                 // boş fiyat sonraki sayfadan dolar
        Assert.Null(u[0]["resim"]);
        Assert.Equal(100, u[1]["fiyat"].GetValue<double>());                // dolu fiyat ezilmez
        Assert.Single(u[1]["porsiyonlar"].AsArray());                        // boş porsiyonlar doldurulur
        Assert.Equal(new[] { "Sodexo", "Multinet", "Ticket" }, b["odeme"].AsArray().Select(x => x.GetValue<string>()).ToArray());
        Assert.Empty(b["farklar"].AsArray());
        Assert.Equal(once, s1.ToJsonString());                               // girdi değiştirilmez
        Assert.Empty(Yapay.BrosurBirlestir(Array.Empty<JsonNode>())["urunler"].AsArray());
    }
}

public class AlakaPuaniTestleri
{
    static Dictionary<string, string> R(string baslik, string sayfa = "https://x.com/a", string resim = "https://x.com/a.jpg", string w = "", string h = "", string kaynak = "") =>
        new() { ["title"] = baslik, ["url"] = sayfa, ["image"] = resim, ["width"] = w, ["height"] = h, ["source"] = kaynak };

    [Theory]
    [InlineData("Tavuk dürüm tarifi", "Tavuk Şiş Dürüm", 3)]   // 2/3 kelime
    [InlineData("Tavuk sote", "Tavuk Şiş Dürüm", 1)]           // 1/3
    [InlineData("Lahmacun", "Tavuk Şiş Dürüm", 0)]
    [InlineData("ÇİĞ KÖFTE DÜRÜM", "çiğ köfte", 4)]            // Türkçe büyük harf
    [InlineData("Ev yapımı burgerler", "Burger", 4)]            // Türkçe ek
    [InlineData("Ayran", "Ayran ve Su 1 lt", 4)]                // kısa / dolgu kelimeler sayılmaz
    [InlineData("Logolu bardak", "Logolu Bardak", 4)]           // "logo" kelime olarak geçmiyor
    public void KelimeOrtakligi(string baslik, string ad, int beklenen) => Assert.Equal(beklenen, Arama.AlakaPuani(R(baslik), ad));

    [Fact]
    public void StokSiteResimVeKaynakAdresindeDeCezaAlir()
    {
        var temiz = Arama.AlakaPuani(R("Lahmacun"), "Lahmacun");
        Assert.Equal(temiz - 4, Arama.AlakaPuani(R("Lahmacun", resim: "https://image.shutterstock.com/x/lahmacun.jpg"), "Lahmacun"));
        Assert.Equal(temiz - 4, Arama.AlakaPuani(R("Lahmacun", kaynak: "Pixabay.com"), "Lahmacun"));
        Assert.Equal(temiz - 4, Arama.AlakaPuani(R("Lahmacun", sayfa: "https://STOCK.ADOBE.COM/tr/lahmacun"), "Lahmacun"));
    }

    [Fact]
    public void StokKelimeCezasiEnFazla2()
    {
        Assert.Equal(3, Arama.AlakaPuani(R("Kola logo"), "Kola"));
        Assert.Equal(2, Arama.AlakaPuani(R("Kola logo vector icon png transparent"), "Kola"));
        Assert.Equal(2, Arama.AlakaPuani(R("KOLA VEKTÖR ÇİZİM"), "Kola"));   // Türkçe karşılıklar
        Assert.Equal(3, Arama.AlakaPuani(R("Kola İKON"), "Kola"));
        Assert.Equal(3, Arama.AlakaPuani(R("Kola stock photo"), "Kola"));
    }

    [Theory]
    [InlineData("800", "800", 6)]
    [InlineData("300", "300", 6)]
    [InlineData("299", "299", 2)]
    [InlineData("1000", "700", 5)]
    [InlineData("1600", "400", 4)]
    [InlineData("800px", "800px", 6)]
    [InlineData("", "800", 4)]
    public void ResimBoyutu(string w, string h, int beklenen) => Assert.Equal(beklenen, Arama.AlakaPuani(R("Ayran", w: w, h: h), "Ayran"));

    [Fact]
    public void CezalarToplanir()
    {
        var r = R("Ayran logo vector", resim: "https://www.freepik.com/ayran.png", w: "100", h: "100");
        Assert.Equal(4 - 4 - 2 - 2, Arama.AlakaPuani(r, "Ayran"));
        Assert.Equal(0, Arama.AlakaPuani(null, "Ayran"));
    }
}

public class GunlukUyumTestleri
{
    // arayuz/gunluk.js sifrele() ile üretilmiş satır (sentetik metin)
    const string JsSatiri = "iQY5kwGk4K9lqjCgFWIkEYQdsHTp27THOUdLZ9orAnPUtfo9U8ZwgdiyfbBNbd4T853DOVXwRLPULOXYZaNtZkBAMT9vPXhYvCz2sgvyo0Y0LDSW5a2tw7WmwdWu";

    [Fact]
    public void ArayuzunYazdigiSatirCozulur() =>
        Assert.Equal("12:34:56 [arayuz] Arayüz satırı: Çiğ Köfte ✓ İĞÜŞÖÇ", Gunluk.Coz(JsSatiri));

    [Theory]
    [InlineData("Bearer abcdefghijklmnop.qr", "Bearer ***")]
    [InlineData("api_key=\"ABCDEFGHIJKL1234\"", "api_key=\"***\"")]
    [InlineData("x AIzaSyA1234567890abcdefghijklmnopqrst y", "x *** y")]
    [InlineData("gsk_ABCDEFGHIJKLMNOPQRSTUVWX12", "***")]
    [InlineData("sk-proj-abcdefghijklmnop1234", "***")]
    [InlineData("token: abc.def-ghi_jkl", "token: ***")]
    [InlineData("uzun 0123456789abcdef0123456789ABCDEF son", "uzun *** son")]
    [InlineData("Tavuk Döner 150 TL, 12 ürün", "Tavuk Döner 150 TL, 12 ürün")]
    public void MaskelemeArayuzleAyni(string girdi, string jsCiktisi) => Assert.Equal(jsCiktisi, Gunluk.Maskele(girdi));

    [Fact]
    public void KisaGizliKaydedilmezBosMetinDegismez()
    {
        Gunluk.GizliEkle("kısa12");
        Assert.Contains("kısa12", Gunluk.Maskele("kısa12 metin"));
        Assert.Equal("", Gunluk.Maskele(""));
        Assert.Equal("", Gunluk.Maskele(null));
        var gizli = "gz-" + Guid.NewGuid().ToString("N")[..10];
        Gunluk.GizliEkle("  " + gizli + "  ");
        Assert.Equal("anahtar *** bitti", Gunluk.Maskele($"anahtar {gizli} bitti"));
    }

    [Fact]
    public void DegistirilmisSatirCozulmez()
    {
        var s = Gunluk.Sifrele("deneme satırı");
        Assert.Equal("deneme satırı", Gunluk.Coz("  " + s + "\r\n"));
        foreach (var konum in new[] { 0, 12, 27 })                     // nonce, etiket
        {
            var b = Convert.FromBase64String(s);
            b[konum] ^= 0x01;
            Assert.Null(Gunluk.Coz(Convert.ToBase64String(b)));
        }
        Assert.Null(Gunluk.Coz(Convert.ToBase64String(new byte[20])));   // çok kısa
        Assert.Null(Gunluk.Coz(""));
    }

    [Fact]
    public void DosyaCozCrlfBosVeBozukSatirlar()
    {
        var k = Fx.GeciciKlasor();
        try
        {
            var yol = Path.Combine(k, "2026-01-01" + Gunluk.Uzanti);
            File.WriteAllText(yol, Gunluk.Sifrele("birinci") + "\r\n\r\n" + "bozuk-satır" + "\n" + JsSatiri + "\n" + Gunluk.Sifrele("çok\nsatırlı"), new UTF8Encoding(false));
            var satirlar = Gunluk.DosyaCoz(yol).Replace("\r\n", "\n").TrimEnd('\n').Split('\n');
            Assert.Equal(new[] { "birinci", "[çözülemeyen satır]", "12:34:56 [arayuz] Arayüz satırı: Çiğ Köfte ✓ İĞÜŞÖÇ", "çok", "satırlı" }, satirlar);
            Assert.DoesNotContain("birinci", File.ReadAllText(yol));
        }
        finally { Directory.Delete(k, true); }
    }
}

public class TemizlikKorumaTestleri
{
    static void Dosya(string yol) { Directory.CreateDirectory(Path.GetDirectoryName(yol)); File.WriteAllText(yol, "x"); }

    [Fact]
    public void YedekYanDosyaVeCanliDbHicListelenmez()
    {
        var kok = Fx.GeciciKlasor();
        try
        {
            var firmalar = Path.Combine(kok, "Firmalar");
            var a = Path.Combine(firmalar, "Firma A");
            foreach (var ad in new[] { "menu.sql", "menu.xlsx", "liste.txt", "notlar.docx", "kapali.db",
                         "menu.sql.yedek-20261201-101010", "menu.sql.yedek_20261201_101010", "siparismatik.db.YEDEK-20261201-101010",
                         "siparismatik.db.yedek-20261201-101010-wal", "x.db-wal", "x.db-shm", "x.db-journal", "Y.DB-WAL",
                         "canli.db", "canli.db-shm", "acik.db", "acik.db-journal" })
                Dosya(Path.Combine(a, ad));
            var liste = Temizlik.Tara(firmalar, Path.Combine(kok, "Urun_Resimleri"), Path.Combine(kok, "yok"));
            var adlar = liste.Select(o => Path.GetFileName(o.Yol)).OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.Equal(new[] { "kapali.db", "liste.txt", "menu.sql", "menu.xlsx" }, adlar);
            Assert.Equal("pro_db", liste.Single(o => o.Yol.EndsWith("kapali.db")).Tur);
            Assert.Equal("excel", liste.Single(o => o.Yol.EndsWith("menu.xlsx")).Tur);
            Assert.All(liste, o => Assert.Equal("Firma A", o.Firma));
            foreach (var ad in new[] { "canli.db", "acik.db", "x.db-wal", "menu.sql.yedek_20261201_101010" })
                Assert.True(Temizlik.Korunan(Path.Combine(a, ad)), ad);
        }
        finally { try { Directory.Delete(kok, true); } catch { } }
    }

    [Fact]
    public void KutuphaneFirmalarinIcindeOlsaBileListelenmez()
    {
        var kok = Fx.GeciciKlasor();
        try
        {
            var firmalar = Path.Combine(kok, "Firmalar");
            var kutuphane = Path.Combine(firmalar, "Urun_Resimleri");
            Dosya(Path.Combine(kutuphane, "liste.txt"));
            Dosya(Path.Combine(kutuphane, "Icecekler", "Ayran.jpg"));
            Dosya(Path.Combine(kutuphane, "product-images", "1.jpg"));
            // kütüphane bir firma klasörünün içindeyse o firma klasörü bütünüyle atlanır
            var b = Path.Combine(firmalar, "Firma B");
            Dosya(Path.Combine(b, "menu.sql"));
            Dosya(Path.Combine(b, "Urun_Resimleri", "liste.txt"));
            Dosya(Path.Combine(firmalar, "siparismatik-pro", "menu.sql"));
            Dosya(Path.Combine(firmalar, "Firma C", "menu.sql"));

            foreach (var kutuphaneYolu in new[] { kutuphane, kutuphane + Path.DirectorySeparatorChar })
            {
                var liste = Temizlik.Tara(firmalar, kutuphaneYolu, Path.Combine(kok, "yok"));
                Assert.DoesNotContain(liste, o => o.Yol.Contains("Urun_Resimleri"));
                Assert.DoesNotContain(liste, o => o.Yol.Contains("siparismatik-pro"));
                Assert.Equal(new[] { "Firma B", "Firma C" }, liste.Select(o => o.Firma).Distinct().ToArray());
            }
            var ic = Temizlik.Tara(firmalar, Path.Combine(b, "Urun_Resimleri"), Path.Combine(kok, "yok"));
            Assert.DoesNotContain(ic, o => o.Firma == "Firma B");
        }
        finally { try { Directory.Delete(kok, true); } catch { } }
    }

    [Fact]
    public async Task KutuphaneYoluVerilmeseDeUrunResimleriListelenmez()
    {
        var kok = Fx.GeciciKlasor();
        try
        {
            var firmalar = Path.Combine(kok, "Firmalar");
            Dosya(Path.Combine(firmalar, "Urun_Resimleri", "liste.txt"));
            Dosya(Path.Combine(firmalar, "Urun_Resimleri", "menu.xlsx"));
            var r = await Komutlar.Yurut("temizlik_tara", new JsonObject { ["firmalar"] = firmalar, ["gecici"] = Path.Combine(kok, "yok") }, new Is(1, CancellationToken.None));
            Assert.Empty(r["ogeler"].AsArray());
        }
        finally { try { Directory.Delete(kok, true); } catch { } }
    }

    [Fact]
    public async Task TaramaKomutuCevabi()
    {
        var kok = Fx.GeciciKlasor();
        try
        {
            var firmalar = Path.Combine(kok, "Firmalar");
            var gecici = Path.Combine(kok, "temp");
            Dosya(Path.Combine(firmalar, "Firma A", "menu.sql"));
            File.WriteAllText(Path.Combine(firmalar, "Firma A", "menu.sql"), "12345");
            Dosya(Path.Combine(firmalar, "Firma A", "siparismatik.db"));
            Dosya(Path.Combine(firmalar, "Firma A", "siparismatik.db-wal"));
            Dosya(Path.Combine(gecici, "menu_pdf_0123abcd", "s1.jpg"));
            Dosya(Path.Combine(gecici, "menu_0123456789", "a.txt"));
            Dosya(Path.Combine(gecici, "menu_pdf_0123abc", "s1.jpg"));       // 7 hane: program yapmaz
            Dosya(Path.Combine(gecici, "menu_012345678g", "a.txt"));
            Dosya(Path.Combine(gecici, "menu_pdf_deadbeef"));                // klasör değil, dosya
            var r = await Komutlar.Yurut("temizlik_tara", new JsonObject
            {
                ["firmalar"] = firmalar, ["cikti"] = Path.Combine(kok, "Urun_Resimleri"), ["gecici"] = gecici,
            }, new Is(1, CancellationToken.None));
            var ogeler = r["ogeler"].AsArray().Select(x => x.AsObject()).ToList();
            Assert.Equal(new[] { "gecici_pdf", "gecici_zip", "sql" }, ogeler.Select(o => o["tur"].GetValue<string>()).OrderBy(x => x).ToArray());
            Assert.All(ogeler, o =>
            {
                Assert.True(Path.IsPathRooted(o["path"].GetValue<string>()));
                Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}$", o["tarih"].GetValue<string>());
                Assert.NotNull(o["firma"]);
            });
            Assert.Equal(ogeler.Sum(o => o["boyut"].GetValue<long>()), r["toplam"].GetValue<long>());
            Assert.Equal(5, ogeler.Single(o => o["tur"].GetValue<string>() == "sql")["boyut"].GetValue<long>());
        }
        finally { try { Directory.Delete(kok, true); } catch { } }
    }
}

public class MuzikYardimciTestleri
{
    [Theory]
    [InlineData("Tarkan - Şımarık", "Tarkan - Şımarık")]
    [InlineData("a\tb\nc", "a b c")]
    [InlineData("  .gizli.  ", "gizli")]
    [InlineData("Sezen Aksu: Firuze / 1982?", "Sezen Aksu Firuze 1982")]
    [InlineData("", "adsiz")]
    [InlineData(null, "adsiz")]
    public void GuvenliAd(string girdi, string beklenen) => Assert.Equal(beklenen, Muzik.GuvenliAd(girdi));

    [Fact]
    public void UzunAdKisalir()
    {
        var a = Muzik.GuvenliAd(new string('x', 300));
        Assert.Equal(120, a.Length);
    }

    [Fact]
    public void KisalanAdNoktaylaBitmez()
    {
        var a = Muzik.GuvenliAd(new string('x', 119) + ". devam");
        Assert.False(a.EndsWith('.') || a.EndsWith(' '), a);
    }

    [Fact]
    public void AnahtarNormallestirme()
    {
        Assert.Equal(Muzik.SarkiAnahtari("İSTANBUL"), Muzik.SarkiAnahtari("istanbul"));
        Assert.Equal(Muzik.SarkiAnahtari("Istanbul"), Muzik.SarkiAnahtari("ıstanbul"));
        Assert.Equal(Muzik.SarkiAnahtari("Dudu"), Muzik.SarkiAnahtari("DUDU (Lyric Video) [4K]"));
        Assert.Equal(Muzik.DosyaAnahtari("Sezen Aksu", "Gülümse"), Muzik.DosyaAnahtari("SEZEN AKSU", "Gulumse (Official Audio)"));
        Assert.NotEqual(Muzik.DosyaAnahtari("Tarkan", "Dudu"), Muzik.DosyaAnahtari("Tarkan", "Şımarık"));
        Assert.NotEqual(Muzik.DosyaAnahtari("Tarkan", "Dudu"), Muzik.DosyaAnahtari("Sezen Aksu", "Dudu"));
        Assert.Matches("^[a-z0-9]+$", Muzik.DosyaAnahtari("Çağan Şengül", "Ölürüm Sana!"));
    }

    [Theory]
    [InlineData("[download]   0.0% of ~  5.00MiB at  Unknown B/s ETA Unknown", 0.0)]
    [InlineData("[download] 100% of    3.20MiB in 00:00:01 at 2.50MiB/s", 100.0)]
    [InlineData("[download]  12.3% of 10.00MiB at  1.00MiB/s ETA 00:09 (frag 3/20)", 12.3)]
    [InlineData("[download]   7% of 1.00MiB", 7.0)]
    public void IlerlemeYuzdesi(string satir, double yuzde) => Assert.Equal(yuzde, Muzik.IlerlemeAyikla(satir));

    [Theory]
    [InlineData("[download] Destination: Tarkan - Dudu.webm")]
    [InlineData("[download] Tarkan - Dudu.mp3 has already been downloaded")]
    [InlineData("[ExtractAudio] 50%")]
    [InlineData("")]
    [InlineData(null)]
    public void IlerlemeOlmayanSatir(string satir) => Assert.Null(Muzik.IlerlemeAyikla(satir));

    [Fact]
    public void SpotifyFixtureCozulur()
    {
        var (ad, parcalar) = Muzik.SpotifyCoz(File.ReadAllText(Fx.Yol("spotify_embed.html"), Encoding.UTF8));
        Assert.Equal("Test Listesi – Yol", ad);
        Assert.Equal(new List<(string, string)>
        {
            ("Sezen Aksu", "Gülümse"), ("Tarkan", "Kuzu Kuzu"), ("Ezginin Günlüğü", "Yalnızlık Senfoni"), ("Sanatçı A, Sanatçı B", "Ortak Şarkı"),
        }, parcalar);
    }

    [Fact]
    public void SpotifyBosVeBozukSayfa()
    {
        Assert.Throws<HataMesaji>(() => Muzik.SpotifyCoz("<html><body>giriş yapın</body></html>"));
        Assert.Throws<HataMesaji>(() => Muzik.SpotifyCoz(null));
        Assert.Throws<HataMesaji>(() => Muzik.SpotifyCoz("""<script id="__NEXT_DATA__" type="application/json">{"props": bozuk</script>"""));
        var (ad, p) = Muzik.SpotifyCoz("""<script id="__NEXT_DATA__">{"props":{"entity":{"type":"playlist","name":"Boş Liste","trackList":[]}}}</script>""");
        Assert.Equal("Boş Liste", ad);
        Assert.Empty(p);
    }

    [Fact]
    public void SecimGercekYtDlpJsonuyla()
    {
        var kayitlar = JsonNode.Parse("""
            [{"title":"Tarkan - Dudu (Official Video)","duration":240},
             {"title":"[Private video]","duration":null},
             {"title":"Tarkan - Dudu (Lyrics)","duration":241.5},
             {"title":"Tarkan - Kış Güneşi","duration":30},
             {"title":"Tarkan - Şımarık (Live)","duration":250},
             {"title":"Tarkan - Hüp","duration":200},
             {"title":"Tarkan - Kuzu Kuzu","duration":220}]
            """).AsArray().Select(x => x.AsObject()).ToList();
        string[] B(List<JsonObject> l) => l.Select(x => x["title"].GetValue<string>()).ToArray();
        Assert.Equal(new[] { "Tarkan - Dudu (Official Video)", "Tarkan - Hüp" }, B(Muzik.Sec(kayitlar, "Tarkan", 2)));
        Assert.Equal(new[] { "Tarkan - Dudu (Official Video)", "Tarkan - Kış Güneşi", "Tarkan - Şımarık (Live)", "Tarkan - Hüp", "Tarkan - Kuzu Kuzu" },
            B(Muzik.Sec(kayitlar, "Tarkan", 10, filtre: false)));
        Assert.True(Muzik.IstenmeyenSurum("TARKAN - DUDU CANLI"));
        Assert.False(Muzik.IstenmeyenSurum("Tarkan Canlı", "tarkan canlı performans"));
    }
}

public class MotorSurecTestleri
{
    static string DotnetYolu()
    {
        var ortam = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (!string.IsNullOrEmpty(ortam) && File.Exists(ortam)) return ortam;
        var kok = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
        var exe = Path.Combine(kok, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        return File.Exists(exe) ? exe : "dotnet";
    }

    static ProcessStartInfo Baslat(string logKlasoru, params string[] ekArg)
    {
        var b = AppContext.BaseDirectory;
        var rc = Path.Combine(b, "Motor.runtimeconfig.json");
        var deps = Path.Combine(b, "Motor.deps.json");
        if (!File.Exists(rc)) { rc = Path.Combine(b, "Motor.Tests.runtimeconfig.json"); deps = Path.Combine(b, "Motor.Tests.deps.json"); }
        var si = new ProcessStartInfo(DotnetYolu())
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8, StandardInputEncoding = new UTF8Encoding(false), WorkingDirectory = b,
        };
        foreach (var a in new[] { "exec", "--runtimeconfig", rc }) si.ArgumentList.Add(a);
        if (File.Exists(deps)) { si.ArgumentList.Add("--depsfile"); si.ArgumentList.Add(deps); }
        si.ArgumentList.Add(Path.Combine(b, "Motor.dll"));
        foreach (var a in ekArg) si.ArgumentList.Add(a);
        si.Environment["LOG_KLASORU"] = logKlasoru;
        si.Environment["URUN_YEREL_KOK"] = Path.Combine(logKlasoru, "yerel");      // uygulama anahtarı da denemeye özel
        si.Environment.Remove("MOTOR_BEKLE");
        return si;
    }

    /// <summary>Günlük, onu yazan bilgisayarın / kullanıcının anahtarıyla şifrelidir: programın kendi log_coz komutuyla okunur.</summary>
    static async Task<string> GunlukCoz(string logKlasoru, string dosya)
    {
        using var p = Process.Start(Baslat(logKlasoru));
        await p.StandardInput.WriteLineAsync(new JsonObject { ["id"] = 1, ["komut"] = "log_coz", ["arg"] = new JsonObject { ["dosya"] = dosya } }.ToJsonString());
        await p.StandardInput.FlushAsync();
        while (await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) is { } s)
            if (JsonNode.Parse(s) is JsonObject o && o["id"]?.GetValue<long>() == 1 && o["tamam"] != null)
            {
                p.StandardInput.Close();
                p.WaitForExit(30000);
                return o["sonuc"]?["metin"]?.GetValue<string>() ?? "okunamadı: " + s;
            }
        return "cevap yok";
    }

    [Fact]
    public async Task SurumIstegiVeCevapBicimi()
    {
        var log = Fx.GeciciKlasor();
        using var p = Process.Start(Baslat(log));
        var hata = new StringBuilder();
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (hata) hata.AppendLine(e.Data); };
        p.BeginErrorReadLine();
        try
        {
            async Task<JsonObject> Oku()
            {
                var s = await p.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60));
                Assert.True(s != null, "motor çıktısı kapandı: " + hata);
                return JsonNode.Parse(s).AsObject();
            }
            var hazir = await Oku();
            Assert.Equal("hazir", hazir["olay"].GetValue<string>());
            Assert.Equal(Program.Surum, hazir["surum"].GetValue<string>());

            await p.StandardInput.WriteLineAsync("{\"id\":7,\"komut\":\"surum\",\"arg\":{}}");
            await p.StandardInput.WriteLineAsync("bu json değil");
            await p.StandardInput.WriteLineAsync("{\"id\":8,\"komut\":\"yok_boyle\"}");
            await p.StandardInput.WriteLineAsync("{\"id\":9,\"komut\":\"ayristir\",\"arg\":{\"metin\":\"# İçecekler\\nAyran 20 TL\"}}");
            await p.StandardInput.FlushAsync();

            var cevaplar = new Dictionary<long, JsonObject>();
            bool bozukLog = false;
            while (cevaplar.Count < 3)
            {
                var o = await Oku();
                if (o["olay"] != null) { if (o["olay"].GetValue<string>() == "log" && o["metin"].GetValue<string>().Contains("bozuk istek")) bozukLog = true; continue; }
                cevaplar[o["id"].GetValue<long>()] = o;
            }
            Assert.True(bozukLog);
            var s7 = cevaplar[7];
            Assert.True(s7["tamam"].GetValue<bool>());
            Assert.Equal(Program.Surum, s7["sonuc"]["surum"].GetValue<string>());
            Assert.Matches(@"^\d+\.\d+\.\d+$", s7["sonuc"]["surum"].GetValue<string>());
            Assert.False(cevaplar[8]["tamam"].GetValue<bool>());
            Assert.Contains("Bilinmeyen komut", cevaplar[8]["hata"].GetValue<string>());
            Assert.Equal("", cevaplar[8]["kod"].GetValue<string>());
            Assert.True(cevaplar[9]["tamam"].GetValue<bool>());
            Assert.Equal(1, cevaplar[9]["sonuc"]["urunSayisi"].GetValue<int>());

            p.StandardInput.Close();                                         // arayüz kapandı
            Assert.True(p.WaitForExit(30000), "motor giriş kapanınca çıkmadı");
            Assert.Equal(0, p.ExitCode);

            // motor kendi günlüğünü şifreli yazdı
            var dosya = Assert.Single(Directory.GetFiles(log, "*" + Gunluk.Uzanti));
            Assert.DoesNotContain("başladı", File.ReadAllText(dosya));
            Assert.All(File.ReadAllLines(dosya), s => Assert.StartsWith(UygulamaAnahtari.Onek, s));   // bu bilgisayara özel anahtarla
            var duz = await GunlukCoz(log, dosya);
            Assert.Contains("Motor v" + Program.Surum + " başladı", duz);
            Assert.Contains("Bilinmeyen komut", duz);
        }
        finally
        {
            try { if (!p.HasExited) p.Kill(true); } catch { }
            try { Directory.Delete(log, true); } catch { }
        }
    }

    [Fact]
    public void SurumArgumaniVeArayuzSurumuAyni()
    {
        using var p = Process.Start(Baslat(Path.GetTempPath(), "--surum"));
        var cikti = p.StandardOutput.ReadToEnd().Trim();
        Assert.True(p.WaitForExit(60000));
        Assert.Equal(Program.Surum, cikti);

        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "arayuz", "package.json"))) d = d.Parent;
        if (d == null) return;   // depo dışında çalışıyorsa
        var paket = JsonNode.Parse(File.ReadAllText(Path.Combine(d.FullName, "arayuz", "package.json")));
        Assert.Equal(paket["version"].GetValue<string>(), Program.Surum);
    }
}
