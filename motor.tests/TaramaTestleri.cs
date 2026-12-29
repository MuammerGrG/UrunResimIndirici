using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using UrunMotor;
using Xunit;

namespace Motor.Tests;

/// <summary>4.3.0 öncesi hata ve güvenlik taramasında bulunan sorunlar. Bütün veriler sentetiktir.</summary>
[Collection("Statik")]
public class TaramaTestleri : IDisposable
{
    readonly string _kok = Fx.GeciciKlasor();
    readonly string _firmalar;

    public TaramaTestleri()
    {
        _firmalar = Path.Combine(_kok, "Firmalar");
        Directory.CreateDirectory(_firmalar);
        Kvkk.KayitYolu = Path.Combine(_kok, "veri", "imha_kaydi.txt");
        Temizlik.CanliYollariAyarla(null, null);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_kok, true); } catch { }
    }

    static byte[] Jpeg(SKColor renk, int en = 640, int boy = 640)
    {
        using var b = new SKBitmap(en, boy);
        using (var c = new SKCanvas(b)) c.Clear(renk);
        return Resim.Jpeg(b, 90);
    }

    static bool Kirmizi(string yol)
    {
        using var b = Resim.Coz(File.ReadAllBytes(yol));
        var p = b.GetPixel(b.Width / 2, b.Height / 2);
        return p.Red > 150 && p.Blue < 100;
    }

    static List<string> Oku(string db, string sql)
    {
        using var c = new SqliteConnection($"Data Source={db};Pooling=False");
        c.Open();
        using var k = c.CreateCommand();
        k.CommandText = sql;
        using var r = k.ExecuteReader();
        var l = new List<string>();
        while (r.Read()) l.Add(Convert.ToString(r.GetValue(0), System.Globalization.CultureInfo.InvariantCulture));
        return l;
    }

    string YeniDb(string ad, string sql)
    {
        var y = Path.Combine(_kok, ad);
        Directory.CreateDirectory(Path.GetDirectoryName(y));
        using (var c = new SqliteConnection($"Data Source={y};Pooling=False"))
        {
            c.Open();
            using var k = c.CreateCommand();
            k.CommandText = sql;
            k.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        return y;
    }

    static async Task<JsonNode> Komut(string komut, JsonObject arg) => await Komutlar.Yurut(komut, arg, new Is(1, CancellationToken.None));

    // ================================================================== KVKK: imhadan kaçan veri
    const string UrunTablosu = "CREATE TABLE `tbl_urun` (\n  `urunid` int(11) NOT NULL AUTO_INCREMENT,\n  `urunad` varchar(100) DEFAULT NULL,\n" +
                               "  `urunpersonel` varchar(100) DEFAULT NULL,\n  PRIMARY KEY (`urunid`)\n) ENGINE=InnoDB;\n";

    [Fact]
    public void SutunSayisiTutmayanSatirImhadanKacmaz()
    {
        var (t, sayac) = Kvkk.SqlTemizle(UrunTablosu +
            "INSERT INTO `tbl_urun` VALUES (1,'AYRAN','Ayşe Kasa'),\n(2,'FAZLA','Mehmet Garson','0555 111 22 33'),\n(3,'KOLA','Ali Kurye');\n");
        Assert.DoesNotContain("Mehmet Garson", t);
        Assert.DoesNotContain("0555 111", t);
        Assert.DoesNotContain("Ayşe", t);
        Assert.Contains("(1,'AYRAN',NULL),\n(3,'KOLA',NULL);", t);
        Assert.Contains(sayac, x => x.tablo.Contains("sütun sayısı tutmayan"));
        // İlk / tek satır tutmuyorsa virgül ya da boş INSERT kalmaz
        Assert.Contains("VALUES (3,'KOLA',NULL);", Kvkk.SqlTemizle(UrunTablosu + "INSERT INTO `tbl_urun` VALUES (2,'X','Y','Z'),(3,'KOLA','Ali');").metin);
        Assert.DoesNotContain("INSERT", Kvkk.SqlTemizle(UrunTablosu + "INSERT INTO `tbl_urun` VALUES (2,'X','Y','Z');").metin);
        // Ürün adındaki "),," bozulmaz
        Assert.Contains("'A),,B'", Kvkk.SqlTemizle(UrunTablosu + "INSERT INTO `tbl_urun` VALUES (1,'A),,B','Ali');").metin);
    }

    [Theory]
    [InlineData("INSERT INTO \"tbl_musteri\" VALUES (1,'Ali Veli');")]
    [InlineData("INSERT INTO [tbl_musteri] VALUES (1,'Ali Veli');")]
    [InlineData("INSERT INTO db.`tbl_musteri` (`id`,`ad`) VALUES (1,'Ali Veli');")]
    [InlineData("INSERT INTO tbl_musteri SET id=1, ad='Ali Veli';")]
    [InlineData("INSERT INTO tbl_musteri SELECT 1, 'Ali Veli';")]
    [InlineData("/*!50000 INSERT INTO `tbl_musteri` VALUES (1,'Ali Veli') */;")]
    [InlineData("REPLACE INTO `tbl_musteri` VALUES (1,'Ali Veli');")]
    [InlineData("UPDATE \"tbl_musteri\" SET ad='Ali Veli';")]
    public void AlisilmadikVeriDeyimleriSaklanmaz(string deyim)
    {
        Assert.DoesNotContain("Ali Veli", Kvkk.SqlTemizle(UrunTablosu + deyim + "\n").metin);
        Assert.DoesNotContain("Ali Veli", Kvkk.AnonimSql(UrunTablosu + deyim + "\n"));
    }

    [Fact]
    public void TetikleyiciSilinenKaydiBaskaTabloyaKopyalayamaz()
    {
        var db = YeniDb("t.db", """
            CREATE TABLE products (id INTEGER PRIMARY KEY, name TEXT);
            CREATE TABLE silinen_kayitlar (id INTEGER PRIMARY KEY, veri TEXT);
            CREATE TABLE users (id INTEGER PRIMARY KEY, name TEXT);
            CREATE TABLE kilitli (id INTEGER PRIMARY KEY, ad TEXT);
            CREATE TRIGGER t1 AFTER DELETE ON users BEGIN INSERT INTO silinen_kayitlar (veri) VALUES (old.name); END;
            CREATE TRIGGER t2 BEFORE DELETE ON kilitli BEGIN SELECT RAISE(ABORT, 'silinemez'); END;
            INSERT INTO products (name) VALUES ('AYRAN');
            INSERT INTO users (name) VALUES ('Ayşe Kasa');
            INSERT INTO kilitli (ad) VALUES ('Ali Veli');
            """);
        Kvkk.SqliteTemizle(db);
        foreach (var t in new[] { "silinen_kayitlar", "users", "kilitli" }) Assert.Equal("0", Oku(db, $"SELECT COUNT(*) FROM {t}")[0]);
        Assert.Equal("AYRAN", Oku(db, "SELECT name FROM products")[0]);
        Assert.Equal(2, Oku(db, "SELECT name FROM sqlite_master WHERE type='trigger'").Count);          // yapı aynen kalır
    }

    [Fact]
    public void BozukDosyaImhayiDurdurmazYarimKalanImhaTekrarlanir()
    {
        var firma = Path.Combine(_firmalar, "Dükkân");
        Arsiv.Sakla(firma, Fx.Yol("test_dump.sql"));
        var bozuk = Path.Combine(_kok, "bozuk.db");
        File.WriteAllText(bozuk, "Ali Veli bu bir veritabanı değil");
        Arsiv.Sakla(firma, bozuk);
        File.WriteAllText(Path.Combine(firma, "menu-1.sql"), "-- önceki yarım imhadan kalan");
        File.WriteAllText(Path.Combine(firma, "a.txt"), "# A\nbirinci");
        File.WriteAllText(Path.Combine(firma, "liste-1.txt"), "# B\nikinci");
        var alt = Path.Combine(firma, "alt");
        Directory.CreateDirectory(alt);
        File.WriteAllText(Path.Combine(alt, "gizli.sql"), "Ali Veli");
        File.SetAttributes(Path.Combine(alt, "gizli.sql"), FileAttributes.Hidden | FileAttributes.ReadOnly);

        var r = Kvkk.FirmaImha(firma, _firmalar, "test");
        var kalan = Directory.GetFiles(r.YeniKlasor, "*", SearchOption.AllDirectories);
        Assert.DoesNotContain(kalan, f => f.EndsWith(".enc") || f.EndsWith("gizli.sql"));
        Assert.Contains(kalan, f => f.EndsWith(".sql") && File.ReadAllText(f).Contains("Eski Kategori"));     // sağlam dosyanın menüsü durur
        Assert.Contains(r.Dosyalar, d => d.Contains("bütünüyle yok edildi"));
        var listeler = kalan.Where(f => f.EndsWith(".txt")).Select(File.ReadAllText).ToList();
        Assert.Contains(listeler, x => x.Contains("birinci"));
        Assert.Contains(listeler, x => x.Contains("ikinci"));                                                  // üzerine yazılmadı
    }

    [Fact]
    public async Task OtomatikImhaUygulamaninOlusturmadigiKlasoreDokunmaz()
    {
        // Kullanıcı "Firmalar" diye kendi yedeklerinin durduğu klasörü seçmiş
        var baska = Path.Combine(_firmalar, "Muhasebe");
        Directory.CreateDirectory(baska);
        var sql = Path.Combine(baska, "yedek.sql");
        File.Copy(Fx.Yol("test_dump.sql"), sql);
        File.SetLastWriteTime(sql, DateTime.Now.AddDays(-90));
        var bizim = Path.Combine(_firmalar, "Dükkân");
        Arsiv.Sakla(bizim, Fx.Yol("test_dump.sql"));
        Arsiv.MetaGuncelle(bizim, DateTime.Now.AddDays(-20));

        var r = await Komut("kvkk_otomatik", new() { ["firmalar"] = _firmalar, ["gun"] = 15 });
        Assert.Single((JsonArray)r["imha"]);
        Assert.Equal(0, r["sifrelenen"].GetValue<int>());
        Assert.False(Directory.Exists(bizim));
        Assert.Equal(File.ReadAllText(Fx.Yol("test_dump.sql")), File.ReadAllText(sql));

        // Uygulamanın kendi kökünde (…\UrunResimIndirici\Firmalar) eski sürümün düz dosyaları da kapsama girer
        Assert.False(Kvkk.KokUygulamanin(_firmalar));
        Assert.True(Kvkk.KokUygulamanin(Path.Combine(_kok, "UrunResimIndirici", "Firmalar")));
    }

    [Fact]
    public void AnonimKopyaTanimadigiAlaniDaGizler()
    {
        var firma = Path.Combine(_firmalar, "F");
        Arsiv.Sakla(firma, YeniDb("k/siparismatik.db", """
            CREATE TABLE settings (key TEXT PRIMARY KEY, value TEXT);
            CREATE TABLE members (id INTEGER PRIMARY KEY, name TEXT, telefon TEXT UNIQUE, gsm INTEGER, lat REAL);
            CREATE TABLE orders (id INTEGER PRIMARY KEY, durum TEXT, ham_veri TEXT, siparis_metni TEXT, created_at TEXT);
            CREATE TABLE products (id INTEGER PRIMARY KEY, name TEXT);
            INSERT INTO settings VALUES ('fis_alt_yazi','Ali Veli Döner 0555 111 22 33'),('tema','koyu'),('kagit','80'),
                ('platform','{"user":"Ali Veli","acik":true,"sube":{"tel":"05551112233","bolge":"Gül Mahallesi"},"adet":3}');
            INSERT INTO members VALUES (1,'Ali Veli','05551112233',5551112233,38.42),(2,'Ayşe Kaya','05554445566',5554445566,38.43);
            INSERT INTO orders VALUES (1,'Teslim Edildi','{"customer":{"n":"Ayşe Kaya"},"total":120.5}','Ayşe Kaya, Gül Sok. 5','2026-01-02T10:00:00Z');
            INSERT INTO products VALUES (1,'ALİ USTA DÖNER');
            """));
        var y = Assert.Single(Kvkk.AnonimKopya(firma, _firmalar));
        SqliteConnection.ClearAllPools();
        var ham = File.ReadAllBytes(y);
        foreach (var s in new[] { "Ali Veli", "Ayşe Kaya", "0555", "Gül", "5551112233" })
            Assert.False(ham.AsSpan().IndexOf(Encoding.UTF8.GetBytes(s)) >= 0, s);
        Assert.Equal(2, Oku(y, "SELECT telefon FROM members").Distinct().Count());                             // UNIQUE sütun kopyayı bozmadı
        Assert.All(Oku(y, "SELECT gsm FROM members").Concat(Oku(y, "SELECT lat FROM members")), x => Assert.Equal("0", x));
        Assert.Equal("koyu", Oku(y, "SELECT value FROM settings WHERE key='tema'")[0]);                        // zararsız ayarlar durur
        Assert.Equal("80", Oku(y, "SELECT value FROM settings WHERE key='kagit'")[0]);
        var json = JsonNode.Parse(Oku(y, "SELECT value FROM settings WHERE key='platform'")[0]);               // JSON yapısı durur
        Assert.True(json["acik"].GetValue<bool>());
        Assert.Equal(3, json["adet"].GetValue<int>());
        Assert.Equal(120.5, JsonNode.Parse(Oku(y, "SELECT ham_veri FROM orders")[0])["total"].GetValue<double>());
        Assert.Equal("Teslim Edildi", Oku(y, "SELECT durum FROM orders")[0]);
        Assert.Equal("2026-01-02T10:00:00Z", Oku(y, "SELECT created_at FROM orders")[0]);
        Assert.Equal("ALİ USTA DÖNER", Oku(y, "SELECT name FROM products")[0]);
    }

    [Fact]
    public void AnonimSqlSayiOlarakYazilmisTelefonuVeTaninmayanMetniGizler()
    {
        var t = Kvkk.AnonimSql("CREATE TABLE `tbl_siparis` (\n  `siparisid` int(11) NOT NULL,\n  `siparistelefon` bigint(20) DEFAULT NULL,\n  `sipariskisi` varchar(50) DEFAULT NULL,\n" +
            "  `siparisdurum` varchar(20) DEFAULT NULL\n) ENGINE=InnoDB;\nINSERT INTO `tbl_siparis` VALUES (12345678,5551112233,'Ali Veli','Hazır');\n");
        Assert.Contains("(12345678,0,'-',", t);
        Assert.DoesNotContain("Ali Veli", t);
        Assert.Contains("Hazır", t);
    }

    // ================================================================== geçici dosyalar
    [Fact]
    public void EskiGecicilerVeCozulmusGunlukSilinirBaskasinaDokunulmaz()
    {
        void Klasor(string ad, double saat)
        {
            var d = Path.Combine(_kok, ad);
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "kopya.db"), "x");
            File.SetAttributes(Path.Combine(d, "kopya.db"), FileAttributes.ReadOnly);
            Directory.SetLastWriteTimeUtc(d, DateTime.UtcNow.AddHours(-saat));
        }
        Klasor("dbresim_0123abcd", 2); Klasor("dbresim_9999abcd", 0); Klasor("menu_0123456789", 50); Klasor("menu_abcdef0123", 5); Klasor("menu_benim", 500);
        File.WriteAllText(Path.Combine(_kok, "urun_log_2026-12-29.txt"), "dükkân adı");
        File.WriteAllText(Path.Combine(_kok, "urun_log_notlarim.txt"), "kullanıcının dosyası");
        Temizlik.EskiGecicileriSil(_kok);
        var kalan = Directory.GetFileSystemEntries(_kok).Select(Path.GetFileName).ToHashSet();
        Assert.DoesNotContain("dbresim_0123abcd", kalan);
        Assert.DoesNotContain("menu_0123456789", kalan);
        Assert.DoesNotContain("urun_log_2026-12-29.txt", kalan);
        foreach (var x in new[] { "dbresim_9999abcd", "menu_abcdef0123", "menu_benim", "urun_log_notlarim.txt" }) Assert.Contains(x, kalan);
    }

    // ================================================================== zip
    string Zip(params (string ad, byte[] veri)[] ogeler)
    {
        var y = Path.Combine(_kok, Guid.NewGuid().ToString("N") + ".zip");
        using var z = ZipFile.Open(y, ZipArchiveMode.Create);
        foreach (var (ad, veri) in ogeler) { using var s = z.CreateEntry(ad).Open(); s.Write(veri); }
        return y;
    }

    [Fact]
    public void ZiptenYalnizResimCikarGecersizAdVeDisariCikanYolZararVermez()
    {
        var r = Jpeg(new SKColor(200, 30, 30));
        var kok = Klasor.ZipAc(Zip(("Menü/İçecekler/Ayran.jpg", r), ("Menü/Soru?/Kola: 1.jpg", r), ("../../disari.jpg", r), ("Menü/kur.exe", new byte[] { 1 }),
            ("Menü/__MACOSX/x.jpg", r), ("Menü/bos/", Array.Empty<byte>())));
        try
        {
            var adlar = Directory.GetFiles(kok, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(kok, f).Replace('\\', '/')).OrderBy(x => x, StringComparer.Ordinal).ToList();
            Assert.Equal(3, adlar.Count);                                       // disari.jpg kökün içinde kalır
            Assert.Contains(adlar, x => x.EndsWith("Ayran.jpg"));
            Assert.Contains(adlar, x => x.EndsWith("Soru_/Kola_ 1.jpg"));
            Assert.DoesNotContain(adlar, x => x.Contains("exe") || x.Contains(".."));
            Assert.False(File.Exists(Path.Combine(Path.GetTempPath(), "disari.jpg")) || File.Exists(Path.Combine(Path.GetTempPath(), "..", "disari.jpg")));
        }
        finally { try { Directory.Delete(kok, true); } catch { } }
    }

    [Fact]
    public void ZipBombasiVeBozukZipReddedilirArtikBirakmaz()
    {
        var once = Directory.GetDirectories(Path.GetTempPath(), "menu_??????????").Length;
        var eski = Klasor.AzamiZipBoyu;
        Klasor.AzamiZipBoyu = 1_000_000;
        try { Assert.Throws<HataMesaji>(() => Klasor.ZipAc(Zip(("a.jpg", new byte[3_000_000])))); }
        finally { Klasor.AzamiZipBoyu = eski; }
        var bozuk = Path.Combine(_kok, "bozuk.zip");
        File.WriteAllText(bozuk, "zip değil");
        Assert.Contains("bozuk", Assert.Throws<HataMesaji>(() => Klasor.Tara(bozuk)).Message);
        Assert.Throws<HataMesaji>(() => Klasor.Tara(Path.Combine(_kok, "yok")));
        Assert.Equal(once, Directory.GetDirectories(Path.GetTempPath(), "menu_??????????").Length);
    }

    // ================================================================== resimler
    [Fact]
    public async Task ResimDegistirilemezseEskisiKalir()
    {
        var kategori = Path.Combine(_kok, "Kutuphane", "İçecekler");
        Directory.CreateDirectory(kategori);
        var eski = Path.Combine(kategori, "Ayran.jpg");
        var veri = Jpeg(new SKColor(200, 30, 30), 600, 600);
        File.WriteAllBytes(eski, veri);
        var bozuk = Path.Combine(_kok, "bozuk.jpg");
        File.WriteAllText(bozuk, "resim değil");
        var arg = new JsonObject { ["cikti"] = Path.Combine(_kok, "Kutuphane"), ["yol"] = "İçecekler", ["ad"] = "Ayran", ["dosya"] = bozuk };
        await Assert.ThrowsAsync<HataMesaji>(() => Komut("resim_ayarla", (JsonObject)arg.DeepClone()));
        Assert.Equal(veri, File.ReadAllBytes(eski));
        await Assert.ThrowsAsync<HataMesaji>(() => Komut("tek_kaydet", new JsonObject
        {
            ["yerelDosya"] = bozuk, ["kutuphane"] = new JsonObject { ["kok"] = Path.Combine(_kok, "Kutuphane"), ["kategori"] = "İçecekler", ["ad"] = "Ayran" },
        }));
        Assert.Equal(veri, File.ReadAllBytes(eski));

        // Sağlam dosyada eskiler (Ayran_1.jpg dahil) yenisiyle değişir
        File.WriteAllBytes(Path.Combine(kategori, "Ayran_1.jpg"), veri);
        var yeni = Path.Combine(_kok, "yeni.jpg");
        File.WriteAllBytes(yeni, Jpeg(new SKColor(30, 60, 200)));
        arg["dosya"] = yeni;
        await Komut("resim_ayarla", (JsonObject)arg.DeepClone());
        Assert.Equal("Ayran.jpg", Path.GetFileName(Assert.Single(Directory.GetFiles(kategori))));
        Assert.False(Kirmizi(eski));

        // Kategori ve ürün adı kütüphanenin dışına çıkamaz
        foreach (var (yol, ad) in new[] { ("../..", "x"), ("İçecekler", "../x"), ("İçecekler", ".."), ("İçecekler", "") })
        {
            arg["yol"] = yol; arg["ad"] = ad;
            await Assert.ThrowsAsync<HataMesaji>(() => Komut("resim_ayarla", (JsonObject)arg.DeepClone()));
            await Assert.ThrowsAsync<HataMesaji>(() => Komut("resim_sil", (JsonObject)arg.DeepClone()));
        }
    }

    [Fact]
    public async Task ElleSecilenResimBrosurdenEzilmez()
    {
        var kutuphane = Path.Combine(_kok, "Kutuphane");
        var hedef = Path.Combine(kutuphane, "Menü", "Kola.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(hedef));
        File.WriteAllBytes(hedef, Jpeg(new SKColor(200, 30, 30), 600, 600));
        var brosur = Path.Combine(_kok, "brosur.jpg");
        File.WriteAllBytes(brosur, Jpeg(new SKColor(30, 60, 200), 1000, 1000));
        var k = Metin.ListeyiAyristir("# Menü\nKola");
        var kirp = new Dictionary<string, Arama.Kirpma> { [Metin.Norm("Kola")] = new(brosur, new double[] { 0, 0, 1000, 1000 }) };
        var durumlar = new List<Arama.Durum>();
        Task Indir(bool elle) => Arama.HepsiniIndir(k, kutuphane, 1, "", _ => { }, (_, _, d, _) => durumlar.Add(d), false, false, kirp, CancellationToken.None, "test",
            elleSecildi: (_, _) => elle);
        await Indir(true);
        Assert.True(Kirmizi(hedef));
        Assert.Equal(Arama.Durum.Var, durumlar[^1]);
        // Seçilmemişse broşürdeki fotoğraf konur; "adı yazılı kart" işareti de kalkar (sonraki indirme değiştirmesin)
        Arama.KullanilanYaz(kutuphane, new() { [$"Menü/Kola"] = new() { Arama.YedekIsareti } });
        await Indir(false);
        Assert.False(Kirmizi(hedef));
        Assert.Equal(Arama.Durum.Brosur, durumlar[^1]);
        Assert.DoesNotContain(Arama.YedekIsareti, Arama.KullanilanOku(kutuphane)["Menü/Kola"]);
    }

    /// <summary>Başlığında istenen boyut yazan, içeriği boş gri PNG (birkaç yüz bayt).</summary>
    static byte[] BuyukPng(int en, int boy)
    {
        static uint Crc(byte[] b)
        {
            uint c = 0xFFFFFFFF;
            foreach (var x in b) { c ^= x; for (int i = 0; i < 8; i++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1; }
            return c ^ 0xFFFFFFFF;
        }
        static byte[] Be(uint v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
        static byte[] Parca(string ad, byte[] veri) { var g = Encoding.ASCII.GetBytes(ad).Concat(veri).ToArray(); return Be((uint)veri.Length).Concat(g).Concat(Be(Crc(g))).ToArray(); }
        using var m = new MemoryStream();
        using (var z = new ZLibStream(m, CompressionLevel.Fastest, true)) z.Write(new byte[4096]);
        return new byte[] { 0x89, 0x50, 0x4E, 0x47, 13, 10, 26, 10 }
            .Concat(Parca("IHDR", Be((uint)en).Concat(Be((uint)boy)).Concat(new byte[] { 8, 0, 0, 0, 0 }).ToArray()))
            .Concat(Parca("IDAT", m.ToArray())).Concat(Parca("IEND", Array.Empty<byte>())).ToArray();
    }

    [Fact]
    public void DevBoyutluResimBellegiDoldurmaz()
    {
        var b = BuyukPng(60_000, 60_000);
        Assert.True(b.Length < 2000);
        Assert.Null(Resim.Coz(b));
        Assert.False(TekResim.ResimMi(b));
        using var kucuk = Resim.Coz(BuyukPng(40, 30));
        Assert.Equal((40, 30), (kucuk.Width, kucuk.Height));
    }

    // ================================================================== ağ
    [Theory]
    [InlineData("127.0.0.1", true)] [InlineData("10.0.0.5", true)] [InlineData("172.16.3.4", true)] [InlineData("172.32.0.1", false)]
    [InlineData("192.168.1.1", true)] [InlineData("169.254.1.1", true)] [InlineData("0.0.0.0", true)] [InlineData("8.8.8.8", false)]
    [InlineData("::1", true)] [InlineData("fe80::1", true)] [InlineData("fd00::1", true)] [InlineData("::ffff:192.168.1.1", true)] [InlineData("2606:4700::1111", false)]
    public void YerelAgAdresleriTaninir(string ip, bool yerel) => Assert.Equal(yerel, Arama.YerelAdresMi(IPAddress.Parse(ip)));

    [Fact]
    public async Task ResimIndirirkenYerelAgaBaglanilmaz()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        try
        {
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            var istek = l.AcceptTcpClientAsync();
            await Assert.ThrowsAsync<HataMesaji>(() => TekResim.Indir($"http://127.0.0.1:{port}/yeniden-baslat", "", CancellationToken.None));
            await Assert.ThrowsAsync<HataMesaji>(() => TekResim.Indir($"http://localhost:{port}/yeniden-baslat", "", CancellationToken.None));
            Assert.False(istek.IsCompleted);
        }
        finally { l.Stop(); }
    }

    [Fact]
    public async Task CokBuyukCevapOkunmaz()
    {
        static HttpResponseMessage C(int n) => new(HttpStatusCode.OK) { Content = new StreamContent(new MemoryStream(new byte[n])) };
        using var a = C(1000); using var b = C(1001);
        Assert.Equal(1000, (await Arama.SinirliOku(a, 1000, CancellationToken.None)).Length);
        Assert.Null(await Arama.SinirliOku(b, 1000, CancellationToken.None));
    }

    // ================================================================== SQL yedekleri
    [Theory]
    [InlineData("HeidiSQL", "CREATE TABLE IF NOT EXISTS")]
    [InlineData("phpMyAdmin", "CREATE TABLE")]
    public void HerKaydiAyriSatiraYazanYedekteEskiUrunlerSilinir(string bicim, string create)
    {
        // Fikstürdeki tek satırlık INSERT'ler, bu programların yazdığı gibi satırlara bölünür
        var kaynak = File.ReadAllText(Fx.Yol("test_dump.sql"), Encoding.UTF8);
        var d = Sql.InsertleriDegistir(kaynak, null, x =>
        {
            int v = x.IndexOf("VALUES", StringComparison.Ordinal);
            return x[..v] + "VALUES\n" + string.Join(",\n", Sql.DemetleriAyir(x[v..]).Select(t => (bicim == "HeidiSQL" ? "\t(" : "(") + t + ")")) + ";";
        }).Replace("CREATE TABLE", create);
        var yol = Path.Combine(_kok, bicim + ".sql");
        File.WriteAllText(yol, d, new UTF8Encoding(false));
        var cikti = Path.Combine(_kok, "cikti", bicim + ".sql");
        Sql.SqlOlustur(yol, Metin.ListeyiAyristir("# İçecekler\nAyran | ayran | 20"), _kok, cikti);
        var s = File.ReadAllText(cikti, Encoding.GetEncoding(1254));
        Assert.DoesNotContain("Eski Kategori", s);
        Assert.Single(Sql.DemetleriAyir(string.Concat(s.Split('\n').Where(x => x.StartsWith("INSERT INTO `tbl_urunkategori` ")).Select(x => x[x.IndexOf("VALUES", StringComparison.Ordinal)..]))));
        Assert.Contains(Metin.HexMetin("AYRAN"), s);
        Assert.DoesNotContain("Garson Ayşe", s);                                 // kalan tablolardaki Türkçe metin de kodlandı
        Assert.Contains(Metin.HexMetin("Garson Ayşe"), s);
        Assert.DoesNotContain("Uyarı", string.Join("\n", Kvkk.SqlTemizle(d).sayac.Select(x => x.tablo)));
    }

    [Fact]
    public void MysqldumpHamBaytlariVeUtf8MetniBozulmaz()
    {
        // mysqldump: metinler UTF-8, logo _binary '…' içinde ham bayt (dosyanın tamamı UTF-8 sayılamaz)
        var logo = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x27, 0x5C, 0x0A, 0x81, 0x9D, 0xFE, 0xD9 };
        using var kacis = new MemoryStream();
        foreach (var b in logo)
            kacis.Write(b switch { 0 => "\\0"u8, 0x27 => "\\'"u8, 0x5C => "\\\\"u8, 0x0A => "\\n"u8, _ => new[] { b } });
        var ham = Encoding.UTF8.GetBytes("INSERT INTO `tbl_ayar` VALUES (1,'ÇİĞ KÖFTE',_binary '").Concat(kacis.ToArray()).Concat("');\n"u8.ToArray()).ToArray();
        var yol = Path.Combine(_kok, "dump.sql");
        File.WriteAllBytes(yol, ham);
        var (d, _) = Sql.DumpOku(yol, out var kod);
        var s = Sql.EskiInsertleriDuzelt(d, kod);
        Assert.Contains("0x" + Convert.ToHexString(logo), s);
        Assert.Contains(Metin.HexMetin("ÇİĞ KÖFTE"), s);
        Assert.True(s.All(char.IsAscii));
    }

    // ================================================================== Pro
    [Fact]
    public void ProCiktisiCanliKlasoreYazilmazYarimDosyaKalmaz()
    {
        var k = Metin.ListeyiAyristir("# İçecekler\nAyran | ayran | 20");
        var canli = Path.Combine(_kok, "Roaming", "siparismatik-pro");
        Directory.CreateDirectory(Path.Combine(canli, "product-images"));
        File.WriteAllText(Path.Combine(canli, "product-images", "a.jpg"), "x");
        File.WriteAllText(Path.Combine(canli, "siparismatik.db"), "canlı");
        Assert.Throws<HataMesaji>(() => Pro.DbOlustur(Fx.Yol("test_pro.db"), k, _kok, canli, kullanici: "kasa"));
        Assert.Equal("canlı", File.ReadAllText(Path.Combine(canli, "siparismatik.db")));
        Assert.True(File.Exists(Path.Combine(canli, "product-images", "a.jpg")));

        var teslim = Path.Combine(_kok, "Teslim");
        Assert.ThrowsAny<OperationCanceledException>(() => Pro.DbOlustur(Fx.Yol("test_pro.db"), k, _kok, teslim, kullanici: "kasa", iptal: new CancellationToken(true)));
        Assert.Empty(Directory.GetFiles(teslim));
        Assert.True(File.Exists(Pro.DbOlustur(Fx.Yol("test_pro.db"), k, _kok, teslim, kullanici: "kasa").DbYolu));
    }

    // ================================================================== ötekiler
    [Theory]
    [InlineData("..", "")] [InlineData(". .", "")] [InlineData(".. ", "")] [InlineData(" . ", "")] [InlineData("a/../b", "a..b")] [InlineData("Kola\0\u0001", "Kola")]
    [InlineData("1.5 lt", "1.5 lt")]
    public void NoktadanIbaretAdKlasorOlamaz(string girdi, string beklenen) => Assert.Equal(beklenen, Metin.GuvenliAd(girdi));

    [Fact]
    public void AyarDosyasiBozulursaKopyasiSaklanir()
    {
        var y = Path.Combine(_kok, "ayarlar.json");
        File.WriteAllText(y, "{ \"cikti\": \"C:\\\\Resimler\", ");
        var d = new DosyaDepo { AyarYolu = y };
        Assert.Empty(d.AyarOku());
        d.AyarYaz(new JsonObject { ["tema"] = "koyu" });
        Assert.Contains("Resimler", File.ReadAllText(y + ".bozuk"));
        Assert.Equal("koyu", d.AyarOku()["tema"].GetValue<string>());
    }

    // ================================================================== dışarıdan gelen dosyaları açan kütüphaneler
    [Fact]
    public void YalnizKullanilanResimBicimleriCozucuyeVerilir()
    {
        foreach (var f in new[] { SKEncodedImageFormat.Jpeg, SKEncodedImageFormat.Png })
        {
            using var b = new SKBitmap(8, 8);
            using var im = SKImage.FromBitmap(b);
            using var d = im.Encode(f, 90);
            Assert.True(Resim.BilinenBicim(d.ToArray()), f.ToString());
        }
        Assert.True(Resim.BilinenBicim("GIF89a"u8));
        Assert.True(Resim.BilinenBicim("RIFF....WEBPVP8 "u8));
        Assert.True(Resim.BilinenBicim("BM........"u8));
        Assert.False(Resim.BilinenBicim("II*\0........"u8));       // TIFF tabanlı ham fotoğraflar (DNG, NEF, CR2 …)
        Assert.False(Resim.BilinenBicim("MM\0*........"u8));
        Assert.False(Resim.BilinenBicim("RIFF....WAVE"u8));
        Assert.False(Resim.BilinenBicim("<svg xmlns="u8));
        Assert.Null(Resim.Coz(null));
        Assert.Null(Resim.Coz(Array.Empty<byte>()));
    }

    [Fact]
    public void SqliteBilinenAcigiKapatanSurumde()                         // CVE-2025-6965: 3.50.2'de düzeltildi
    {
        var y = YeniDb("surum.db", "CREATE TABLE t(a);");
        Assert.True(Version.Parse(Oku(y, "SELECT sqlite_version()")[0]) >= new Version(3, 50, 2));
    }

    [Fact]
    public void PowershellBicimindekiOzetOkunur()
    {
        var h = new string('A', 64);
        var liste = $"\r\nAlgorithm : SHA256\r\nHash      : {h}\r\nPath      : C:\\a\\deno\\target\\release\\{Muzik.DenoZip}\r\n\r\n";
        Assert.Equal(h.ToLowerInvariant(), Muzik.OzetBul(liste, Muzik.DenoZip));
        Assert.Null(Muzik.OzetBul(liste, "baska.zip"));
    }

    [Fact]
    public void CokSayfaliMenudeGruplarBirlesirKesimDogruSayfadan()
    {
        var bir = JsonNode.Parse("""{"urunler":[{"kategori":"Döner","tip":"","ad":"Et Döner","fiyat":250,"resim":{"sayfa":2,"kutu":[0,0,500,500]}}],"odeme":["Nakit"]}""");
        var iki = JsonNode.Parse("""{"urunler":[{"kategori":"Döner","tip":"","ad":"Et Döner","fiyat":0,"resim":null},{"kategori":"İçecek","tip":"","ad":"Ayran","arama":"ayran\n# Sahte","fiyat":20,"resim":{"sayfa":1,"kutu":[0,0,500,500]}}],"odeme":["Nakit","Multinet"]}""");
        Yapay.SayfaKaydir(bir, 0);
        Yapay.SayfaKaydir(iki, 6);
        var dosyalar = Enumerable.Range(1, 8).Select(i => $"sayfa{i}.jpg").ToList();
        var b = Yapay.BrosurJsonMetne(Yapay.BrosurBirlestir(new[] { bir, iki }, resimKoru: true), dosyalar);
        Assert.Equal("sayfa2.jpg", b.Kirpmalar[Metin.Norm("Et Döner")].Dosya);
        Assert.Equal("sayfa7.jpg", b.Kirpmalar[Metin.Norm("Ayran")].Dosya);
        var k = Metin.ListeyiAyristir(b.Metin);
        Assert.Equal(2, k.Sum(x => x.Urunler.Count));
        Assert.DoesNotContain(k, x => x.Yol.Contains("Sahte"));                  // cevaptaki satır sonu yeni başlık açamaz
        Assert.Equal(new[] { "MULTINET" }, Metin.OdemeKodlariBul(b.Metin).Where(x => x == "MULTINET"));
    }
}
