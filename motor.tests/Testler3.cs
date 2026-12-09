using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using UrunMotor;
using Xunit;

namespace Motor.Tests;

/// <summary>Ek testler (2/3): Pro veritabanı güvenliği. Yalnızca yapı + sahte verili test_pro.db kullanılır.</summary>
public static class ProYardim
{
    static SqliteConnection Ac(string db)
    {
        var c = new SqliteConnection($"Data Source={db};Pooling=False");
        c.Open();
        return c;
    }

    /// <summary>Tüm tabloların içeriği (satırlar sıralı) — "veri değişmedi" karşılaştırması için.</summary>
    public static string Veri(string db)
    {
        using var c = Ac(db);
        var tablolar = new List<string>();
        using (var k = c.CreateCommand())
        {
            k.CommandText = "SELECT name FROM sqlite_master WHERE type='table' ORDER BY name";
            using var r = k.ExecuteReader();
            while (r.Read()) tablolar.Add(r.GetString(0));
        }
        var sb = new StringBuilder();
        foreach (var t in tablolar)
        {
            var satirlar = new List<string>();
            using var k = c.CreateCommand();
            k.CommandText = $"SELECT * FROM \"{t}\"";
            using var r = k.ExecuteReader();
            while (r.Read())
                satirlar.Add(string.Join("|", Enumerable.Range(0, r.FieldCount)
                    .Select(i => r.IsDBNull(i) ? "∅" : Convert.ToString(r.GetValue(i), CultureInfo.InvariantCulture))));
            satirlar.Sort(StringComparer.Ordinal);
            sb.Append("## ").Append(t).Append('\n');
            foreach (var s in satirlar) sb.Append(s).Append('\n');
        }
        return sb.ToString();
    }

    public static string Sema(string db)
    {
        using var c = Ac(db);
        using var k = c.CreateCommand();
        k.CommandText = "SELECT type, name, tbl_name, COALESCE(sql,'') FROM sqlite_master WHERE name NOT LIKE 'sqlite_%' ORDER BY type, name";
        using var r = k.ExecuteReader();
        var sb = new StringBuilder();
        while (r.Read()) sb.Append(r.GetString(0)).Append('|').Append(r.GetString(1)).Append('|').Append(r.GetString(2)).Append('|').Append(r.GetString(3)).Append('\n');
        return sb.ToString();
    }

    public static string Pragma(string db, string pragma)
    {
        using var c = Ac(db);
        using var k = c.CreateCommand();
        k.CommandText = "PRAGMA " + pragma;
        using var r = k.ExecuteReader();
        var l = new List<string>();
        while (r.Read()) l.Add(Convert.ToString(r.GetValue(0), CultureInfo.InvariantCulture));
        return string.Join(";", l);
    }

    public static List<object[]> Sorgu(string db, string sql)
    {
        using var c = Ac(db);
        using var k = c.CreateCommand();
        k.CommandText = sql;
        using var r = k.ExecuteReader();
        var l = new List<object[]>();
        while (r.Read())
        {
            var a = new object[r.FieldCount];
            r.GetValues(a);
            l.Add(a);
        }
        return l;
    }

    public static void Wal(string db)
    {
        using var c = Ac(db);
        using var k = c.CreateCommand();
        k.CommandText = "PRAGMA journal_mode=WAL";
        k.ExecuteNonQuery();
    }

    public static string Kopya(string klasor, bool wal = false)
    {
        var db = Path.Combine(klasor, "siparismatik.db");
        File.Copy(Fx.Yol("test_pro.db"), db);
        if (wal) Wal(db);
        SqliteConnection.ClearAllPools();
        return db;
    }

    public static void Sil(string klasor)
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(klasor, true); } catch { }
    }
}

public class ProGeriAlmaTestleri
{
    static List<Kategori> Menu() =>
        Metin.ListeyiAyristir("# Dönerler\nAdana | adana | 200 | Az=150\nTavuk Döner | tavuk döner | 150\n# İçecekler\nAyran | ayran | 20");

