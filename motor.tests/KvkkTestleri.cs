using System.Text;
using Microsoft.Data.Sqlite;
using UrunMotor;
using Xunit;

namespace Motor.Tests;

/// <summary>KVKK: arşiv şifreleme, saklama süresi imhası, imha kaydı, anonim kopya ve temizlik korumaları.</summary>
[Collection("Statik")]
public class KvkkTestleri : IDisposable
{
    readonly string _kok;
    readonly string _firmalar;

    public KvkkTestleri()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        _kok = Path.Combine(Path.GetTempPath(), "kvkk_test_" + Guid.NewGuid().ToString("N"));
        _firmalar = Path.Combine(_kok, "Firmalar");
        Directory.CreateDirectory(_firmalar);
        Kvkk.KayitYolu = Path.Combine(_kok, "veri", "imha_kaydi.txt");
        Temizlik.CanliYollariAyarla(null, null);
    }

    public void Dispose()
    {
        Temizlik.CanliYollariAyarla(null, null);
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_kok, true); } catch { }
    }

    static readonly string[] KisiselMetinler =
    {
        "TEST ŞİŞ", "Garson Ayşe", "02320000000", "Örnek Mah. Gül Sok", "DENEME",   // SQL fikstürleri
        "Test Döner Evi", "Gerçek Üye", "Demo Üye", "Gerçek Kasiyer", "Demo Garson", // Pro fikstürü
    };

    static List<string> Tablo(string db, string sql)
    {
        using var c = new SqliteConnection($"Data Source={db};Pooling=False;Mode=ReadOnly");
        c.Open();
        using var k = c.CreateCommand();
        k.CommandText = sql;
        using var r = k.ExecuteReader();
        var l = new List<string>();
        while (r.Read()) l.Add(Convert.ToString(r.GetValue(0), System.Globalization.CultureInfo.InvariantCulture));
        return l;
    }

    static long Say(string db, string tablo) => long.Parse(Tablo(db, $"SELECT COUNT(*) FROM \"{tablo}\"")[0]);

    static bool BaytlardaVar(string dosya, string metin)
    {
        var b = File.ReadAllBytes(dosya);
        foreach (var kod in new[] { Encoding.UTF8, Encoding.GetEncoding(1254) })
        {
            var aranan = kod.GetBytes(metin);
            for (int i = 0; i + aranan.Length <= b.Length; i++)
                if (b.AsSpan(i, aranan.Length).SequenceEqual(aranan)) return true;
        }
        return false;
    }

    string ProKopya(string ad = "siparismatik.db")
    {
        var y = Path.Combine(_kok, "kaynak", ad);
        Directory.CreateDirectory(Path.GetDirectoryName(y));
        File.Copy(Fx.Yol("test_pro.db"), y, true);
        // Ürün resmi yolunda Windows kullanıcı adı
        using (var c = new SqliteConnection($"Data Source={y};Pooling=False"))
        {
            c.Open();
            using var k = c.CreateCommand();
            k.CommandText = @"UPDATE products SET image='C:\Users\Ahmet Yilmaz\AppData\Roaming\siparismatik-pro\product-images\p1.jpg' WHERE id=1";
            k.ExecuteNonQuery();
        }
        SqliteConnection.ClearAllPools();
        return y;
    }

    // ------------------------------------------------------------------ şifreleme
    [Fact]
    public void SifreleCozGidisDonus()
    {
        var anahtar = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
        foreach (var n in new[] { 0, 1, 1000, (1 << 20) - 1, 1 << 20, (1 << 20) + 1, 3_000_000 })
        {
            var veri = System.Security.Cryptography.RandomNumberGenerator.GetBytes(n);
            using var s = new MemoryStream();
            Arsiv.Sifrele(anahtar, new MemoryStream(veri), s);
            var sifreli = s.ToArray();
            using var d = new MemoryStream();
            Arsiv.Coz(anahtar, new MemoryStream(sifreli), d);
            Assert.Equal(veri, d.ToArray());
            // bozulan bayt ve kesilen dosya fark edilir
            var bozuk = (byte[])sifreli.Clone();
            bozuk[^1] ^= 1;
            Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => Arsiv.Coz(anahtar, new MemoryStream(bozuk), new MemoryStream()));
            Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => Arsiv.Coz(anahtar, new MemoryStream(sifreli[..^1]), new MemoryStream()));
        }
    }

    [Fact]
    public void ArsivKopyasiSifreliVeSeffafCozulur()
    {
        var firma = Path.Combine(_firmalar, "Test Döner Evi");
        var enc = Arsiv.Sakla(firma, Fx.Yol("test_dump.sql"));
        Assert.True(Arsiv.SifreliMi(enc));
        Assert.False(BaytlardaVar(enc, "tbl_ayar"));
        Assert.False(BaytlardaVar(Arsiv.AnahtarYolu(firma), "tbl_"));
        Assert.Equal(File.ReadAllBytes(Fx.Yol("test_dump.sql")), Arsiv.CozBellek(enc));
        // Uygulama düz adı isterse .enc kopyası geçici olarak çözülür, sonra silinir
        string gecici;
        using (var g = Arsiv.Hazirla(Path.Combine(firma, "test_dump.sql")))
        {
            Assert.True(g.Cozuldu);
            gecici = g.Yol;
            Assert.Equal("TEST ŞİŞ & ÇİĞ KÖFTE", Sql.FirmaAdiBul(g.Yol));
            Assert.StartsWith(firma, g.Yol);   // çözülen kopya firma arşivinin içinde
        }
        Assert.False(File.Exists(gecici));
        Assert.False(Directory.Exists(Path.Combine(firma, Arsiv.CalismaKlasoru)));
    }

    [Fact]
    public void AnahtarSilinceDosyaOkunamaz()
    {
        var firma = Path.Combine(_firmalar, "A");
        var enc = Arsiv.Sakla(firma, Fx.Yol("test_dump.sql"));
        Temizlik.Imha(Arsiv.AnahtarYolu(firma), Temizlik.ImhaYontemi.KriptoImha, _firmalar);
        Assert.False(File.Exists(Arsiv.AnahtarYolu(firma)));
        Assert.Throws<HataMesaji>(() => Arsiv.CozBellek(enc));
        Arsiv.Anahtar(firma, olustur: true);           // yeni anahtar eskisini açamaz
        Assert.Throws<HataMesaji>(() => Arsiv.CozBellek(enc));
    }

    // ------------------------------------------------------------------ seçici imha
    [Fact]
    public void SqlDokumundenKisiselVeriSilinirMenuKalir()
    {
        var (metin, sayac) = Kvkk.SqlTemizleBayt(File.ReadAllBytes(Fx.Yol("test_dump.sql")));
        var t = Encoding.UTF8.GetString(metin);
        Assert.DoesNotContain("INSERT INTO `tbl_ayar`", t);
        Assert.DoesNotContain("INSERT INTO `tbl_eleman`", t);
        // Ödeme yöntemi tanımları işletme yapılandırmasıdır (kişisel veri değil): saklanır
        Assert.Contains("INSERT INTO `tbl_odemetipi` VALUES (1,'NAKIT','Nakit'", t);
        Assert.Contains("CREATE TABLE `tbl_ayar`", t);                       // yapı kalır, içe aktarılabilir
        Assert.Contains("INSERT INTO `tbl_urunkategori` VALUES (1,NULL,NULL,'N',1,'Eski Kategori'", t);
        foreach (var s in KisiselMetinler) Assert.DoesNotContain(s, t);
        Assert.Contains(sayac, x => x.tablo == "tbl_eleman" && x.satir == 2);
        Assert.DoesNotContain(sayac, x => x.tablo == "tbl_odemetipi");

        // CRLF ve Satış dökümü: personel adları boşalır, ürün / hızlı buton kalır, ";" içeren değer bozulmaz
        var crlf = Encoding.UTF8.GetString(Kvkk.SqlTemizleBayt(File.ReadAllBytes(Fx.Yol("test_dump_crlf.sql"))).metin);
        Assert.Contains("\r\n", crlf);
        Assert.DoesNotContain("TEST ŞİŞ", crlf);
        var (satis, _) = Kvkk.SqlTemizle(File.ReadAllText(Fx.Yol("test_satis.sql"), Encoding.UTF8));
        Assert.DoesNotContain("DENEME", satis);
        Assert.Contains("'ESKİ BUTON'", satis);
        Assert.Contains("'ŞEKER; KÜP'", satis);
        Assert.Contains("X'2F396A2F34'", satis);
        var urunler = Sql.DemetleriAyir(satis.Split('\n').First(l => l.StartsWith("INSERT INTO `tbl_urun` ")));
        Assert.Equal(2, urunler.Count);
    }

    [Fact]
    public void ProVeritabanindanKisiselVeriSilinirMenuKalir()
    {
        var db = ProKopya();
        var sayac = Kvkk.SqliteTemizle(db);
        foreach (var t in new[] { "members", "member_adresleri", "orders", "order_items", "payments", "users", "settings", "firmalar",
                     "shifts", "sms_history", "printers", "yazici_eslesme" })
            Assert.Equal(0, Say(db, t));
        Assert.Equal(4, Say(db, "payment_methods"));                        // ödeme yöntemi tanımları kalır
        Assert.Equal("Yemek Kartı (Sodexo)", Tablo(db, "SELECT name FROM payment_methods WHERE id=3")[0]);
        Assert.DoesNotContain(sayac, x => x.tablo == "payment_methods");
        Assert.Equal(1, Say(db, "categories"));
        Assert.Equal(2, Say(db, "products"));
        Assert.Equal(1, Say(db, "detaylar"));
        Assert.Equal(1, Say(db, "urun_detaylar"));
        Assert.Equal("ok", Tablo(db, "PRAGMA integrity_check")[0]);
        Assert.Equal(@"C:\Users\kullanici\AppData\Roaming\siparismatik-pro\product-images\p1.jpg", Tablo(db, "SELECT image FROM products WHERE id=1")[0]);
        Assert.Equal("", Tablo(db, "SELECT printer_ids FROM categories")[0]);
        Assert.Contains(sayac, x => x.tablo == "users" && x.satir == 3);
        SqliteConnection.ClearAllPools();
        // secure_delete + VACUUM: silinen kişisel veriler dosyanın baytlarında da kalmaz
        foreach (var s in new[] { "Test Döner Evi", "Gerçek Üye", "Gerçek Kasiyer", "Demo Garson", "Ahmet Yilmaz" })
            Assert.False(BaytlardaVar(db, s), s);
        Assert.False(File.Exists(db + "-wal"));
    }

    [Fact]
    public void FirmaImhasiTamAkis()
    {
        var firma = Path.Combine(_firmalar, "Test Döner Evi");
        Arsiv.Sakla(firma, Fx.Yol("test_dump.sql"), "db_siparismatik.sql");
        var pro = ProKopya();
        Pro.YedekAl(pro);                                                   // yedek (kişisel veri içerir)
        Arsiv.Sakla(firma, pro);
        Arsiv.Sakla(firma, Directory.GetFiles(Path.GetDirectoryName(pro), "*.yedek-*")[0]);
        File.Copy(Fx.Yol("test_satis.sql"), Path.Combine(firma, "Test Döner Evi satış.sql"));   // eski sürümün düz dosyası
        File.Copy(Fx.Yol("test_pro.db"), Path.Combine(firma, "eski.db"));
        File.WriteAllText(Path.Combine(firma, "eski.db.yedek_20261101_101010"), "Gerçek Üye");
        File.WriteAllText(Path.Combine(firma, "menu.xlsx"), "Test Döner Evi");
        File.WriteAllText(Path.Combine(firma, "liste.txt"), "# Dönerler\nTavuk Döner");
        Directory.CreateDirectory(Path.Combine(firma, "product-images"));
        File.WriteAllBytes(Path.Combine(firma, "product-images", "u1.jpg"), new byte[] { 1, 2, 3 });

        Assert.Empty(Kvkk.SuresiDolanlar(_firmalar, 15, DateTime.Now.AddDays(10)));
        Assert.Single(Kvkk.SuresiDolanlar(_firmalar, 15, DateTime.Now.AddDays(16)));
        Assert.Single(Kvkk.SuresiDolanlar(_firmalar, 400, DateTime.Now.AddDays(181)));   // en fazla 180 gün

        var r = Kvkk.FirmaImha(firma, _firmalar, "test", null);
        SqliteConnection.ClearAllPools();
        Assert.False(Directory.Exists(firma));
        Assert.Matches(@"^firma-[0-9a-f]{8}$", Path.GetFileName(r.YeniKlasor));
        var kalan = Directory.GetFiles(r.YeniKlasor).Select(Path.GetFileName).ToList();
        Assert.DoesNotContain(kalan, f => f.EndsWith(".enc") || f == Arsiv.AnahtarDosyasi || f.Contains(".yedek") || f.EndsWith(".xlsx") || f.Contains("Döner"));
        Assert.Contains("liste-1.txt", kalan);
        Assert.True(File.Exists(Path.Combine(r.YeniKlasor, "product-images", "u1.jpg")));
        foreach (var f in Directory.GetFiles(r.YeniKlasor, "menu-*"))
        {
            foreach (var s in KisiselMetinler) Assert.False(BaytlardaVar(f, s), $"{Path.GetFileName(f)}: {s}");
            if (f.EndsWith(".db"))
            {
                Assert.Equal("ok", Tablo(f, "PRAGMA integrity_check")[0]);
                Assert.Equal(0, Say(f, "members"));
                Assert.Equal(2, Say(f, "products"));
            }
        }
        Assert.Contains(Directory.GetFiles(r.YeniKlasor, "menu-*.sql"), f => File.ReadAllText(f).Contains("Eski Kategori"));

        // imha kaydı: kişisel veri yok, firma kodu var
        var kayit = File.ReadAllText(Kvkk.KayitYolu);
        Assert.Contains(r.FirmaKodu, kayit);
        foreach (var s in KisiselMetinler) Assert.DoesNotContain(s, kayit);
        Assert.DoesNotContain("Döner", kayit);
        Assert.Contains("\"tablo\":\"members\"", kayit);
        Assert.Single(Kvkk.KayitOku());
        Assert.Throws<HataMesaji>(() => Kvkk.FirmaImha(r.YeniKlasor, _firmalar, "test", null));   // ikinci kez olmaz
        Assert.Contains(Kvkk.Durum(_firmalar, 15, DateTime.Now), d => d.ImhaEdildi && d.Ad == r.FirmaKodu);
    }

    [Fact]
    public void ImhaArsivDisinaVeCanliDbyeDokunmaz()
    {
        var disari = Path.Combine(_kok, "onemli.sql");
        File.WriteAllText(disari, "x");
        Assert.Throws<InvalidOperationException>(() => Temizlik.Imha(disari, Temizlik.ImhaYontemi.Kalici, _firmalar));
        Assert.Throws<InvalidOperationException>(() => Temizlik.Imha(_firmalar, Temizlik.ImhaYontemi.Kalici, _firmalar));
        var firma = Path.Combine(_firmalar, "Canli");
        Directory.CreateDirectory(firma);
        var canli = Path.Combine(firma, "siparismatik.db");
        File.Copy(Fx.Yol("test_pro.db"), canli);
        Temizlik.CanliYollariAyarla(new[] { canli });
        Assert.Throws<InvalidOperationException>(() => Temizlik.Imha(canli, Temizlik.ImhaYontemi.Kalici, _firmalar));
        var once = File.ReadAllBytes(canli);
        File.WriteAllText(Path.Combine(firma, "eski.sql"), "INSERT INTO `tbl_ayar` VALUES (1,'x');");
        Assert.Throws<HataMesaji>(() => Kvkk.FirmaImha(firma, _firmalar, "test", null));
        SqliteConnection.ClearAllPools();
        Assert.Equal(once, File.ReadAllBytes(canli));                       // canlı db olduğu gibi, klasör adı da
        Assert.True(File.Exists(Path.Combine(firma, "eski.sql")));
        Assert.Equal(1, Kvkk.EskiDuzleriSifrele(_firmalar, _ => { }));      // yalnızca eski.sql şifrelenir, canlı db değil
        Assert.Equal(once, File.ReadAllBytes(canli));
        Assert.True(File.Exists(disari));
        Assert.Throws<HataMesaji>(() => Kvkk.KokDenetle(Path.GetPathRoot(_kok)));
    }

    [Fact]
    public void EskiDuzDosyalarSifrelenirSureKorunur()
    {
        var firma = Path.Combine(_firmalar, "Eski");
        Directory.CreateDirectory(firma);
        var sql = Path.Combine(firma, "db_siparismatik.sql");
        File.Copy(Fx.Yol("test_dump.sql"), sql);
        File.SetLastWriteTime(sql, DateTime.Now.AddDays(-20));
        Assert.Equal(1, Kvkk.EskiDuzleriSifrele(_firmalar, _ => { }));
        Assert.False(File.Exists(sql));
        Assert.True(Arsiv.SifreliMi(sql + Arsiv.Uzanti));
        Assert.True(Arsiv.SonIs(firma) < DateTime.Now.AddDays(-19));     // saklama süresi eski işin tarihinden
        Assert.Single(Kvkk.SuresiDolanlar(_firmalar, 15, DateTime.Now));
    }

    // ------------------------------------------------------------------ anonim kopya
    [Fact]
    public void AnonimKopyaMaskeler()
    {
        var firma = Path.Combine(_firmalar, "Test Döner Evi");
        Arsiv.Sakla(firma, Fx.Yol("test_dump.sql"));
        Arsiv.Sakla(firma, ProKopya());
        var l = Kvkk.AnonimKopya(firma, _firmalar);
        SqliteConnection.ClearAllPools();
        Assert.Equal(2, l.Count);
        var sql = File.ReadAllText(l.Single(x => x.EndsWith(".sql")), Encoding.UTF8);
        Assert.Contains(Metin.HexMetin(Kvkk.OrnekFirma), sql);
        Assert.Contains(Kvkk.MaskeTel, sql);
        Assert.Contains("'Eski Kategori'", sql);
        foreach (var s in new[] { "TEST ŞİŞ", "Garson Ayşe", "02320000000", "Örnek Mah" }) Assert.DoesNotContain(s, sql);
        var db = l.Single(x => x.EndsWith(".db"));
        Assert.Equal("ok", Tablo(db, "PRAGMA integrity_check")[0]);
        Assert.Equal(Kvkk.OrnekFirma, Tablo(db, "SELECT value FROM settings WHERE key='sm_firma_adi'")[0]);
        Assert.All(Tablo(db, "SELECT name FROM members"), n => Assert.StartsWith("Müşteri ", n));
        Assert.All(Tablo(db, "SELECT adres FROM member_adresleri"), n => Assert.Equal("-", n));
        Assert.Equal(2, Say(db, "members"));                               // satırlar kalır
        Assert.Equal(2, Say(db, "products"));
        SqliteConnection.ClearAllPools();
        foreach (var s in new[] { "Test Döner Evi", "Gerçek Üye", "Gerçek Kasiyer" }) Assert.False(BaytlardaVar(db, s), s);
    }

    // ------------------------------------------------------------------ temizlik taraması
    [Fact]
    public void TemizlikCanliDbYanDosyaYedekVeKaynakListelemez()
    {
        var firma = Path.Combine(_firmalar, "F");
        Directory.CreateDirectory(firma);
        var canli = Path.Combine(firma, "canli.db");
        var kaynak = Path.Combine(firma, "musteri.sql");
        foreach (var f in new[] { canli, canli + "-wal", canli + "-shm", canli + "-journal", kaynak, Path.Combine(firma, "x.db.yedek-20261201-101010"),
                     Path.Combine(firma, "x.db.yedek_20261201_101010"), Path.Combine(firma, "cikti.sql") })
            File.WriteAllText(f, "x");
        Arsiv.Sakla(firma, Fx.Yol("test_dump.sql"));
        Temizlik.CanliYollariAyarla(new[] { canli }, new[] { kaynak });
        var adlar = Temizlik.Tara(_firmalar, "", Path.Combine(_kok, "yok")).Select(o => Path.GetFileName(o.Yol)).ToList();
        Assert.Contains("cikti.sql", adlar);
        Assert.Contains("test_dump.sql.enc", adlar);
        Assert.DoesNotContain(adlar, a => a.StartsWith("canli") || a.StartsWith("musteri") || a.Contains(".yedek") || a.StartsWith("."));
        var r = Temizlik.Yap(new[] { canli, kaynak, canli + "-wal" }, _firmalar, "", Path.Combine(_kok, "yok"));
        Assert.Equal(3, r.Hatali.Count);
        Assert.True(File.Exists(canli) && File.Exists(kaynak) && File.Exists(canli + "-wal"));
        // Son şifreli dosya temizlenince firmanın anahtarı da imha edilir
        if (!OperatingSystem.IsWindows())
        {
            Temizlik.Yap(new[] { Path.Combine(firma, "test_dump.sql.enc") }, _firmalar, "", Path.Combine(_kok, "yok"));
            Assert.False(File.Exists(Arsiv.AnahtarYolu(firma)));
        }
    }
}

