using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;
using SkiaSharp;
using UrunMotor;
using Xunit;

namespace Motor.Tests;

/// <summary>Yerel veritabanı deposu: şifreli ayarlar, günlük saklama süresi, yalnızca-ekleme imha kaydı ve dosya yedek modu.</summary>
[Collection("Statik")]
public class DepoTestleri : IDisposable
{
    const string Gemini = "AIzaSyTEST_1234567890abcdefghijklmn";
    const string Nvidia = "nvapi-TESTabcdefghijklmnopqrstuvwxyz0123456789";
    const string Groq = "gsk_TESTabcdefghijklmnopqrstu";
    readonly string _kok;
    readonly string _eskiKlasor = Gunluk.Klasor;
    readonly string _eskiKayit = Kvkk.KayitYolu;
    readonly string _eskiAyar = Depo.Dosya.AyarYolu;

    static DepoTestleri() => UygulamaAnahtari.TestIcin(RandomNumberGenerator.GetBytes(32));

    public DepoTestleri()
    {
        _kok = Fx.GeciciKlasor();
        Gunluk.Klasor = Path.Combine(_kok, "log");
        Directory.CreateDirectory(Gunluk.Klasor);
        Kvkk.KayitYolu = Path.Combine(_kok, "veri", "imha_kaydi.txt");
        Depo.Dosya.AyarYolu = Path.Combine(_kok, "veri", "ayarlar.json");
    }

    public void Dispose()
    {
        Depo.Ayarla(null);
        Gunluk.Klasor = _eskiKlasor;
        Kvkk.KayitYolu = _eskiKayit;
        Depo.Dosya.AyarYolu = _eskiAyar;
        try { Directory.Delete(_kok, true); } catch { }
    }

    static bool KlasordeVar(string klasor, string metin) =>
        Directory.GetFiles(klasor, "*", SearchOption.AllDirectories).Any(f => File.ReadAllText(f).Contains(metin, StringComparison.Ordinal));

    // ------------------------------------------------------------------ ayarlar
    [Fact]
    public void SifreliAyarlarGidisDonusDuzAnahtarSaklanmaz()
    {
        var veri = Path.GetDirectoryName(Depo.Dosya.AyarYolu);
        Directory.CreateDirectory(veri);
        // Önceki sürüm: anahtarlar ayarlar.json'da düz
        File.WriteAllText(Depo.Dosya.AyarYolu, new JsonObject
        {
            ["geminiAnahtar"] = Gemini, ["nvidiaAnahtar"] = Nvidia, ["cikti"] = @"C:\Resimler", ["adet"] = 3,
        }.ToJsonString());

        var o = Depo.Dosya.AyarOku();
        Assert.Equal(Gemini, o["geminiAnahtar"].GetValue<string>());
        Assert.Equal(Nvidia, o["nvidiaAnahtar"].GetValue<string>());
        Assert.Equal(3, o["adet"].GetValue<int>());
        Assert.False(KlasordeVar(veri, Gemini));                         // taşındı: JSON'da boş, ayrı dosyada şifreli
        Assert.False(KlasordeVar(veri, Nvidia));
        Assert.Equal("", JsonNode.Parse(File.ReadAllText(Depo.Dosya.AyarYolu))["geminiAnahtar"].GetValue<string>());
        Assert.StartsWith(UygulamaAnahtari.Onek, JsonNode.Parse(File.ReadAllText(Depo.Dosya.GizliYolu))["geminiAnahtar"].GetValue<string>());

        // Etkin depo + dosya kopyası (yedek mod) birlikte yazılır, ikisinde de düz anahtar yok
        var bellek = new BellekDepo();
        Depo.Ayarla(bellek);
        o["groqAnahtar"] = Groq;
        o["nvidiaAnahtar"] = "";                                         // silinen anahtar
        var d = Depo.AyarYaz(o);
        Assert.Equal(Groq, d["groqAnahtar"].GetValue<string>());
        Assert.Equal("", d["nvidiaAnahtar"]?.GetValue<string>() ?? "");
        Assert.Equal(Groq, Depo.Dosya.AyarOku()["groqAnahtar"].GetValue<string>());
        Assert.False(KlasordeVar(veri, Groq));
        Assert.False(KlasordeVar(veri, Gemini));
        Assert.DoesNotContain(bellek.Ham.Values, v => v.Contains(Groq) || v.Contains(Gemini));
        Assert.StartsWith(UygulamaAnahtari.Onek, bellek.Ham["groqAnahtar"]);
        Assert.False(bellek.Ham.ContainsKey("nvidiaAnahtar"));
        Assert.Equal(@"C:\Resimler", bellek.AyarOku()["cikti"].GetValue<string>());
        Assert.NotEmpty(Ayarlar.Zaman(bellek.AyarOku()));
        // Maskeleme sürüyor
        Assert.DoesNotContain(Groq, Gunluk.Maskele("anahtar: " + Groq));
        Assert.DoesNotContain("nvapi-TEST", Gunluk.Maskele("NVIDIA " + Nvidia));
    }