    [Theory]
    [InlineData("hata")]
    [InlineData("iptal")]
    public void DbOlusturYaridaKesilinceVeriDegismez(string tur)
    {
        var tmp = Fx.GeciciKlasor();
        try
        {
            var sablon = Path.Combine(tmp, "sablon.db");
            File.Copy(Fx.Yol("test_pro.db"), sablon);
            var sablonVeri = ProYardim.Veri(sablon);
            var sablonBayt = File.ReadAllBytes(sablon);
            var cts = new CancellationTokenSource();
            bool kesildi = false;
            void Log(string m)
            {
                // Demo kayıtları ve eski menü silindikten sonra, yeni menü yazılmadan önce
                if (!m.StartsWith("Eski menü silindi", StringComparison.Ordinal)) return;
                kesildi = true;
                if (tur == "hata") throw new InvalidOperationException("yapay yazma hatası");
                cts.Cancel();
            }
            Directory.CreateDirectory(Path.Combine(tmp, "lib"));
            Exception h = Record.Exception(() => Pro.DbOlustur(sablon, Menu(), Path.Combine(tmp, "lib"), Path.Combine(tmp, "out"),
                log: Log, kullanici: "kasa", opsiyonlar: "Soğanlı, Acılı", iptal: cts.Token));
            Assert.True(kesildi);
            if (tur == "hata") Assert.IsType<InvalidOperationException>(h);
            else Assert.IsAssignableFrom<OperationCanceledException>(h);
            SqliteConnection.ClearAllPools();

            var cikti = Path.Combine(tmp, "out", "siparismatik.db");
            if (File.Exists(cikti))
            {
                Assert.Equal(sablonVeri, ProYardim.Veri(cikti));          // silmeler geri alındı, yarım menü yok
                Assert.Equal("ok", ProYardim.Pragma(cikti, "integrity_check"));
                Assert.Equal(ProYardim.Sema(sablon), ProYardim.Sema(cikti));
            }
            Assert.Equal(sablonBayt, File.ReadAllBytes(sablon));          // şablona hiç dokunulmadı
        }
        finally { ProYardim.Sil(tmp); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DemoTemizleYaridaHataVerinceVeriDegismez(bool wal)
    {
        var tmp = Fx.GeciciKlasor();
        try
        {
            var db = ProYardim.Kopya(tmp, wal);
            var once = ProYardim.Veri(db);
            var sema = ProYardim.Sema(db);
            var h = Assert.Throws<InvalidOperationException>(() => Pro.DemoTemizleDosya(db, m =>
            {
                // DemoTemizle silmeleri yaptıktan sonra, onaydan (commit) önce
                if (m.StartsWith("Demo temizliği:", StringComparison.Ordinal)) throw new InvalidOperationException("yapay hata");
            }));
            Assert.Equal("yapay hata", h.Message);
            SqliteConnection.ClearAllPools();
            Assert.Equal(once, ProYardim.Veri(db));
            Assert.Equal(sema, ProYardim.Sema(db));
            Assert.Equal("ok", ProYardim.Pragma(db, "integrity_check"));
            Assert.Equal(wal ? "wal" : "delete", ProYardim.Pragma(db, "journal_mode"));
            // kilit alındıktan sonra alınan yedek tam ve tutarlı
            var yedek = Assert.Single(Pro.Yedekler(db));
            Assert.Equal(once, ProYardim.Veri(yedek));
        }
        finally { ProYardim.Sil(tmp); }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void KilitliIseKilitMesajiVeDokunulmaz(bool wal)
    {
        var tmp = Fx.GeciciKlasor();
        try
        {
            var db = ProYardim.Kopya(tmp, wal);
            var once = ProYardim.Veri(db);
            var bayt = File.ReadAllBytes(db);
            using (var pos = new SqliteConnection($"Data Source={db};Pooling=False"))
            {
                pos.Open();
                using var k = pos.CreateCommand();
                k.CommandText = "BEGIN IMMEDIATE";       // Pro yazıyor gibi: yazma kilidi başka bağlantıda
                k.ExecuteNonQuery();
                var h = Assert.Throws<HataMesaji>(() => Pro.DemoTemizleDosya(db, _ => { }));
                Assert.Equal(Pro.KilitMesaji, h.Message);
                Assert.Empty(Pro.Yedekler(db));          // kilit alınamadıysa yedek de yok
                k.CommandText = "ROLLBACK";
                k.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();
            Assert.Empty(Directory.GetFiles(tmp, "*.yedek*"));
            Assert.Equal(once, ProYardim.Veri(db));
            if (!wal) Assert.Equal(bayt, File.ReadAllBytes(db));
            Assert.Equal(wal ? "wal" : "delete", ProYardim.Pragma(db, "journal_mode"));
        }
        finally { ProYardim.Sil(tmp); }
    }

    [Fact]
    public void YokVeyaBozukDbIcinAnlasilirHata()
    {
        var tmp = Fx.GeciciKlasor();
        try
        {
            Assert.Throws<HataMesaji>(() => Pro.DemoTemizleDosya(Path.Combine(tmp, "yok.db"), _ => { }));
            Assert.Throws<HataMesaji>(() => Pro.DemoTemizleDosya("", _ => { }));
            var db = ProYardim.Kopya(tmp);
            Assert.Throws<HataMesaji>(() => Pro.DbOlustur(db, Menu(), tmp, tmp, kullanici: "kasa"));   // şablon = çıktı
            Assert.Throws<HataMesaji>(() => Pro.DbOlustur(db, Menu(), tmp, Path.Combine(tmp, "o"), kullanici: "  "));
            Assert.Throws<HataMesaji>(() => Pro.DbOlustur(db, Menu(), tmp, Path.Combine(tmp, "o"), fiyat: 0, kullanici: "kasa"));
        }
        finally { ProYardim.Sil(tmp); }
    }
}

public class ProYedekTestleri
{
    [Fact]
    public void YedeklerAddakiZamanaGoreSiralanirSon3Kalir()
    {
        var tmp = Fx.GeciciKlasor();
        try
        {
            var db = ProYardim.Kopya(tmp);
            string Y(string ad) { var y = Path.Combine(tmp, ad); File.WriteAllText(y, "x"); return y; }
            // dosya tarihleri bilerek ters: sıra addaki zaman damgasından gelmeli
            var a = Y("siparismatik.db.yedek_20250101_101010");      // eski sürüm adı
            var b = Y("siparismatik.db.yedek-20250201-120000");
            var bWal = Y("siparismatik.db.yedek-20250201-120000-wal");
            var c = Y("siparismatik.db.yedek-20250301-090000");
            var d = Y("siparismatik.db.yedek_20250401_080000");
            var ilgisiz1 = Y("siparismatik.db.yedek-notlar.txt");
            var ilgisiz2 = Y("baska.db.yedek-20250501-000000");
            var tarih = new DateTime(2020, 1, 1);
            foreach (var (f, i) in new[] { a, b, c, d }.Select((f, i) => (f, i))) File.SetLastWriteTime(f, tarih.AddDays(-i));
            File.SetLastWriteTime(a, DateTime.Now);

            Assert.Equal(new[] { d, c, b, a }.Select(Path.GetFileName).ToList(), Pro.Yedekler(db).Select(Path.GetFileName).ToList());

            var yeni = Pro.YedekAl(db);
            Assert.Matches(@"siparismatik\.db\.yedek-\d{8}-\d{6}$", yeni);
            Assert.Equal(new[] { yeni, d, c }.Select(Path.GetFileName).ToList(), Pro.Yedekler(db).Select(Path.GetFileName).ToList());
            Assert.False(File.Exists(a));
            Assert.False(File.Exists(b));
            Assert.False(File.Exists(bWal));              // silinen yedeğin yan dosyası da gider
            Assert.True(File.Exists(ilgisiz1));
            Assert.True(File.Exists(ilgisiz2));
            Assert.True(File.Exists(db));
            Assert.Equal("ok", ProYardim.Pragma(yeni, "integrity_check"));
            Assert.Equal(ProYardim.Veri(db), ProYardim.Veri(yeni));
        }
        finally { ProYardim.Sil(tmp); }
    }

    [Fact]
    public void YedekYokkenBosListe()
    {
        var tmp = Fx.GeciciKlasor();
        try { Assert.Empty(Pro.Yedekler(ProYardim.Kopya(tmp))); }
        finally { ProYardim.Sil(tmp); }
    }
}

public class ProTamCalismaTestleri
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PorsiyonOpsiyonVeTirnakliAdlarlaTutarliDb(bool wal)
    {
        var tmp = Fx.GeciciKlasor();
        try
        {
            var sablon = Path.Combine(tmp, "sablon.db");
            File.Copy(Fx.Yol("test_pro.db"), sablon);
            if (wal) ProYardim.Wal(sablon);
            SqliteConnection.ClearAllPools();
            var sema = ProYardim.Sema(sablon);
            var k = Metin.ListeyiAyristir(
                "# Dönerler\nAdana | adana | 200 | Az=150; 1,5=280; \"XL\"=320\nAli'nin Dürümü | dürüm | 150\n# İçecekler\nAyran | ayran | 20");
            var lib = Path.Combine(tmp, "lib");
            Directory.CreateDirectory(lib);
            var r = Pro.DbOlustur(sablon, k, lib, Path.Combine(tmp, "out"), kullanici: "kasa", opsiyonlar: "Soğanlı, Acılı;Acısız");
            SqliteConnection.ClearAllPools();
            Assert.Equal(2, r.Kategori);
            Assert.Equal(3, r.Urun);
            Assert.Equal("ok", ProYardim.Pragma(r.DbYolu, "integrity_check"));
            Assert.Equal("", ProYardim.Pragma(r.DbYolu, "foreign_key_check"));
            Assert.Equal(sema, ProYardim.Sema(r.DbYolu));
            Assert.Equal(wal ? "wal" : "delete", ProYardim.Pragma(r.DbYolu, "journal_mode"));
            Assert.False(File.Exists(r.DbYolu + "-journal"));

            var urunler = ProYardim.Sorgu(r.DbYolu, "SELECT name, price, variants FROM products ORDER BY id");
            Assert.Equal(new[] { "ADANA", "ALİ'NİN DÜRÜMÜ", "AYRAN" }, urunler.Select(x => (string)x[0]).ToArray());
            var v = JsonNode.Parse((string)urunler[0][2]).AsArray();       // tırnaklı porsiyon adıyla da geçerli JSON
            Assert.Equal(new[] { "AZ", "1,5", "\"XL\"" }, v.Select(x => x["name"].GetValue<string>()).ToArray());
            Assert.Equal(new[] { -50.0, 80.0, 120.0 }, v.Select(x => x["price"].GetValue<double>()).ToArray());
            Assert.Equal("", (string)urunler[1][2]);

            // opsiyonlar: içecek dışındaki 2 ürüne 3'er bağ
            var detay = ProYardim.Sorgu(r.DbYolu, "SELECT name FROM detaylar ORDER BY id").Select(x => (string)x[0]).ToList();
            Assert.Contains("SOĞANLI", detay);
            Assert.Contains("ACILI", detay);
            Assert.Contains("ACISIZ", detay);
            Assert.Equal(6L, ProYardim.Sorgu(r.DbYolu, "SELECT COUNT(*) FROM urun_detaylar")[0][0]);
            Assert.Equal(0L, ProYardim.Sorgu(r.DbYolu,
                "SELECT COUNT(*) FROM urun_detaylar d JOIN products p ON p.id=d.product_id JOIN categories c ON c.id=p.category_id WHERE c.name='İÇECEKLER'")[0][0]);
            // eski menü silme kaydı olarak sıraya alındı
            Assert.True((long)ProYardim.Sorgu(r.DbYolu, "SELECT COUNT(*) FROM silinen_kayitlar")[0][0] >= 3);
        }
        finally { ProYardim.Sil(tmp); }
    }
}