[Collection("Statik")]
public class GuvenlikDuzeltmeTestleri
{
    [Fact]
    public void CiktiKaynakDokumunUzerineYazilmaz()
    {
        var tmp = Fx.GeciciKlasor();
        try
        {
            var dump = Path.Combine(tmp, "db_siparismatik.sql");
            File.Copy(Fx.Yol("test_dump.sql"), dump);
            var once = File.ReadAllBytes(dump);
            var k = Metin.ListeyiAyristir("# Dönerler\nTavuk Döner | tavuk döner | 150");
            Assert.Throws<HataMesaji>(() => Sql.SqlOlustur(dump, k, tmp, dump));
            File.Copy(Fx.Yol("test_satis.sql"), Path.Combine(tmp, "satis.sql"));
            Assert.Throws<HataMesaji>(() => Satis.Olustur(Path.Combine(tmp, "satis.sql"), k, tmp, Path.Combine(tmp, "satis.sql")));
            Assert.Equal(once, File.ReadAllBytes(dump));
            var cikti = Path.Combine(tmp, "out", "db_siparismatik.sql");
            Sql.SqlOlustur(dump, k, tmp, cikti);
            Assert.True(File.Exists(cikti));
            Assert.False(File.Exists(cikti + ".tmp"));
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public void ProAcikkenDemoTemizligiYapilmaz()
    {
        var tmp = Fx.GeciciKlasor();
        try
        {
            var db = Path.Combine(tmp, "siparismatik.db");
            File.Copy(Fx.Yol("test_pro.db"), db);
            var once = File.ReadAllBytes(db);
            // WAL kipinde açık Pro'nun bıraktığı boş olmayan -wal
            File.WriteAllBytes(db + "-wal", new byte[] { 1, 2, 3 });
            Assert.Contains("kapat", Assert.Throws<HataMesaji>(() => Pro.DemoTemizleDosya(db, _ => { })).Message);
            File.Delete(db + "-wal");
            if (OperatingSystem.IsWindows())
            {
                // Dosyayı açık tutan başka bir program (kilit almadan)
                using var acik = new FileStream(db, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                Assert.Contains("kapat", Assert.Throws<HataMesaji>(() => Pro.DemoTemizleDosya(db, _ => { })).Message);
            }
            SqliteConnection.ClearAllPools();
            Assert.Equal(once, File.ReadAllBytes(db));
            Assert.Empty(Directory.GetFiles(tmp, "*.yedek*"));
        }
        finally { SqliteConnection.ClearAllPools(); try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public void YarimMuzikDosyalariSilinirBaskaSarkiKalir()
    {
        var tmp = Fx.GeciciKlasor();
        try
        {
            var ad = "Tarkan - Kuzu Kuzu";
            foreach (var f in new[] { ad + ".mp3", ad + ".temp.mp3", ad + ".webm", ad + ".webm.part", "Tarkan - Kuzu Kuzu Remix.mp3", "Tarkan - Dudu.mp3" })
                File.WriteAllText(Path.Combine(tmp, f), "x");
            Muzik.YarimSil(tmp, ad);
            var kalan = Directory.GetFiles(tmp).Select(Path.GetFileName).OrderBy(x => x).ToList();
            Assert.Equal(new[] { "Tarkan - Dudu.mp3", "Tarkan - Kuzu Kuzu Remix.mp3" }, kalan);
        }
        finally { try { Directory.Delete(tmp, true); } catch { } }
    }

    [Fact]
    public void Sha256ListesiOkunur()
    {
        var h = new string('a', 64);
        var liste = $"{new string('b', 64)}  yt-dlp\n{h}  yt-dlp.exe\n{new string('c', 64)} *ffmpeg-master-latest-win64-gpl.zip\n";
        Assert.Equal(h, Muzik.OzetBul(liste, "yt-dlp.exe"));
        Assert.Equal(new string('c', 64), Muzik.OzetBul(liste, "ffmpeg-master-latest-win64-gpl.zip"));
        Assert.Null(Muzik.OzetBul(liste, "yok.exe"));
    }
}