    [Fact]
    public void SifreliDegerAlanaBagliVeBozulursaCozulmez()
    {
        var s = UygulamaAnahtari.Sifrele("gizli-deger", "geminiAnahtar");
        Assert.Equal("gizli-deger", UygulamaAnahtari.Coz(s, "geminiAnahtar"));
        Assert.Null(UygulamaAnahtari.Coz(s, "groqAnahtar"));            // başka alana kopyalanamaz
        Assert.Null(UygulamaAnahtari.Coz(s[..^4] + "AAAA", "geminiAnahtar"));
        Assert.Null(UygulamaAnahtari.Coz("düz metin", "geminiAnahtar"));
        Assert.True(Ayarlar.GizliMi("pexelsAnahtar"));
        Assert.False(Ayarlar.GizliMi("Anahtar"));
        Assert.False(Ayarlar.GizliMi("cikti"));
    }

    // ------------------------------------------------------------------ günlük
    [Fact]
    public void GunlukSaklamaSuresi15GunEskilerSilinir()
    {
        Assert.Equal(15, Gunluk.SaklamaGun);
        var simdi = new DateTime(2026, 12, 9, 10, 0, 0);
        var b = new BellekDepo();
        foreach (var g in new[] { 30, 16, 15, 1, 0 }) b.LogEkle(simdi.AddDays(-g), "motor", $"{g} gün önce Örnek Dükkân");
        Assert.Equal(2, b.LogTemizle(simdi, Gunluk.SaklamaGun));
        Assert.Equal(new[] { "2026-12-09", "2026-12-08", "2026-11-24" }, b.LogGunleri());
        Assert.DoesNotContain(b.Satirlar, x => x.sifreli.Contains("Dükkân"));   // veritabanında mesaj şifreli
        Assert.Contains("[motor] 1 gün önce Örnek Dükkân", b.LogOku("2026-12-08"));

        // Yedek mod (dosyalar): aynı sınır
        foreach (var g in new[] { 16, 15 })
            File.WriteAllText(Path.Combine(Gunluk.Klasor, simdi.AddDays(-g).ToString("yyyy-MM-dd") + Gunluk.Uzanti), Gunluk.Sifrele("x") + "\n");
        Gunluk.EskileriSil(simdi);
        Assert.False(File.Exists(Path.Combine(Gunluk.Klasor, "2026-11-23" + Gunluk.Uzanti)));
        Assert.True(File.Exists(Path.Combine(Gunluk.Klasor, "2026-11-24" + Gunluk.Uzanti)));
    }

    [Fact]
    public void GunlukSatiriAyrilir()
    {
        var (saat, kaynak, mesaj) = Gunluk.SatirAyir("12:34:56 [arayuz] Arayüz: [köşeli] satır");
        Assert.Equal(new TimeSpan(12, 34, 56), saat);
        Assert.Equal("arayuz", kaynak);
        Assert.Equal("Arayüz: [köşeli] satır", mesaj);
        Assert.Equal("?", Gunluk.SatirAyir("[çözülemeyen satır]").kaynak);
    }

