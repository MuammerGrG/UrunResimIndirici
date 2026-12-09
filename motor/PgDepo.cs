using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Npgsql;
using NpgsqlTypes;

namespace UrunMotor;

/// <summary>
/// Yerel PostgreSQL deposu (Npgsql, MIT). Şema sürümlüdür: <see cref="Gocler"/> sırayla, açılışta ve tek seferde uygulanır.
///   ayarlar(anahtar, deger, sifreli)      — gizli değerler "enc1:" ile şifreli (uygulama anahtarı, AES-GCM)
///   gunluk(zaman, kaynak, mesaj)           — mesaj şifreli; 15 günden eskiler açılışta silinir
///   imha_kaydi(zaman, kayit jsonb)         — yalnızca ekleme: UPDATE / DELETE / TRUNCATE tetikleyiciyle reddedilir
///   tasinan_dosyalar(ozet, yol, tur)       — veritabanına aktarılmış dosyaların SHA-256'sı (iki kez aktarılmasın)
/// </summary>
public sealed class PgDepo : IDepo, IDisposable
{
    public string Tur => "pg";
    readonly NpgsqlDataSource _ds;
    readonly string _sema;
    readonly Channel<(DateTime zaman, string kaynak, string mesaj)> _kuyruk =
        Channel.CreateUnbounded<(DateTime, string, string)>(new UnboundedChannelOptions { SingleReader = true });
    readonly Task _yazici;
    int _bekleyen;

    /// <summary>Şema göçleri (sürüm, açıklama, SQL). Yeni sürüm yalnızca sona eklenir; eskiler değiştirilmez.</summary>
    internal static readonly (int surum, string ad, string sql)[] Gocler =
    {
        (1, "ayarlar, gunluk, imha_kaydi, tasinan_dosyalar", """
            CREATE TABLE ayarlar (
                anahtar  text PRIMARY KEY,
                deger    text NOT NULL,
                sifreli  boolean NOT NULL DEFAULT false,
                zaman    timestamptz NOT NULL DEFAULT now()
            );
            CREATE TABLE gunluk (
                id      bigserial PRIMARY KEY,
                zaman   timestamp NOT NULL,
                kaynak  text NOT NULL,
                mesaj   text NOT NULL
            );
            CREATE INDEX gunluk_zaman ON gunluk (zaman);
            CREATE TABLE imha_kaydi (
                id     bigserial PRIMARY KEY,
                zaman  timestamptz NOT NULL DEFAULT now(),
                kayit  jsonb NOT NULL
            );
            CREATE FUNCTION imha_kaydi_degismez() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                RAISE EXCEPTION 'imha_kaydi yalnızca eklenebilir (% reddedildi)', TG_OP;
            END $$;
            CREATE TRIGGER imha_kaydi_guncellenemez BEFORE UPDATE OR DELETE ON imha_kaydi
                FOR EACH ROW EXECUTE FUNCTION imha_kaydi_degismez();
            CREATE TRIGGER imha_kaydi_bosaltilamaz BEFORE TRUNCATE ON imha_kaydi
                FOR EACH STATEMENT EXECUTE FUNCTION imha_kaydi_degismez();
            CREATE TABLE tasinan_dosyalar (
                ozet   text PRIMARY KEY,
                yol    text NOT NULL,
                tur    text NOT NULL,
                zaman  timestamptz NOT NULL DEFAULT now()
            );
            """),
    };

    /// <param name="baglanti">Npgsql bağlantı metni.</param>
    /// <param name="sema">İsteğe bağlı şema (testlerde ayrı şema); yoksa public.</param>
    public PgDepo(string baglanti, string sema = null)
    {
        var b = new NpgsqlConnectionStringBuilder(baglanti) { Pooling = true, MaxPoolSize = 8 };
        if (!string.IsNullOrWhiteSpace(sema)) b.SearchPath = sema;
        _sema = sema;
        _ds = NpgsqlDataSource.Create(b.ConnectionString);
        _yazici = Task.Run(YaziciDongu);
    }

    NpgsqlConnection Ac() => _ds.OpenConnection();

    static NpgsqlCommand Komut(NpgsqlConnection c, string sql, NpgsqlTransaction t = null) => new(sql, c, t);

