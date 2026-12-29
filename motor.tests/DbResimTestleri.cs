using System.Text;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using UrunMotor;
using Xunit;

namespace Motor.Tests;

/// <summary>Veritabanlarındaki ürün resimlerini çıkarma: POS SQL, Satış SQL (base64) ve Pro SQLite (dosya yolu).
/// Hepsi sentetik: gerçek müşteri verisi yok.</summary>
public class DbResimTestleri
{
    static byte[] Jpeg(int g = 64, int y = 48, SKColor? renk = null)
    {
        using var bmp = new SKBitmap(g, y);
        using (var c = new SKCanvas(bmp)) c.Clear(renk ?? SKColors.OrangeRed);
        return Resim.Jpeg(bmp, 90);
    }

    static string GeciciKlasor()
    {
        var k = Path.Combine(Path.GetTempPath(), "dbresim_test_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(k);
        return k;
    }

    const string Tablolar = """
        CREATE TABLE `tbl_urun` (
          `urunid` int(11) NOT NULL AUTO_INCREMENT,
          `urunkategoriad` varchar(100) DEFAULT NULL,
          `urunad` varchar(255) DEFAULT NULL,
          `urunresim` mediumblob,
          PRIMARY KEY (`urunid`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8;
        CREATE TABLE `tbl_musteri` (
          `musteriid` int(11) NOT NULL AUTO_INCREMENT,
          `musteriad` varchar(255) DEFAULT NULL,
          `musteriresim` mediumblob,
          PRIMARY KEY (`musteriid`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8;
        CREATE TABLE `tbl_hizlikategoriurun` (
          `hizlikategoriurunid` int(11) NOT NULL AUTO_INCREMENT,
          `hizlikategoriid` int(11) DEFAULT NULL,
          `hizliurunid` int(11) DEFAULT NULL,
          `hizliurunad` varchar(100) DEFAULT NULL,
          `hizliurunresim` blob,
          PRIMARY KEY (`hizlikategoriurunid`)
        ) ENGINE=InnoDB DEFAULT CHARSET=utf8;
        """;

    [Fact]
    public void PosSqlUrunResimleriHamVeAdlarHexOlabilir()
    {
        var j = Convert.ToHexString(Jpeg());
        var ad2 = "CONVERT(0x" + Convert.ToHexString(Encoding.UTF8.GetBytes("Çiğ Köfte Dürüm")) + " USING utf8)";
        var dump = Tablolar + "\n" +
            $"INSERT INTO `tbl_urun` VALUES (1,'DÜRÜMLER','Adana Dürüm',X'{j}'),(2,'DÜRÜMLER',{ad2},0x{j}),(3,'X','Resimsiz',NULL);\n" +
            $"INSERT INTO `tbl_musteri` VALUES (1,'Ahmet Yılmaz',X'{j}');\n";
        var l = DbResim.DumpCoz(dump);
        Assert.Equal(new[] { "Adana Dürüm", "Çiğ Köfte Dürüm" }, l.Select(x => x.ad).ToArray());   // kategori adı değil ürün adı
        Assert.DoesNotContain(l, x => x.ad.Contains("Ahmet"));                                     // kişisel tablo okunmaz
        Assert.All(l, x => Assert.NotNull(Resim.Coz(x.resim)));
    }

    [Fact]
    public void SatisButonResmiBase64MetinCozulur()
    {
        var b64 = Convert.ToBase64String(Jpeg());
        var hex = Convert.ToHexString(Encoding.ASCII.GetBytes(b64));                               // X'2F396A2F…' = "/9j/…"
        Assert.StartsWith("2F396A2F", hex);
        var dump = Tablolar + $"\nINSERT INTO `tbl_hizlikategoriurun` VALUES (1,1,65537,'EKMEK',X'{hex}'),(2,1,65538,'SU',NULL);\n";
        var l = DbResim.DumpCoz(dump);
        var tek = Assert.Single(l);
        Assert.Equal("EKMEK", tek.ad);
        Assert.Equal(0xFF, tek.resim[0]);
    }

    [Fact]
    public void BozukVeyaResimOlmayanBloblarAtlanir()
    {
        Assert.Null(DbResim.ResimBaytlari(Encoding.ASCII.GetBytes("bu bir resim değil, sadece metin")));
        Assert.Null(DbResim.ResimBaytlari(new byte[] { 0xFF, 0xD8, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15 }));
        Assert.Null(DbResim.IkiliDeger("X'ZZ'"));
        Assert.Null(DbResim.MetinDeger("NULL"));
    }

    [Fact]
    public void ProSqliteDosyaYolundanResimBulunurCanliDbDegismez()
    {
        var k = GeciciKlasor();
        var db = Path.Combine(k, "siparismatik.db");
        Directory.CreateDirectory(Path.Combine(k, "product-images"));
        File.WriteAllBytes(Path.Combine(k, "product-images", "u1.jpg"), Jpeg());
        using (var c = new SqliteConnection($"Data Source={db};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE products (id INTEGER PRIMARY KEY, name TEXT, image TEXT DEFAULT '');
                CREATE TABLE members (id INTEGER PRIMARY KEY, name TEXT, image TEXT);
                INSERT INTO products (name, image) VALUES ('LAHMACUN', 'C:\Users\kasa\AppData\Roaming\siparismatik-pro\product-images\u1.jpg'), ('AYRAN', '');
                INSERT INTO members (name, image) VALUES ('Ayşe Kaya', 'C:\x\product-images\u1.jpg');
                """;
            cmd.ExecuteNonQuery();
        }
        var once = File.ReadAllBytes(db);
        var l = DbResim.Oku(db, out var bicim);
        Assert.Equal("Pro (SQLite)", bicim);
        var tek = Assert.Single(l);
        Assert.Equal("LAHMACUN", tek.ad);
        Assert.Equal(once, File.ReadAllBytes(db));                                                // kaynak dosyaya dokunulmaz
    }

    [Fact]
    public void CikarAdBirebirTutarsaBulAyniAdBuyukOlanKalir()
    {
        var hedef = GeciciKlasor();
        var k = GeciciKlasor();
        var d1 = Path.Combine(k, "a.sql");
        var d2 = Path.Combine(k, "b.sql");
        File.WriteAllText(d1, Tablolar + $"\nINSERT INTO `tbl_urun` VALUES (1,'X','Lahmacun',X'{Convert.ToHexString(Jpeg(40, 40))}');\n");
        File.WriteAllText(d2, Tablolar + $"\nINSERT INTO `tbl_urun` VALUES (1,'X','LAHMACUN',X'{Convert.ToHexString(Jpeg(120, 120))}'),(2,'X','Ayran',X'{Convert.ToHexString(Jpeg())}');\n");
        var eski = DbResim.Klasor;
        DbResim.Klasor = hedef;
        try
        {
            var r = DbResim.Cikar(new[] { d1, d2 }, _ => { });
            Assert.Equal(2, r.Count);
            Assert.Equal(2, DbResim.Sayi());
            using (var bmp = Resim.Coz(File.ReadAllBytes(Directory.GetFiles(hedef, "*.jpg").Single(f => Path.GetFileName(f).StartsWith("L", StringComparison.OrdinalIgnoreCase)))))
                Assert.Equal(120, bmp.Width);                                                           // büyük olan kaldı
            Assert.NotNull(DbResim.Bul("lahmacun", ""));
            Assert.NotNull(DbResim.Bul("Ayran", ""));
            Assert.Null(DbResim.Bul("Ayran Büyük Boy Şişe", ""));                                      // birebir değil → internet
        }
        finally { DbResim.Klasor = eski; }
    }
}