    // ------------------------------------------------------------------ imha kaydı
    [Fact]
    public void ImhaKaydiYalnizcaEklenir()
    {
        var r = new Kvkk.ImhaRaporu(DateTime.Now, "firma-0001", new List<string> { "menu-1.sql" }, new List<(string, int)> { ("tbl_ayar", 1) }, "test", "");
        Kvkk.KayitEkle(r);
        var ilk = File.ReadAllText(Kvkk.KayitYolu);
        Kvkk.KayitEkle(r with { FirmaKodu = "firma-0002" });
        Assert.StartsWith(ilk, File.ReadAllText(Kvkk.KayitYolu));       // önceki satırlar değişmez
        Assert.Equal(new[] { "firma-0001", "firma-0002" }, Kvkk.KayitOku().Select(x => x["firma"].GetValue<string>()));

        // Depoda güncelleme / silme yolu yok; veritabanında tetikleyici reddeder
        var imha = typeof(IDepo).GetMethods().Select(m => m.Name).Where(n => n.Contains("Imha")).OrderBy(x => x).ToList();
        Assert.Equal(new[] { "get_ImhaYeri", "ImhaEkle", "ImhaOku" }.OrderBy(x => x), imha);
        var sql = string.Join("\n", PgDepo.Gocler.Select(g => g.sql));
        Assert.Contains("BEFORE UPDATE OR DELETE ON imha_kaydi", sql);
        Assert.Contains("BEFORE TRUNCATE ON imha_kaydi", sql);
        Assert.Equal(Enumerable.Range(1, PgDepo.Gocler.Length), PgDepo.Gocler.Select(g => g.surum));   // sürümler sıralı, boşluksuz

        var b = new BellekDepo();
        Depo.Ayarla(b);
        Kvkk.KayitEkle(r with { FirmaKodu = "firma-0003" });
        Assert.Single(b.Imha);
        Assert.Equal("firma-0003", Assert.Single(Kvkk.KayitOku())["firma"].GetValue<string>());
    }

    // ------------------------------------------------------------------ yedek mod
    [Fact]
    public void VeritabaniYoksaDosyaModundaDevamEdilir()
    {
        int port = Veritabani.BosPort();                                // kimsenin dinlemediği port
        var uyari = new List<string>();
        var pg = new PgDepo($"Host=127.0.0.1;Port={port};Username=urun;Password=x;Database=urun;Timeout=2");
        try
        {
            Assert.False(Depo.PgyeGec(pg, uyari.Add));
            Assert.Same(Depo.Dosya, Depo.Etkin);
            Assert.Contains(uyari, m => m.Contains("dosya modunda"));

            Gunluk.Yaz("yedek modda satır " + Groq);
            var bugun = DateTime.Now.ToString("yyyy-MM-dd");
            var duz = Depo.Etkin.LogOku(bugun);
            Assert.Contains("yedek modda satır", duz);
            Assert.DoesNotContain(Groq, duz);
            Assert.False(KlasordeVar(Gunluk.Klasor, "yedek modda"));    // dosya şifreli

            // Veritabanına yazılamayan günlük satırı kaybolmaz: şifreli dosyaya düşer
            pg.LogEkle(DateTime.Now, "motor", "veritabanı kapalıyken yazılan satır");
            Assert.True(pg.Bosalt(TimeSpan.FromSeconds(30)));
            Assert.Contains("veritabanı kapalıyken yazılan satır", Depo.Dosya.LogOku(bugun));

            // Ayarlar da dosyaya yazılır
            Depo.AyarYaz(new JsonObject { ["geminiAnahtar"] = Gemini, ["tema"] = "koyu" });
            Assert.Equal(Gemini, Depo.AyarOku()["geminiAnahtar"].GetValue<string>());
        }
        finally { pg.Dispose(); }

        var eski = Veritabani.Kapali;
        try
        {
            Veritabani.Kapali = true;
            var d = Veritabani.Baslat(indir: false).GetAwaiter().GetResult();
            Assert.Equal("dosya", d["durum"].GetValue<string>());
            Assert.Equal("dosya", d["depo"].GetValue<string>());
        }
        finally { Veritabani.Kapali = eski; }
    }

    [Fact]
    public void ZipYalnizcaSunucuKlasorleriniAcar()
    {
        var zip = Path.Combine(_kok, "pg.zip");
        using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            foreach (var ad in new[] { "pgsql/bin/pg_ctl.exe", "pgsql/lib/plpgsql.dll", "pgsql/share/timezone/UTC", "pgsql/pgAdmin 4/x.exe",
                         "pgsql/doc/a.html", "pgsql/include/b.h", "pgsql/bin/../../kacak.txt" })
                using (var w = new StreamWriter(z.CreateEntry(ad).Open())) w.Write(ad);
        var hedef = Path.Combine(_kok, "pgsql");
        Assert.Equal(3, Veritabani.ZipAc(zip, hedef));
        Assert.True(File.Exists(Path.Combine(hedef, "bin", "pg_ctl.exe")));
        Assert.False(Directory.Exists(Path.Combine(hedef, "pgAdmin 4")));
        Assert.False(File.Exists(Path.Combine(_kok, "kacak.txt")));
        Assert.Matches("^[0-9a-f]{64}$", Veritabani.PgSha256);
        Assert.StartsWith("https://", Veritabani.IndirmeAdresleri[0]);

        var pid = Path.Combine(_kok, "postmaster.pid");
        File.WriteAllText(pid, "4321\nC:/veri\n1700000000\n54329\n\n127.0.0.1\n   123\nready\n");
        Assert.Equal((4321, 54329), Veritabani.PidOku(pid));
        Assert.Equal((0, 0), Veritabani.PidOku(Path.Combine(_kok, "yok.pid")));
    }

