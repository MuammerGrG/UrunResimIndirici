using System.Text;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using UrunMotor;
using Xunit;

namespace Motor.Tests;

/// <summary>Müşterinin veritabanındaki ürün resimleri: POS SQL, Satış SQL (base64) ve Pro (SQLite, dosya yolu).
/// Bütün veriler sentetiktir.</summary>
[Collection("DbResim")]
public class DbResimTestleri
{
    static readonly SKColor Kirmizi = new(200, 30, 30), Yesil = new(30, 160, 60), Mavi = new(30, 60, 200);

    /// <summary>DbResim'in klasörünü test süresince geçici bir klasöre alır.</summary>
    public sealed class Ortam : IDisposable
    {
        readonly string _eski = DbResim.Klasor;
        public readonly string Kok = Path.Combine(Path.GetTempPath(), "vtresim_test_" + Guid.NewGuid().ToString("N")[..8]);
        public string Kutuphane => Path.Combine(Kok, "Urun_Resimleri");
        public Ortam()
        {
            Directory.CreateDirectory(Kok);
            DbResim.Klasor = Path.Combine(Kok, "vt");
            Yerel.Temizle();
        }
        public string Dosya(string ad, string icerik)
        {
            var y = Path.Combine(Kok, ad);
            Directory.CreateDirectory(Path.GetDirectoryName(y));
            File.WriteAllText(y, icerik);
            return y;
        }
        public void Dispose()
        {
            DbResim.Klasor = _eski;
            try { Directory.Delete(Kok, true); } catch { }
        }
    }

    public static byte[] Renkli(SKColor renk, int en = 500, int boy = 370)
    {
        using var bmp = new SKBitmap(en, boy);
        using (var c = new SKCanvas(bmp)) c.Clear(renk);
        return Resim.Jpeg(bmp, 90);
    }

    static string Hex(byte[] b) => Convert.ToHexString(b);

    /// <summary>Dosyadaki resmin ortasındaki renk, hangi kaynaktan geldiğini gösterir.</summary>
    static SKColor Orta(string yol)
    {
        using var b = Resim.Coz(File.ReadAllBytes(yol));
        return b.GetPixel(b.Width / 2, b.Height / 2);
    }
    static void RenkEsit(SKColor beklenen, SKColor gelen) =>
        Assert.True(Math.Abs(beklenen.Red - gelen.Red) < 12 && Math.Abs(beklenen.Green - gelen.Green) < 12 && Math.Abs(beklenen.Blue - gelen.Blue) < 12,
            $"beklenen {beklenen}, gelen {gelen}");

    public const string UrunTablosu = """
        CREATE TABLE `tbl_urun` (
          `urunid` int(11) NOT NULL AUTO_INCREMENT,
          `urunad` varchar(255) DEFAULT NULL,
          `urunad_ing` varchar(255) DEFAULT NULL,
          `urunfiyat` float(10,2) DEFAULT NULL,
          `urunresim` mediumblob,
          PRIMARY KEY (`urunid`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8;

        """;

    const string DigerTablolar = """
        CREATE TABLE `tbl_urunkategori` (
          `urunkategoriid` int(11) NOT NULL AUTO_INCREMENT,
          `kategoriad` varchar(255) DEFAULT NULL,
          `kategoriresim` mediumblob,
          PRIMARY KEY (`urunkategoriid`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8;
        CREATE TABLE `tbl_musteri` (
          `musteriid` int(11) NOT NULL AUTO_INCREMENT,
          `ad` varchar(255) DEFAULT NULL,
          `resim` mediumblob,
          PRIMARY KEY (`musteriid`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8;
        CREATE TABLE `tbl_hizlikategoriurun` (
          `hizlikategoriurunid` int(11) NOT NULL AUTO_INCREMENT,
          `hizlikategoriid` int(11) DEFAULT NULL,
          `hizliurunad` varchar(100) DEFAULT NULL,
          `hizliurunresim` blob,
          PRIMARY KEY (`hizlikategoriurunid`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8;

        """;

    static string PosDokumu(params (string ad, byte[] resim)[] urunler) => UrunTablosu +
        string.Concat(urunler.Select((u, i) => $"INSERT INTO `tbl_urun` VALUES ({i + 1},'{u.ad}',NULL,10.00,{(u.resim == null ? "NULL" : $"X'{Hex(u.resim)}'")});\n"));