    /// <summary>Bağlanır, (testte) şemayı oluşturur ve eksik göçleri sırayla uygular. Hata fırlatır.</summary>
    public int Hazirla()
    {
        using var c = Ac();
        if (!string.IsNullOrWhiteSpace(_sema))
            using (var k = Komut(c, $"CREATE SCHEMA IF NOT EXISTS \"{_sema.Replace("\"", "")}\"")) k.ExecuteNonQuery();
        using var t = c.BeginTransaction();
        // Aynı anda açılan iki motor göçü iki kez uygulamasın
        using (var k = Komut(c, "SELECT pg_advisory_xact_lock(74123)", t)) k.ExecuteNonQuery();
        using (var k = Komut(c, "CREATE TABLE IF NOT EXISTS sema_surumu (surum int PRIMARY KEY, ad text NOT NULL, zaman timestamptz NOT NULL DEFAULT now())", t))
            k.ExecuteNonQuery();
        int mevcut;
        using (var k = Komut(c, "SELECT coalesce(max(surum), 0) FROM sema_surumu", t)) mevcut = Convert.ToInt32(k.ExecuteScalar(), Py.CI);
        foreach (var (surum, ad, sql) in Gocler.Where(g => g.surum > mevcut).OrderBy(g => g.surum))
        {
            using (var k = Komut(c, sql, t)) k.ExecuteNonQuery();
            using (var k = Komut(c, "INSERT INTO sema_surumu (surum, ad) VALUES (@s, @a)", t))
            {
                k.Parameters.AddWithValue("s", surum);
                k.Parameters.AddWithValue("a", ad);
                k.ExecuteNonQuery();
            }
            mevcut = surum;
        }
        t.Commit();
        return mevcut;
    }

    // ------------------------------------------------------------------ ayarlar
    /// <summary>Veritabanındaki ayarların son yazılma damgası; hiç ayar yoksa null.</summary>
    public string AyarZamani()
    {
        using var c = Ac();
        using var k = Komut(c, "SELECT deger FROM ayarlar WHERE anahtar = @a");
        k.Parameters.AddWithValue("a", Ayarlar.ZamanAlani);
        var d = k.ExecuteScalar() as string;
        if (d == null)
        {
            using var k2 = Komut(c, "SELECT count(*) FROM ayarlar");
            return Convert.ToInt64(k2.ExecuteScalar(), Py.CI) > 0 ? "" : null;
        }
        try { return JsonNode.Parse(d) is JsonValue v ? v.GetValue<string>() : ""; } catch { return ""; }
    }

    public JsonObject AyarOku()
    {
        var o = new JsonObject();
        using var c = Ac();
        using var k = Komut(c, "SELECT anahtar, deger, sifreli FROM ayarlar ORDER BY anahtar");
        using var r = k.ExecuteReader();
        while (r.Read())
        {
            var ad = r.GetString(0); var deger = r.GetString(1);
            if (r.GetBoolean(2) || Ayarlar.GizliMi(ad)) o[ad] = UygulamaAnahtari.Coz(deger, ad) ?? "";
            else try { o[ad] = JsonNode.Parse(deger); } catch { o[ad] = deger; }
        }
        return o;
    }

    public void AyarYaz(JsonObject ayar)
    {
        using var c = Ac();
        using var t = c.BeginTransaction();
        foreach (var (ad, v) in ayar)
        {
            bool gizli = Ayarlar.GizliMi(ad);
            string deger = gizli ? Ayarlar.DegerMetni(v).Trim() : v?.ToJsonString() ?? "null";
            if (gizli && deger.Length == 0)
            {
                using var s = Komut(c, "DELETE FROM ayarlar WHERE anahtar = @a", t);
                s.Parameters.AddWithValue("a", ad);
                s.ExecuteNonQuery();
                continue;
            }
            using var k = Komut(c, """
                INSERT INTO ayarlar (anahtar, deger, sifreli, zaman) VALUES (@a, @d, @s, now())
                ON CONFLICT (anahtar) DO UPDATE SET deger = EXCLUDED.deger, sifreli = EXCLUDED.sifreli, zaman = now()
                """, t);
            k.Parameters.AddWithValue("a", ad);
            // Gizli değer veritabanına asla düz yazılmaz
            k.Parameters.AddWithValue("d", gizli ? UygulamaAnahtari.Sifrele(deger, ad) : deger);
            k.Parameters.AddWithValue("s", gizli);
            k.ExecuteNonQuery();
        }
        t.Commit();
    }

    // ------------------------------------------------------------------ günlük
    public void LogEkle(DateTime zaman, string kaynak, string mesaj)
    {
        Interlocked.Increment(ref _bekleyen);
        if (!_kuyruk.Writer.TryWrite((zaman, kaynak, mesaj)))
        {
            Interlocked.Decrement(ref _bekleyen);
            Gunluk.DosyayaYaz(zaman, kaynak, mesaj);
        }
    }

    async Task YaziciDongu()
    {
        var parti = new List<(DateTime zaman, string kaynak, string mesaj)>();
        while (await _kuyruk.Reader.WaitToReadAsync())
        {
            parti.Clear();
            while (parti.Count < 500 && _kuyruk.Reader.TryRead(out var x)) parti.Add(x);
            if (parti.Count == 0) continue;
            try { PartiYaz(parti); }
            catch
            {
                // Veritabanına yazılamadı: satırlar kaybolmasın, şifreli dosyaya (sonra yeniden taşınır)
                foreach (var x in parti) Gunluk.DosyayaYaz(x.zaman, x.kaynak, x.mesaj);
            }
            finally { Interlocked.Add(ref _bekleyen, -parti.Count); }
        }
    }

    void PartiYaz(List<(DateTime zaman, string kaynak, string mesaj)> parti)
    {
        using var c = Ac();
        using var k = Komut(c, "INSERT INTO gunluk (zaman, kaynak, mesaj) SELECT * FROM unnest(@z, @k, @m)");
        k.Parameters.Add(new NpgsqlParameter("z", NpgsqlDbType.Array | NpgsqlDbType.Timestamp)
        { Value = parti.Select(x => DateTime.SpecifyKind(x.zaman, DateTimeKind.Unspecified)).ToArray() });
        k.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = parti.Select(x => x.kaynak ?? "").ToArray() });
        k.Parameters.Add(new NpgsqlParameter("m", NpgsqlDbType.Array | NpgsqlDbType.Text)
        { Value = parti.Select(x => UygulamaAnahtari.Sifrele(x.mesaj ?? "", "gunluk")).ToArray() });
        k.ExecuteNonQuery();
    }

    /// <summary>Kuyruktaki günlük satırları yazılana kadar bekler (en fazla <paramref name="sure"/>).</summary>
    public bool Bosalt(TimeSpan? sure = null)
    {
        var son = DateTime.UtcNow + (sure ?? TimeSpan.FromSeconds(5));
        while (Volatile.Read(ref _bekleyen) > 0)
        {
            if (DateTime.UtcNow > son) return false;
            Thread.Sleep(20);
        }
        return true;
    }

    public List<string> LogGunleri()
    {
        Bosalt(TimeSpan.FromSeconds(2));
        var l = new HashSet<string>(Gunluk.DosyaGunleri());   // henüz taşınmamış dosyalar (ör. motor kapalıyken arayüzün yazdıkları)
        using (var c = Ac())
        using (var k = Komut(c, "SELECT DISTINCT to_char(zaman, 'YYYY-MM-DD') FROM gunluk"))
        using (var r = k.ExecuteReader())
            while (r.Read()) l.Add(r.GetString(0));
        return l.OrderByDescending(x => x, StringComparer.Ordinal).ToList();
    }

    public string LogOku(string gun)
    {
        if (!DateTime.TryParseExact(gun, "yyyy-MM-dd", Py.CI, System.Globalization.DateTimeStyles.None, out var g)) return null;
        Bosalt(TimeSpan.FromSeconds(2));
        var satirlar = new List<string>();
        using (var c = Ac())
        using (var k = Komut(c, "SELECT zaman, kaynak, mesaj FROM gunluk WHERE zaman >= @b AND zaman < @s ORDER BY zaman, id"))
        {
            k.Parameters.Add(new NpgsqlParameter("b", NpgsqlDbType.Timestamp) { Value = DateTime.SpecifyKind(g.Date, DateTimeKind.Unspecified) });
            k.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Timestamp) { Value = DateTime.SpecifyKind(g.Date.AddDays(1), DateTimeKind.Unspecified) });
            using var r = k.ExecuteReader();
            while (r.Read())
                satirlar.Add($"{r.GetDateTime(0):HH:mm:ss} [{r.GetString(1)}] {UygulamaAnahtari.Coz(r.GetString(2), "gunluk") ?? "[çözülemeyen satır]"}");
        }
        foreach (var f in Gunluk.GunDosyalari(gun))
            satirlar.AddRange(Py.SplitLines(Gunluk.DosyaCoz(f)).Where(x => x.Length > 0));
        if (satirlar.Count == 0) return null;
        // Veritabanı ve bekleyen dosya satırları saate göre (kararlı) sıralanır
        return string.Concat(satirlar.Select((x, i) => (x, i)).OrderBy(x => x.x.Length >= 8 ? x.x[..8] : "", StringComparer.Ordinal)
            .ThenBy(x => x.i).Select(x => x.x + "\n"));
    }

    public int LogTemizle(DateTime simdi, int gun)
    {
        Bosalt(TimeSpan.FromSeconds(2));
        int n;
        using (var c = Ac())
        using (var k = Komut(c, "DELETE FROM gunluk WHERE zaman < @s"))
        {
            k.Parameters.Add(new NpgsqlParameter("s", NpgsqlDbType.Timestamp) { Value = DateTime.SpecifyKind(simdi.Date.AddDays(-gun), DateTimeKind.Unspecified) });
            n = k.ExecuteNonQuery();
        }
        return n + Gunluk.EskileriSil(simdi, gun);
    }

    // ------------------------------------------------------------------ imha kaydı (yalnızca ekleme)
    public void ImhaEkle(JsonObject kayit)
    {
        using var c = Ac();
        using var k = Komut(c, "INSERT INTO imha_kaydi (kayit) VALUES (@k)");
        k.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Jsonb) { Value = kayit.ToJsonString(Program.Js) });
        k.ExecuteNonQuery();
    }

    public List<JsonObject> ImhaOku()
    {
        var l = new List<JsonObject>();
        using (var c = Ac())
        using (var k = Komut(c, "SELECT kayit::text FROM imha_kaydi ORDER BY id"))
        using (var r = k.ExecuteReader())
            while (r.Read())
                try { if (JsonNode.Parse(r.GetString(0)) is JsonObject o) l.Add(o); } catch { }
        l.AddRange(Kvkk.DosyadanOku(tasinanlarDahil: false));   // veritabanı kapalıyken dosyaya yazılıp henüz taşınmamışlar
        return l;
    }

    public string ImhaYeri => "PostgreSQL (imha_kaydi tablosu, yalnızca ekleme)";

    // ------------------------------------------------------------------ dosyalardan taşıma
    /// <summary>
    /// Dosyayı (önce adını değiştirerek: yazan başka süreç yeni dosya açar) tek işlemde veritabanına aktarır:
    /// satırlar + dosyanın SHA-256'sı birlikte yazılır, sonra dosya silinir. Aynı özet daha önce aktarılmışsa yalnızca silinir.
    /// </summary>
    int DosyaTasi(string yol, string tur, Func<string, NpgsqlConnection, NpgsqlTransaction, int> aktar, Action<string> sonra = null)
    {
        var klasor = Path.GetDirectoryName(yol);
        if (klasor == null || !Directory.Exists(klasor)) return 0;
        if (File.Exists(yol))
            try { File.Move(yol, $"{yol}.{Guid.NewGuid():N}.tasiniyor"); } catch (IOException) { }
        int toplam = 0;
        foreach (var f in Directory.GetFiles(klasor, Path.GetFileName(yol) + ".*.tasiniyor"))
        {
            var bayt = File.ReadAllBytes(f);
            var ozet = Convert.ToHexString(SHA256.HashData(bayt)).ToLowerInvariant();
            bool yeni;
            using (var c = Ac())
            using (var t = c.BeginTransaction())
            {
                using (var k = Komut(c, "SELECT count(*) FROM tasinan_dosyalar WHERE ozet = @o", t))
                {
                    k.Parameters.AddWithValue("o", ozet);
                    yeni = Convert.ToInt64(k.ExecuteScalar(), Py.CI) == 0;
                }
                if (yeni)
                {
                    toplam += aktar(Encoding.UTF8.GetString(bayt), c, t);
                    using var k = Komut(c, "INSERT INTO tasinan_dosyalar (ozet, yol, tur) VALUES (@o, @y, @t)", t);
                    k.Parameters.AddWithValue("o", ozet);
                    k.Parameters.AddWithValue("y", yol);
                    k.Parameters.AddWithValue("t", tur);
                    k.ExecuteNonQuery();
                }
                t.Commit();
            }
            if (yeni) sonra?.Invoke(Encoding.UTF8.GetString(bayt));
            File.Delete(f);
        }
        return toplam;
    }

    /// <summary>imha_kaydi.txt → imha_kaydi tablosu. Aktarılan satırlar imha_kaydi.tasindi.txt'ye de eklenir (kalıcı yedek).</summary>
    public int ImhaDosyasiniTasi(string yol) =>
        DosyaTasi(yol, "imha", (metin, c, t) =>
        {
            int n = 0;
            foreach (var s in Py.SplitLines(metin))
            {
                if (s.Trim().Length == 0) continue;
                string json;
                try { json = (JsonNode.Parse(s) as JsonObject)?.ToJsonString(Program.Js); } catch { json = null; }
                json ??= new JsonObject { ["ham"] = s }.ToJsonString(Program.Js);
                using var k = Komut(c, "INSERT INTO imha_kaydi (kayit) VALUES (@k)", t);
                k.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Jsonb) { Value = json });
                k.ExecuteNonQuery();
                n++;
            }
            return n;
        }, metin =>
        {
            try { File.AppendAllText(Kvkk.TasinanYolu, metin.EndsWith('\n') || metin.Length == 0 ? metin : metin + "\n", new UTF8Encoding(false)); }
            catch { }
        });

    /// <summary>Şifreli .log.enc dosyaları → gunluk tablosu (mesajlar uygulama anahtarıyla yeniden şifrelenir), dosyalar silinir.</summary>
    public (int dosya, int satir) GunlukDosyalariniTasi(IEnumerable<string> klasorler)
    {
        Bosalt(TimeSpan.FromSeconds(2));
        int dosya = 0, satir = 0;
        foreach (var k in klasorler)
        {
            if (!Directory.Exists(k)) continue;
            var adlar = Directory.GetFiles(k, "*" + Gunluk.Uzanti).Select(Path.GetFileName)
                .Concat(Directory.GetFiles(k, "*" + Gunluk.Uzanti + ".*.tasiniyor").Select(f => Path.GetFileName(f)[..(10 + Gunluk.Uzanti.Length)]))
                .Where(a => a.Length == 10 + Gunluk.Uzanti.Length &&
                            DateTime.TryParseExact(a[..10], "yyyy-MM-dd", Py.CI, System.Globalization.DateTimeStyles.None, out _))
                .Distinct().ToList();
            foreach (var ad in adlar)
            {
                var gun = DateTime.ParseExact(ad[..10], "yyyy-MM-dd", Py.CI);
                int n = DosyaTasi(Path.Combine(k, ad), "gunluk", (metin, c, t) =>
                {
                    var z = new List<DateTime>(); var kay = new List<string>(); var m = new List<string>();
                    foreach (var s in Py.SplitLines(metin))
                    {
                        if (s.Trim().Length == 0) continue;
                        var duz = Gunluk.Coz(s) ?? "[çözülemeyen satır]";
                        var (saat, kaynak, mesaj) = Gunluk.SatirAyir(duz);
                        z.Add(DateTime.SpecifyKind(gun.Date + saat, DateTimeKind.Unspecified)); kay.Add(kaynak); m.Add(UygulamaAnahtari.Sifrele(mesaj, "gunluk"));
                    }
                    if (z.Count == 0) return 0;
                    using var komut = Komut(c, "INSERT INTO gunluk (zaman, kaynak, mesaj) SELECT * FROM unnest(@z, @k, @m)", t);
                    komut.Parameters.Add(new NpgsqlParameter("z", NpgsqlDbType.Array | NpgsqlDbType.Timestamp) { Value = z.ToArray() });
                    komut.Parameters.Add(new NpgsqlParameter("k", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = kay.ToArray() });
                    komut.Parameters.Add(new NpgsqlParameter("m", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = m.ToArray() });
                    komut.ExecuteNonQuery();
                    return z.Count;
                });
                dosya++;
                satir += n;
            }
        }
        return (dosya, satir);
    }

    public void Dispose()
    {
        _kuyruk.Writer.TryComplete();
        try { _yazici.Wait(TimeSpan.FromSeconds(5)); } catch { }
        _ds.Dispose();
    }
}