    // ------------------------------------------------------------------ PostgreSQL (yalnızca PG_TEST_BAGLANTI varsa)
    [Fact]
    public void PostgreSqlEntegrasyon()
    {
        var baglanti = Environment.GetEnvironmentVariable("PG_TEST_BAGLANTI");
        if (string.IsNullOrWhiteSpace(baglanti)) return;                // CI'da runner'ın PostgreSQL'i varsa çalışır
        var sema = "urun_test_" + Guid.NewGuid().ToString("N")[..8];
        var pg = new PgDepo(baglanti, sema);
        NpgsqlConnection Ham()
        {
            var c = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(baglanti) { SearchPath = sema }.ConnectionString);
            c.Open();
            return c;
        }
        try
        {
            Assert.Equal(PgDepo.Gocler.Length, pg.Hazirla());
            Assert.Equal(PgDepo.Gocler.Length, pg.Hazirla());           // ikinci kez: değişiklik yok
            Assert.Null(pg.AyarZamani());

            // Ayarlar: gizli değer veritabanında şifreli
            pg.AyarYaz(new JsonObject { ["geminiAnahtar"] = Gemini, ["cikti"] = @"C:\Ürün", ["adet"] = 2, [Ayarlar.ZamanAlani] = "2026-12-09T10:00:00Z" });
            var o = pg.AyarOku();
            Assert.Equal(Gemini, o["geminiAnahtar"].GetValue<string>());
            Assert.Equal(@"C:\Ürün", o["cikti"].GetValue<string>());
            Assert.Equal("2026-12-09T10:00:00Z", pg.AyarZamani());
            using (var c = Ham())
            using (var k = new NpgsqlCommand("SELECT string_agg(deger, '|') FROM ayarlar", c))
                Assert.DoesNotContain(Gemini, (string)k.ExecuteScalar());

            // Günlük: şifreli, saklama süresi
            var simdi = DateTime.Now;
            pg.LogEkle(simdi, "motor", "pg satırı Örnek Dükkân");
            pg.LogEkle(simdi.AddDays(-20), "motor", "çok eski satır");
            Assert.True(pg.Bosalt(TimeSpan.FromSeconds(20)));
            Assert.Contains("[motor] pg satırı Örnek Dükkân", pg.LogOku(simdi.ToString("yyyy-MM-dd")));
            using (var c = Ham())
            using (var k = new NpgsqlCommand("SELECT string_agg(mesaj, '|') FROM gunluk", c))
                Assert.DoesNotContain("Dükkân", (string)k.ExecuteScalar());
            Assert.True(pg.LogTemizle(simdi, Gunluk.SaklamaGun) >= 1);
            Assert.DoesNotContain(simdi.AddDays(-20).ToString("yyyy-MM-dd"), pg.LogGunleri());

            // Dosyalardan taşıma: .log.enc → tablo, dosya silinir; ikinci kez aktarılmaz
            var gun = simdi.AddDays(-2).ToString("yyyy-MM-dd");
            // Ayrı klasör: başka test sınıfları Gunluk.Klasor'e paralel yazabiliyor (sayım kayıyordu)
            var tasKlasor = Path.Combine(Path.GetTempPath(), "pgtas_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(tasKlasor);
            var dosya = Path.Combine(tasKlasor, gun + Gunluk.Uzanti);
            File.WriteAllText(dosya, Gunluk.Sifrele("09:15:00 [arayuz] dosyadan gelen satır") + "\n" + Gunluk.Sifrele("09:16:00 [motor] ikinci") + "\n");
            Assert.Equal((1, 2), pg.GunlukDosyalariniTasi(new[] { tasKlasor }));
            Assert.False(File.Exists(dosya));
            Assert.Contains("09:15:00 [arayuz] dosyadan gelen satır", pg.LogOku(gun));

            // İmha kaydı: dosyadan taşınır; UPDATE / DELETE / TRUNCATE reddedilir
            Directory.CreateDirectory(Path.GetDirectoryName(Kvkk.KayitYolu));
            File.WriteAllText(Kvkk.KayitYolu, "{\"firma\":\"firma-aaaa\",\"yontem\":\"eski\"}\n");
            Assert.Equal(1, pg.ImhaDosyasiniTasi(Kvkk.KayitYolu));
            Assert.False(File.Exists(Kvkk.KayitYolu));
            Assert.Contains("firma-aaaa", File.ReadAllText(Kvkk.TasinanYolu));
            pg.ImhaEkle(new JsonObject { ["firma"] = "firma-bbbb" });
            Assert.Equal(new[] { "firma-aaaa", "firma-bbbb" }, pg.ImhaOku().Select(x => x["firma"].GetValue<string>()));
            foreach (var sql in new[] { "UPDATE imha_kaydi SET kayit = '{}'", "DELETE FROM imha_kaydi", "TRUNCATE imha_kaydi" })
            {
                using var c = Ham();
                using var k = new NpgsqlCommand(sql, c);
                var h = Assert.Throws<PostgresException>(() => k.ExecuteNonQuery());
                Assert.Contains("yalnızca eklenebilir", h.MessageText);
            }
            Assert.Equal(2, pg.ImhaOku().Count);
        }
        finally
        {
            pg.Dispose();
            try
            {
                using var c = new NpgsqlConnection(baglanti);
                c.Open();
                using var k = new NpgsqlCommand($"DROP SCHEMA IF EXISTS {sema} CASCADE", c);
                k.ExecuteNonQuery();
            }
            catch { }
        }
    }
}