    // ------------------------------------------------------------------ okuma
    [Fact]
    public void PosYedegindenYalnizUrunResimleriOkunur()
    {
        var j = Hex(Renkli(Kirmizi));
        var ad2 = "CONVERT(0x" + Hex(Encoding.UTF8.GetBytes("ÇİĞ KÖFTE; (ACILI), 'BÜYÜK'")) + " USING utf8)";
        var o = DbResim.DumpCoz(UrunTablosu + DigerTablolar +
            $"INSERT INTO `tbl_urun` VALUES (1,'ADANA DÜRÜM',NULL,160.00,X'{j}'),(2,{ad2},'x',220.00,0x{j}),(3,'RESİMSİZ',NULL,1,NULL);\n" +
            $"INSERT INTO `tbl_urunkategori` VALUES (1,'DÜRÜMLER',X'{j}');\n" +
            $"INSERT INTO `tbl_musteri` VALUES (1,'Ayşe Örnek',X'{j}');\n");
        Assert.Equal("SQL yedeği", o.Bicim);
        Assert.Equal(new[] { "ADANA DÜRÜM", "ÇİĞ KÖFTE; (ACILI), 'BÜYÜK'" }, o.Resimler.Select(x => x.Ad).ToArray());   // kategori ve müşteri yok
        Assert.All(o.Resimler, x => Assert.Equal((500, 370), (x.En, x.Boy)));
    }

    [Fact]
    public void SatisYedegindekiBase64ResimCozulur()
    {
        var hex = Hex(Encoding.ASCII.GetBytes(Convert.ToBase64String(Renkli(Yesil, 217, 123))));
        Assert.StartsWith("2F396A2F", hex);                                                       // "/9j/"
        var o = DbResim.DumpCoz(DigerTablolar + $"INSERT INTO `tbl_hizlikategoriurun` VALUES (1,1,'EKMEK',X'{hex}'),(2,1,'SU',NULL);\n");
        Assert.Equal("Satış SQL yedeği", o.Bicim);
        var tek = Assert.Single(o.Resimler);
        Assert.Equal("EKMEK", tek.Ad);
        Assert.Equal((217, 123), (tek.En, tek.Boy));
    }

    [Fact]
    public void BaskaProgramlarinYedekleriDeOkunur()
    {
        using var ortam = new Ortam();
        var j = Renkli(Mavi, 300, 300);
        // HeidiSQL / phpMyAdmin: sütun listesi, her satır ayrı, _binary 0x…
        var o = DbResim.DumpCoz(UrunTablosu + $"INSERT INTO `tbl_urun` (`urunid`, `urunresim`, `urunad`) VALUES\n\t(1, _binary 0x{Hex(j)}, 'İSKENDER'),\n\t(2, NULL, 'AYRAN');\n");
        Assert.Equal("İSKENDER", Assert.Single(o.Resimler).Ad);
        // mysqldump: kaçışlı ham baytlar. Yorum parçası bütün bayt değerlerini içerir; adlar UTF-8
        var ham = j.Take(2).Concat(new byte[] { 0xFF, 0xFE, 0x01, 0x02 }).Concat(Enumerable.Range(0, 256).Select(x => (byte)x)).Concat(j.Skip(2)).ToArray();
        var ms = new MemoryStream();
        void Yaz(string s) => ms.Write(Encoding.UTF8.GetBytes(s));
        Yaz(UrunTablosu.Replace("\r\n", "\n") + "INSERT INTO `tbl_urun` VALUES (1,'ŞİŞ TAVUK',NULL,1,_binary '");
        foreach (var b in ham)
            if (b switch { 0 => "\\0", (byte)'\n' => "\\n", (byte)'\r' => "\\r", (byte)'\\' => "\\\\", (byte)'\'' => "\\'", (byte)'"' => "\\\"", 0x1A => "\\Z", _ => null } is { } k) Yaz(k);
            else ms.WriteByte(b);
        Yaz("'),(2,'ÇAY',NULL,1,NULL);\n");
        var dosya = Path.Combine(ortam.Kok, "mysqldump.sql");
        File.WriteAllBytes(dosya, ms.ToArray());
        var tek = Assert.Single(DbResim.Oku(dosya).Resimler);
        Assert.Equal("ŞİŞ TAVUK", tek.Ad);
        Assert.Equal(ham, tek.Veri);
    }