/// <summary>NVIDIA (build.nvidia.com) sağlayıcısı: istek / cevap biçimi ve hata yönetimi, ağsız.</summary>
[Collection("Statik")]
public class NvidiaTestleri
{
    [Fact]
    public void IstekGovdesiMetinVeResim()
    {
        var g = Yapay.NvidiaGovde("meta/llama-3.3-70b-instruct", "Merhaba", null, jsonMod: true, maksCikti: 20000);
        Assert.Equal("meta/llama-3.3-70b-instruct", g["model"].GetValue<string>());
        Assert.Equal(Yapay.NvidiaMaksCikti, g["max_tokens"].GetValue<int>());
        Assert.Equal("Merhaba", g["messages"][0]["content"].GetValue<string>());
        Assert.Equal("user", g["messages"][0]["role"].GetValue<string>());
        Assert.Equal("json_object", g["response_format"]["type"].GetValue<string>());
        Assert.False(g["stream"].GetValue<bool>());

        var r = Yapay.NvidiaGovde(Yapay.NvidiaGorselModeller[0], "Menüyü oku", new[] { "QUJD" }, jsonMod: false);
        var icerik = r["messages"][0]["content"].AsArray();
        Assert.Equal("text", icerik[0]["type"].GetValue<string>());
        Assert.Equal("image_url", icerik[1]["type"].GetValue<string>());
        Assert.Equal("data:image/jpeg;base64,QUJD", icerik[1]["image_url"]["url"].GetValue<string>());
        Assert.Null(r["response_format"]);
        Assert.Contains("vision", Yapay.NvidiaGorselModeller[0]);
        Assert.NotEmpty(Yapay.NvidiaMetinModeller);
    }

    [Fact]
    public void CevapCozulur()
    {
        Assert.Equal("{\"secim\": 2}", Yapay.NvidiaCevapCoz("{\"choices\":[{\"message\":{\"role\":\"assistant\",\"content\":\"<think>düşünce</think> {\\\"secim\\\": 2}\"}}]}"));
        Assert.Equal("ab", Yapay.NvidiaCevapCoz("{\"choices\":[{\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"a\"},{\"type\":\"text\",\"text\":\"b\"}]}}]}"));
        Assert.Equal("", Yapay.NvidiaCevapCoz("{\"choices\":[]}"));
        Assert.Throws<HataMesaji>(() => Yapay.NvidiaCevapCoz("<html>"));
    }