    [Fact]
    public void ResimOlmayanDegerlerAtlanir()
    {
        Assert.Null(DbResim.ResimCoz(null));
        Assert.Null(DbResim.ResimCoz(Encoding.ASCII.GetBytes("bu bir resim değil, yalnızca uzunca bir metin")));
        Assert.Null(DbResim.ResimCoz(new byte[] { 0xFF, 0xD8, 0xFF, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22, 23, 24, 25 }));
        Assert.Null(DbResim.MetinDeger("NULL"));
        Assert.Empty(DbResim.DumpCoz(PosDokumu(("X", null)) + "INSERT INTO `tbl_urun` VALUES (9,'Y',NULL,1,X'ZZ');").Resimler);
    }

    // ------------------------------------------------------------------ Pro
    static string ProDb(string klasor, params (string ad, string resim)[] urunler)
    {
        Directory.CreateDirectory(klasor);
        var db = Path.Combine(klasor, "siparismatik.db");
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString());
        c.Open();
        void Calistir(string sql) { using var k = c.CreateCommand(); k.CommandText = sql; k.ExecuteNonQuery(); }
        Calistir("CREATE TABLE products (id INTEGER PRIMARY KEY, name TEXT, image TEXT DEFAULT '')");
        Calistir("CREATE TABLE categories (id INTEGER PRIMARY KEY, name TEXT, image TEXT DEFAULT '')");
        Calistir("CREATE TABLE members (id INTEGER PRIMARY KEY, name TEXT, image TEXT)");
        foreach (var (ad, resim) in urunler) Calistir($"INSERT INTO products (name, image) VALUES ('{ad}', '{resim}')");
        Calistir(@"INSERT INTO categories (name, image) VALUES ('Kebaplar', 'C:\x\product-images\u1.jpg')");
        Calistir(@"INSERT INTO members (name, image) VALUES ('Ayşe Örnek', 'C:\x\product-images\u1.jpg')");
        return db;
    }

    [Fact]
    public void ProResimleriDbninYanindakiKlasordenAlinirKaynakDegismez()
    {
        using var ortam = new Ortam();
        var klasor = Path.Combine(ortam.Kok, "pro");
        var db = ProDb(klasor, ("LAHMACUN", @"C:\Users\kasa\AppData\Roaming\siparismatik-pro\product-images\u1.jpg"), ("AYRAN", ""),
            ("PİDE", @"C:\Users\kasa\AppData\Roaming\siparismatik-pro\product-images\yok.jpg"), ("AĞ", @"\\sunucu\paylasim\u1.jpg"));
        Directory.CreateDirectory(Path.Combine(klasor, "product-images"));
        File.WriteAllBytes(Path.Combine(klasor, "product-images", "u1.jpg"), Renkli(Kirmizi));
        var once = File.ReadAllBytes(db);
        var o = DbResim.Oku(db);
        Assert.Equal("Pro veritabanı", o.Bicim);
        Assert.Equal(new[] { "LAHMACUN", "AĞ" }, o.Resimler.Select(x => x.Ad).ToArray());          // ağ yolu açılmaz, yandaki aynı adlı dosya alınır
        Assert.Equal(1, o.DosyasiYok);
        Assert.Equal(once, File.ReadAllBytes(db));
        Assert.Equal(new[] { "product-images", "siparismatik.db" }, Directory.GetFileSystemEntries(klasor).Select(Path.GetFileName).Order().ToArray());
        Assert.DoesNotContain(Directory.GetDirectories(Path.GetTempPath(), "dbresim_*"), d => DbResim.GeciciMi(Path.GetFileName(d)) && File.Exists(Path.Combine(d, "kopya.db")));
    }

    [Fact]
    public void ProResimKlasoruYoksaSoylenirBaskaKlasordekiAyniAdliDosyaKullanilmaz()
    {
        using var ortam = new Ortam();
        // Bu bilgisayardaki başka bir Pro kurulumu: aynı adlı dosya başka ürüne ait
        var baska = Path.Combine(ortam.Kok, "baska", "product-images", "u1.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(baska));
        File.WriteAllBytes(baska, Renkli(Mavi));
        var db = ProDb(Path.Combine(ortam.Kok, "musteri"), ("LAHMACUN", baska));
        var log = new List<string>();
        var s = DbResim.Hazirla(new[] { db }, log.Add);
        Assert.Null(s.Bul("Lahmacun"));
        Assert.Equal(1, s.Dosyalar.Single().DosyasiYok);
        Assert.Contains(log, x => x.Contains("product-images klasörünü .db dosyasının yanına kopyala"));
    }

    // ------------------------------------------------------------------ eşleştirme
    [Fact]
    public void SayilariFarkliUrunlerKarismaz()
    {
        using var ortam = new Ortam();
        var r = Renkli(Kirmizi);
        var s = DbResim.Hazirla(new[] { ortam.Dosya("a.sql", PosDokumu(("MENÜ 1", r), ("MENÜ 2", r), ("COLA 1 LT", r), ("COLA 2.5 LT", r), ("PORSİYON PATATES", r),
            ("SU 0,5 LT", r), ("DÖNER ET DÜRÜM", r), ("KUTU COLA ZERO", r), ("Kaşarlı Tost", r))) });
        string Ad(string ad) => s.Bul(ad)?.Ad;
        Assert.Equal("MENÜ 1", Ad("Menü 1"));
        Assert.Equal("MENÜ 2", Ad("menü 2"));
        Assert.Null(Ad("Menü 3"));
        Assert.Null(Ad("Menü"));
        Assert.Equal("COLA 1 LT", Ad("Kola 1 lt"));
        Assert.Equal("COLA 2.5 LT", Ad("Cola 2,5lt"));
        Assert.Null(Ad("Kola"));                               // 1 lt mi 2,5 lt mi belli değil
        Assert.Equal("SU 0,5 LT", Ad("Su"));                   // tek ölçüsü var
        Assert.Null(Ad("Su 1,5 lt"));
        Assert.Equal("PORSİYON PATATES", Ad("Patates"));
        Assert.Equal("DÖNER ET DÜRÜM", Ad("Et Döner Dürüm"));
        Assert.Equal("KUTU COLA ZERO", Ad("Kutu Kola Zero"));
        Assert.Equal("Kaşarlı Tost", Ad("KAŞARLI TOST"));
        Assert.Null(Ad("Tost"));
    }

    [Fact]
    public void KendiArsivindeDeSayilarKarismaz()
    {
        using var ortam = new Ortam();
        var arsiv = Path.Combine(ortam.Kok, "arsiv");
        Directory.CreateDirectory(arsiv);
        foreach (var ad in new[] { "Menü 1", "Menü 2", "Cola 1 LT", "Ayran (2)", "Künefe_1" }) File.WriteAllBytes(Path.Combine(arsiv, ad + ".jpg"), Renkli(Mavi));
        Yerel.Temizle();
        string Ad(string ad) => Yerel.Bul(arsiv, ad, "") is { } e ? Path.GetFileNameWithoutExtension(e.Yol) : null;
        Assert.Equal("Menü 2", Ad("Menü 2"));
        Assert.Null(Ad("Menü 3"));
        Assert.Null(Ad("Cola 2.5 lt"));
        Assert.Equal("Cola 1 LT", Ad("cola 1 lt"));
        Assert.Equal("Ayran (2)", Ad("Ayran"));                 // kopya eki
        Assert.Equal("Künefe_1", Ad("Künefe"));
    }

    [Fact]
    public void HerMusterininKendiResmiKullanilir()
    {
        using var ortam = new Ortam();
        var a = ortam.Dosya(Path.Combine("A", "db.sql"), PosDokumu(("LAHMACUN", Renkli(Kirmizi)), ("AYRAN", Renkli(Kirmizi)), ("MENÜ 1", Renkli(Kirmizi))));
        var b = ortam.Dosya(Path.Combine("B", "db.sql"), PosDokumu(("Lahmacun", Renkli(Mavi))));
        RenkEsit(Kirmizi, Orta(DbResim.Hazirla(new[] { a }).Bul("Lahmacun").Yol));
        var s = DbResim.Hazirla(new[] { b });
        RenkEsit(Mavi, Orta(s.Bul("Lahmacun").Yol));                                              // önceki müşterininki değil
        Assert.Null(s.Bul("Ayran"));
        Assert.Equal("AYRAN", s.ArsivBul("Ayran").Ad);                                            // seçili değil ama daha önce okunmuş
        Assert.Null(s.ArsivBul("Menü 1"));                                                        // her işletmede başka bir şey
        // Seçim sırası önceliktir
        RenkEsit(Mavi, Orta(DbResim.Hazirla(new[] { b, a }).Bul("Lahmacun").Yol));
        RenkEsit(Kirmizi, Orta(DbResim.Hazirla(new[] { a, b }).Bul("Lahmacun").Yol));
        // Klasör adlarında ve indekste dosya / dükkân adı geçmez
        Assert.All(Directory.GetDirectories(DbResim.Klasor), d => Assert.Matches("^vt_[0-9a-f]{8}_[0-9a-f]{8}$", Path.GetFileName(d)));
    }

    [Fact]
    public void DosyaDegismediyseYenidenOkunmazDegistiyseOkunur()
    {
        using var ortam = new Ortam();
        var a = ortam.Dosya("db.sql", PosDokumu(("LAHMACUN", Renkli(Kirmizi))));
        var ilk = DbResim.Hazirla(new[] { a });
        var klasor = Assert.Single(Directory.GetDirectories(DbResim.Klasor));
        File.WriteAllText(Path.Combine(klasor, "isaret.txt"), "x");
        Assert.Equal(ilk.Kimlik, DbResim.Hazirla(new[] { a }).Kimlik);
        Assert.True(File.Exists(Path.Combine(klasor, "isaret.txt")));                            // aynı klasör duruyor: yeniden yazılmadı
        // Aynı yola yeni müşterinin yedeği konursa
        File.WriteAllText(a, PosDokumu(("LAHMACUN", Renkli(Mavi)), ("PİDE", Renkli(Mavi))));
        File.SetLastWriteTimeUtc(a, DateTime.UtcNow.AddMinutes(1));
        var yeni = DbResim.Hazirla(new[] { a });
        Assert.NotEqual(ilk.Kimlik, yeni.Kimlik);
        RenkEsit(Mavi, Orta(yeni.Bul("Lahmacun").Yol));
        Assert.Single(Directory.GetDirectories(DbResim.Klasor));                                  // eskisi silindi
        // Okunamayan dosya işi durdurmaz
        var log = new List<string>();
        Assert.NotNull(DbResim.Hazirla(new[] { Path.Combine(ortam.Kok, "yok.sql"), a }, log.Add).Bul("Pide"));
        Assert.Contains(log, x => x.Contains("yok.sql") && x.Contains("okunamadı"));
    }

    // ------------------------------------------------------------------ kütüphaneye koyma
    [Fact]
    public void KutuphanedeResmiOlanUrundeKurallar()
    {
        using var ortam = new Ortam();
        var klasor = Path.Combine(ortam.Kutuphane, "Kebap");
        string Yol(string ad) => Path.Combine(klasor, ad + ".jpg");
        void Koy(string ad, SKColor renk) => Resim.KareJpegKaydet(Renkli(renk), Yol(ad));
        var s = DbResim.Hazirla(new[] { ortam.Dosya("a.sql", PosDokumu(("ADANA", Renkli(Kirmizi)), ("EKMEK", Renkli(Kirmizi, 217, 123)))) });
        var log = new List<string>();
        Arama.VtSonuc Dene(string ad, List<string> k, bool yenile = false, bool ustune = false, DbResim.Secim vt = null) =>
            Arama.VtDene(ad, klasor, k, yenile, vt ?? s, ustune, log.Add);

        // Resmi yok → konur. Tekrar çalıştırınca bir daha konmaz; sonradan değiştirilen resim korunur
        var k1 = new List<string>();
        Assert.Equal(Arama.VtSonuc.Kondu, Dene("Adana", k1));
        RenkEsit(Kirmizi, Orta(Yol("Adana")));
        Koy("Adana", Yesil);
        Assert.Equal(Arama.VtSonuc.ZatenVar, Dene("Adana", k1, ustune: true));
        RenkEsit(Yesil, Orta(Yol("Adana")));
        Assert.Equal(Arama.VtSonuc.Yok, Dene("Adana", k1, yenile: true));                         // "Farklı resim": aynısını verme

        // Başka resmi var: yalnızca "veritabanındakiler" denirse ya da yeniden indirirken
        var k2 = new List<string>();
        Assert.Equal(Arama.VtSonuc.Yok, Dene("Adana", k2));
        RenkEsit(Yesil, Orta(Yol("Adana")));
        Assert.Equal(Arama.VtSonuc.Kondu, Dene("Adana", k2, ustune: true));
        RenkEsit(Kirmizi, Orta(Yol("Adana")));

        // Adı yazılı yedek kart resim sayılmaz
        Koy("Adana", Yesil);
        var k3 = new List<string> { Arama.YedekIsareti };
        Assert.Equal(Arama.VtSonuc.Kondu, Dene("Adana", k3));
        Assert.DoesNotContain(Arama.YedekIsareti, k3);

        // Küçük resim (Satış butonu) hazır resmin yerine geçmez, resim yoksa kullanılır
        Koy("Ekmek", Yesil);
        Assert.Equal(Arama.VtSonuc.Yok, Dene("Ekmek", new(), ustune: true));
        Assert.Equal(Arama.VtSonuc.Yok, Dene("Ekmek", new(), yenile: true));
        File.Delete(Yol("Ekmek"));
        Assert.Equal(Arama.VtSonuc.Kondu, Dene("Ekmek", new()));
        RenkEsit(Kirmizi, Orta(Yol("Ekmek")));

        // Seçenek kapalı ya da ad tutmuyor
        Assert.Equal(Arama.VtSonuc.Yok, Arama.VtDene("Adana", klasor, new(), false, null, true, log.Add));
        Assert.Equal(Arama.VtSonuc.Yok, Dene("Urfa", new(), ustune: true));
    }

    [Fact]
    public async Task TopluIndirmedeInterneteCikmadanVeritabanindanGelir()
    {
        using var ortam = new Ortam();
        var s = DbResim.Hazirla(new[] { ortam.Dosya("a.sql", PosDokumu(("MENÜ 1", Renkli(Kirmizi)), ("MENÜ 2", Renkli(Mavi)), ("AYRAN", Renkli(Kirmizi)))) });
        var k = Metin.ListeyiAyristir("# Menüler\nMenü 1 | menü | 100\nMenü 2 | menü | 120\n# İçecekler\nAyran | ayran | 20");
        var ayran = Path.Combine(Sql.KlasorYolu(ortam.Kutuphane, "İçecekler"), "Ayran.jpg");
        Resim.KareJpegKaydet(Renkli(Yesil), ayran);
        var olay = new List<(string ad, Arama.Durum durum, string resim)>();
        Task<List<string>> Indir(Func<Kategori, Urun, bool> ustune) => Arama.HepsiniIndir(k, ortam.Kutuphane, 1, "", _ => { },
            (_, u, d, r) => olay.Add((u.Ad, d, r)), false, false, null, CancellationToken.None, "test", vt: s, vtUstune: ustune);

        Assert.Empty(await Indir((_, _) => false));
        Assert.Equal(new[] { Arama.Durum.Vt, Arama.Durum.Vt, Arama.Durum.Var }, olay.Select(x => x.durum).ToArray());
        RenkEsit(Kirmizi, Orta(olay[0].resim));
        RenkEsit(Mavi, Orta(olay[1].resim));                                                      // Menü 2'ye Menü 1'in resmi gelmez
        RenkEsit(Yesil, Orta(ayran));                                                             // kütüphanedeki kaldı

        olay.Clear();
        await Indir((_, u) => u.Ad == "Ayran");
        Assert.Equal(new[] { Arama.Durum.Var, Arama.Durum.Var, Arama.Durum.Vt }, olay.Select(x => x.durum).ToArray());
        RenkEsit(Kirmizi, Orta(ayran));
    }
}