    static HttpResponseMessage Cevap(HttpStatusCode kod, string govde, int? retryAfter = null)
    {
        var c = new HttpResponseMessage(kod) { Content = new StringContent(govde, Encoding.UTF8, "application/json") };
        if (retryAfter != null) c.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(retryAfter.Value));
        return c;
    }

    static async Task<(T sonuc, List<(string model, string yetki)> istekler)> Dene<T>(Func<Task<T>> f, params HttpResponseMessage[] cevaplar)
    {
        var istekler = new List<(string, string)>();
        int i = 0;
        var eski = Yapay.NvidiaGonder;
        Yapay.NvidiaGonder = async (istek, t) =>
        {
            Assert.Equal(Yapay.NvidiaUrl, istek.RequestUri.ToString());
            var g = JsonNode.Parse(await istek.Content.ReadAsStringAsync(t));
            istekler.Add((g["model"].GetValue<string>(), istek.Headers.Authorization?.ToString()));
            return cevaplar[Math.Min(i++, cevaplar.Length - 1)];
        };
        try { return (await f(), istekler); }
        finally { Yapay.NvidiaGonder = eski; }
    }

    const string Tamam = "{\"choices\":[{\"message\":{\"content\":\"tamam\"}}]}";

    [Fact]
    public async Task Kota429RetryAfterIleTekrarlanir()
    {
        var (s, l) = await Dene(() => Yapay.Nvidia(Array.Empty<string>(), " nvapi-deneme ", "soru", _ => { }, CancellationToken.None),
            Cevap((HttpStatusCode)429, "{\"detail\":\"rate limit\"}", retryAfter: 0), Cevap(HttpStatusCode.OK, Tamam));
        Assert.Equal("tamam", s);
        Assert.Equal(2, l.Count);
        Assert.All(l, x => Assert.Equal(Yapay.NvidiaMetinModeller[0], x.model));
        Assert.Equal("Bearer nvapi-deneme", l[0].yetki);
    }

    [Fact]
    public async Task YetkiHatasiAnahtarHatasidir()
    {
        foreach (var kod in new[] { HttpStatusCode.Unauthorized, HttpStatusCode.Forbidden })
            await Assert.ThrowsAsync<Yapay.AnahtarHatasi>(() =>
                Dene(() => Yapay.Nvidia(Array.Empty<string>(), "nvapi-x", "soru", _ => { }, CancellationToken.None), Cevap(kod, "{\"detail\":\"Unauthorized\"}")));
    }

    [Fact]
    public async Task KapaliModeldenSonrakineGecilir()
    {
        var (s, l) = await Dene(() => Yapay.Nvidia(Array.Empty<string>(), "nvapi-x", "soru", _ => { }, CancellationToken.None),
            Cevap(HttpStatusCode.NotFound, "{\"detail\":\"model not found\"}"), Cevap(HttpStatusCode.OK, Tamam));
        Assert.Equal("tamam", s);
        Assert.Equal(Yapay.NvidiaMetinModeller.Take(2), l.Select(x => x.model));
        var h = await Assert.ThrowsAsync<HataMesaji>(() =>
            Dene(() => Yapay.Nvidia(Array.Empty<string>(), "nvapi-x", "soru", _ => { }, CancellationToken.None), Cevap(HttpStatusCode.NotFound, "{}"), Cevap(HttpStatusCode.NotFound, "{}")));
        Assert.Contains("NVIDIA okuyamadı", h.Message);
    }

    [Fact]
    public async Task ResimBoyutSinirinaSigdirilirVeGorselModelKullanilir()
    {
        var k = Fx.GeciciKlasor();
        try
        {
            // Sıkışmayan (gürültülü) büyük resim
            var yol = Path.Combine(k, "menu.png");
            var rnd = new Random(1);
            using (var bmp = new SKBitmap(2400, 1800))
            {
                for (int y = 0; y < bmp.Height; y += 2)
                    for (int x = 0; x < bmp.Width; x += 2)
                        bmp.SetPixel(x, y, new SKColor((byte)rnd.Next(256), (byte)rnd.Next(256), (byte)rnd.Next(256)));
                using var img = SKImage.FromBitmap(bmp);
                using var d = img.Encode(SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(yol, d.ToArray());
            }
            var b64 = Resim.SinirliJpegB64(yol, 1600, Yapay.NvidiaB64Siniri);
            Assert.True(b64.Length <= Yapay.NvidiaB64Siniri, b64.Length.ToString());
            Assert.NotNull(Resim.Coz(Convert.FromBase64String(b64)));

            var (s, l) = await Dene(() => Yapay.Nvidia(new[] { yol }, "nvapi-x", "oku", _ => { }, CancellationToken.None), Cevap(HttpStatusCode.OK, Tamam));
            Assert.Equal(Yapay.NvidiaGorselModeller[0], Assert.Single(l).model);
            await Assert.ThrowsAsync<HataMesaji>(() => Yapay.Nvidia(new[] { yol, yol }, "nvapi-x", "oku", _ => { }, CancellationToken.None));

            // Resim kontrolü: adaylar numaralı tek kolaj
            using var kolaj = Resim.Kolaj(new[] { yol, yol, yol, Path.Combine(k, "yok.jpg"), yol });
            Assert.Equal(3 * (320 + 8) + 8, kolaj.Width);
            Assert.Equal(2 * (320 + 8) + 8, kolaj.Height);
        }
        finally { Directory.Delete(k, true); }
    }
}

/// <summary>Sağlayıcı zinciri: Gemini Flash → Gemma → Groq → NVIDIA → Mistral.</summary>
public class ZincirTestleri
{
    static readonly Yapay.Saglayici Hepsi = new("gemini", "AIza-g", "", "mistral-m", "gsk_g", "nvapi-n");

    [Fact]
    public void SiraGeminiGemmaGroqNvidiaMistral()
    {
        // Gemini anahtarıyla önce Flash modelleri, sonra Gemma (aynı anahtar, ayrı kota)
        var modeller = Yapay.ModelSirala(new[] { "gemini-2.5-flash", "gemini-3-flash", "gemini-2.5-flash-lite" }, new[] { "gemma-4-31b-it", "gemma-4-26b-a4b-it" });
        var tur = modeller.Select(m => m.StartsWith("gemma", StringComparison.Ordinal) ? "Gemma" : "Gemini").Distinct().ToList();
        Assert.Equal(new[] { "Gemini", "Gemma" }, tur);
        Assert.Equal(Yapay.GeminiYedek.Concat(Yapay.GemmaYedek), Yapay.ModelSirala(Array.Empty<string>(), Array.Empty<string>()));

        Func<Task<int>> f = () => Task.FromResult(0);
        var adimlar = Yapay.ZincirAdimlari(Hepsi, f, f, f, f).Select(x => x.ad).ToList();
        Assert.Equal(new[] { "Gemini", "Groq", "NVIDIA", "Mistral" }, adimlar);
        Assert.Equal(new[] { "Gemini", "Gemma", "Groq", "NVIDIA", "Mistral" }, tur.Concat(adimlar.Skip(1)));

        Assert.Equal(new[] { "Groq", "NVIDIA" }, Yapay.ZincirAdimlari(new Yapay.Saglayici("gemini", "", "", "", "gsk_g", "nvapi-n"), f, f, f, f).Select(x => x.ad));
        Assert.True(new Yapay.Saglayici("gemini", "", "", "", "", "nvapi-n").AnahtarVar);
        Assert.False(new Yapay.Saglayici("gemini", "", "", "", "", "").AnahtarVar);
    }

    [Fact]
    public async Task ZincirSiraylaDenerIlkBasariliyiDondurur()
    {
        var sira = new List<string>();
        Func<Task<string>> Hata(string ad) => () => { sira.Add(ad); throw new HataMesaji(ad + " olmadı"); };
        var h = await Assert.ThrowsAsync<HataMesaji>(() => Yapay.Zincir(Hepsi, _ => { }, CancellationToken.None,
            Hata("Gemini"), Hata("Groq"), Hata("NVIDIA"), Hata("Mistral")));
        Assert.Equal(new[] { "Gemini", "Groq", "NVIDIA", "Mistral" }, sira);
        Assert.Contains("NVIDIA olmadı", h.Message);

        sira.Clear();
        var s = await Yapay.Zincir(Hepsi, _ => { }, CancellationToken.None,
            Hata("Gemini"), Hata("Groq"), () => { sira.Add("NVIDIA"); return Task.FromResult("nvidia cevabı"); }, Hata("Mistral"));
        Assert.Equal("nvidia cevabı", s);
        Assert.Equal(new[] { "Gemini", "Groq", "NVIDIA" }, sira);

        await Assert.ThrowsAsync<Yapay.AnahtarHatasi>(() => Yapay.Zincir(new Yapay.Saglayici("gemini", "", "", ""), _ => { }, CancellationToken.None,
            Hata("Gemini"), Hata("Groq"), Hata("NVIDIA"), Hata("Mistral")));
    }
}
