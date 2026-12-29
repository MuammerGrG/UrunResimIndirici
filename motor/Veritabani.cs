using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Npgsql;

namespace UrunMotor;

/// <summary>
/// Bu bilgisayardaki yerel PostgreSQL: kullanıcı hiçbir şey kurmaz.
///  1. İlk açılışta (ya da Ayarlar'dan açılınca) EnterpriseDB'nin resmi taşınabilir Windows x64 zip'i indirilir,
///     koddaki sabit SHA-256 ile doğrulanır, yalnızca bin\ lib\ share\ klasörleri %LOCALAPPDATA%\UrunResimIndirici\pgsql'e açılır.
///  2. initdb: %LOCALAPPDATA%\UrunResimIndirici\pgveri, scram-sha-256, UTF8, locale C; süper kullanıcı parolası rastgele,
///     DPAPI ile korunarak saklanır (pgparola.dpapi).
///  3. pg_ctl ile yalnızca 127.0.0.1'de, sabit 1959 portunda başlatılır (doluysa yedek port; pgayar.json).
///     Bayat postmaster.pid (çökmüş / öldürülmüş sunucudan) temizlenir; çalışan sunucu varsa ona bağlanılır.
///  4. Uygulama kapanınca durdurulur (pg_ctl stop -m fast).
/// Herhangi bir adım olmazsa uygulama dosya modunda çalışmaya devam eder (<see cref="DosyaDepo"/>).
///
/// Sürüm güncelleme: <see cref="PgSurum"/>'u ve <see cref="IndirmeAdresleri"/>'ni yeni sürüme çevir, aynı adresteki
/// "&lt;zip&gt;.sha256" dosyasındaki (EnterpriseDB yayınlar) özeti <see cref="PgSha256"/>'ya yaz. Yalnızca aynı ana sürüm
/// (17.x) içinde güncellenmeli: ana sürüm değişirse pgveri için pg_upgrade gerekir.
/// </summary>
public static class Veritabani
{
    public const string PgSurum = "17.12-3";
    public static readonly string[] IndirmeAdresleri =
    {
        $"https://get.enterprisedb.com/postgresql/postgresql-{PgSurum}-windows-x64-binaries.zip",
        "https://sbp.enterprisedb.com/getfile.jsp?fileid=1260782",
    };
    /// <summary>
    /// postgresql-17.12-3-windows-x64-binaries.zip (386 250 119 bayt) — EnterpriseDB'nin aynı adreste yayınladığı
    /// "&lt;zip&gt;.sha256" dosyasındaki değer; indirilen dosyadan hesaplananla aynı olduğu doğrulandı.
    /// </summary>
    public const string PgSha256 = "6ae2465747d38647b156ad2465b16a3e463e88e4b22bd8e154333144c7b04ef4";
    public const string Kullanici = "urun", VeritabaniAdi = "urun";
    public const int SabitPort = 1959;

    public static string Kok => Depo.YerelKok;
    public static string PgKlasor => Path.Combine(Kok, "pgsql");
    public static string VeriKlasor => Path.Combine(Kok, "pgveri");
    static string AyarDosyasi => Path.Combine(Kok, "pgayar.json");
    static string ParolaDosyasi => Path.Combine(Kok, "pgparola.dpapi");
    public static string SunucuLogu => Path.Combine(Kok, "pgsunucu.log");
    static string Bin(string ad) => Path.Combine(PgKlasor, "bin", OperatingSystem.IsWindows() ? ad + ".exe" : ad);

    /// <summary>Arayüzün başlattığı motor mu (URUN_ANA=1)? O zaman bulduğu sunucuyu da kapanışta durdurur.</summary>
    public static bool AnaSurec => Environment.GetEnvironmentVariable("URUN_ANA") == "1";
    /// <summary>Ayarlar'dan kapatıldı ya da URUN_VT=kapali: dosya modunda kalınır.</summary>
    public static bool Kapali { get; set; } = Environment.GetEnvironmentVariable("URUN_VT") == "kapali";

    static readonly object Kilit = new();
    static Task<JsonObject> _baslatma;
    static bool _bizBaslattik;
    static PgDepo _depo;

    public static string Durum { get; private set; } = "kapali";   // kapali, indiriliyor, kuruluyor, baslatiliyor, calisiyor, dosya
    public static string Mesaj { get; private set; } = "";
    public static int? Port { get; private set; }
    public static int? Yuzde { get; private set; }

    public static JsonObject DurumJson() => new()
    {
        ["durum"] = Durum, ["mesaj"] = Mesaj, ["port"] = Port, ["yuzde"] = Yuzde, ["surum"] = PgSurum,
        ["depo"] = Depo.Etkin.Tur, ["kapali"] = Kapali, ["klasor"] = VeriKlasor,
    };

    /// <summary>Durum değişince arayüze (id'siz) "vt" olayı ve günlük satırı.</summary>
    static void Bildir(string durum, string mesaj, int? yuzde = null, bool logla = true)
    {
        Durum = durum; Mesaj = mesaj ?? ""; Yuzde = yuzde;
        if (logla && !string.IsNullOrEmpty(mesaj))
        {
            Gunluk.Yaz(mesaj);
            Program.Gonder(new { olay = "log", id = 0, metin = mesaj });
        }
        var o = DurumJson();
        o["olay"] = "vt"; o["id"] = 0;
        Program.Gonder(o);
    }

    // ------------------------------------------------------------------ başlatma
    /// <summary>Veritabanını hazırlar (gerekirse indirir, kurar, başlatır) ve depoyu ona geçirir. Aynı anda tek başlatma çalışır.</summary>
    public static Task<JsonObject> Baslat(bool indir)
    {
        lock (Kilit)
        {
            if (_baslatma != null && !_baslatma.IsCompleted) return _baslatma;
            if (Durum == "calisiyor" && Depo.PgMi) return Task.FromResult(DurumJson());
            return _baslatma = Task.Run(() => BaslatIc(indir));
        }
    }

    /// <summary>Günlük / ayar okuyan komutlar için: kuruluysa (indirmeden) başlatır, başlatma sürüyorsa bekler.</summary>
    public static async Task Gerekirse()
    {
        Task<JsonObject> b;
        lock (Kilit) b = _baslatma;
        if (b != null) { try { await b; } catch { } return; }
        if (Kapali || Depo.PgMi || !Kurulu) return;
        try { await Baslat(indir: false); } catch { }
    }

    public static bool Kurulu => File.Exists(Bin("pg_ctl")) && File.Exists(Path.Combine(VeriKlasor, "PG_VERSION"));

    static async Task<JsonObject> BaslatIc(bool indir)
    {
        if (Kapali) { Bildir("dosya", "Veritabanı Ayarlar'dan kapalı; dosya modunda.", logla: false); return DurumJson(); }
        if (!OperatingSystem.IsWindows()) { Bildir("dosya", "Yerel PostgreSQL yalnızca Windows'ta; dosya modunda.", logla: false); return DurumJson(); }
        try
        {
            Directory.CreateDirectory(Kok);
            if (!File.Exists(Bin("pg_ctl")))
            {
                if (!indir) { Bildir("dosya", "Veritabanı kurulu değil; dosya modunda.", logla: false); return DurumJson(); }
                await IndirVeAc();
            }
            if (!File.Exists(Path.Combine(VeriKlasor, "PG_VERSION"))) await Kur();
            Bildir("baslatiliyor", "Veritabanı başlatılıyor...");
            var parola = ParolaOku() ?? throw new HataMesaji("Veritabanı parolası okunamadı (başka Windows kullanıcısı?).");
            var port = await SunucuyuBaslat(parola);
            await VeritabaniOlustur(port, parola);
            var depo = new PgDepo(Baglanti(port, parola, VeritabaniAdi));
            if (!Depo.PgyeGec(depo, m => { Gunluk.Yaz(m); Program.Gonder(new { olay = "log", id = 0, metin = m }); }))
            {
                depo.Dispose();
                throw new HataMesaji("şema hazırlanamadı");
            }
            _depo = depo;
            Port = port;
            Bildir("calisiyor", $"Veritabanı çalışıyor (PostgreSQL {PgSurum.Split('-')[0]}, 127.0.0.1:{port}).");
        }
        catch (Exception e)
        {
            var m = e is HataMesaji ? e.Message : $"{e.GetType().Name}: {e.Message}";
            if (m.Length > 300) m = m[..300];
            Bildir("dosya", $"Uyarı: veritabanı kullanılamıyor ({m}); dosya modunda devam ediliyor, veri kaybolmaz.");
        }
        return DurumJson();
    }

    internal static string Baglanti(int port, string parola, string veritabani) => new NpgsqlConnectionStringBuilder
    {
        Host = "127.0.0.1", Port = port, Username = Kullanici, Password = parola, Database = veritabani,
        Timeout = 5, CommandTimeout = 60, ApplicationName = "UrunResimIndirici",
    }.ConnectionString;

    // ------------------------------------------------------------------ indirme
    static async Task IndirVeAc()
    {
        var zip = Path.Combine(Kok, $"postgresql-{PgSurum}.zip");
        // Önceki denemeden kalan zip de açılmadan önce yeniden doğrulanır (bozulmuş dosya kurulumu hep engellemesin)
        if (File.Exists(zip) && !string.Equals(await Ozet(zip), PgSha256, StringComparison.OrdinalIgnoreCase)) File.Delete(zip);
        if (!File.Exists(zip))
        {
            Exception son = null;
            foreach (var url in IndirmeAdresleri)
            {
                try { await Indir(url, zip); son = null; break; }
                catch (Exception e) when (e is HttpRequestException or IOException or HataMesaji) { son = e; Gunluk.Yaz($"PostgreSQL indirilemedi ({url}): {e.Message}"); }
            }
            if (son != null) throw son as HataMesaji ?? new HataMesaji("PostgreSQL indirilemedi: " + son.Message);
        }
        Bildir("kuruluyor", "PostgreSQL açılıyor (bin, lib, share)...");
        var gecici = PgKlasor + ".yeni";
        if (Directory.Exists(gecici)) Directory.Delete(gecici, true);
        await Task.Run(() => ZipAc(zip, gecici));
        if (!File.Exists(Path.Combine(gecici, "bin", "pg_ctl.exe"))) throw new HataMesaji("İndirilen zip'te pg_ctl.exe yok.");
        File.WriteAllText(Path.Combine(gecici, ".surum"), PgSurum);
        if (Directory.Exists(PgKlasor)) Directory.Delete(PgKlasor, true);
        Directory.Move(gecici, PgKlasor);
        try { File.Delete(zip); } catch { }
    }

    static async Task<string> Ozet(string dosya)
    {
        await using var f = File.OpenRead(dosya);
        return Convert.ToHexString(await SHA256.HashDataAsync(f)).ToLowerInvariant();
    }

    static async Task Indir(string url, string hedef)
    {
        var gecici = hedef + ".part";
        Bildir("indiriliyor", $"PostgreSQL {PgSurum.Split('-')[0]} indiriliyor (bir kez, ~390 MB)...", 0);
        using (var c = await Arama.Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            if (!c.IsSuccessStatusCode) throw new HataMesaji($"PostgreSQL indirilemedi (HTTP {(int)c.StatusCode}).");
            var toplam = c.Content.Headers.ContentLength;
            await using var g = await c.Content.ReadAsStreamAsync();
            await using var f = File.Create(gecici);
            var tampon = new byte[1 << 17];
            long okunan = 0; int son = -1, n;
            using var zaman = new CancellationTokenSource();
            while (true)
            {
                zaman.CancelAfter(TimeSpan.FromSeconds(60));          // 60 sn hiç veri gelmezse vazgeç
                try { n = await g.ReadAsync(tampon, zaman.Token); }
                catch (OperationCanceledException) { throw new HataMesaji("PostgreSQL indirmesi durdu (60 sn veri gelmedi)."); }
                if (n == 0) break;
                await f.WriteAsync(tampon.AsMemory(0, n));
                okunan += n;
                if (toplam > 0)
                {
                    var y = (int)(okunan * 100 / toplam.Value);
                    if (y != son) { son = y; Bildir("indiriliyor", $"PostgreSQL indiriliyor… %{y}", y, logla: y % 10 == 0); }
                }
            }
        }
        var gercek = await Ozet(gecici);
        if (!string.Equals(gercek, PgSha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(gecici); } catch { }
            throw new HataMesaji($"PostgreSQL zip'i doğrulanamadı (SHA-256 tutmuyor: {gercek[..12]}…); dosya silindi.");
        }
        File.Move(gecici, hedef, true);
    }

    /// <summary>Zip'ten yalnızca sunucunun gerektirdiği klasörler (pgAdmin, StackBuilder, belgeler, başlıklar alınmaz).</summary>
    internal static readonly string[] GerekliKlasorler = { "bin/", "lib/", "share/", "server_license.txt" };

    internal static int ZipAc(string zip, string hedef)
    {
        int n = 0;
        var kok = Path.GetFullPath(hedef) + Path.DirectorySeparatorChar;
        using var z = ZipFile.OpenRead(zip);
        foreach (var e in z.Entries)
        {
            var ad = e.FullName.Replace('\\', '/');
            if (ad.StartsWith("pgsql/", StringComparison.OrdinalIgnoreCase)) ad = ad["pgsql/".Length..];
            if (!GerekliKlasorler.Any(k => ad.StartsWith(k, StringComparison.OrdinalIgnoreCase))) continue;
            var yol = Path.GetFullPath(Path.Combine(hedef, ad));
            if (!yol.StartsWith(kok, StringComparison.OrdinalIgnoreCase)) continue;   // zip-slip
            if (ad.EndsWith('/')) { Directory.CreateDirectory(yol); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(yol));
            e.ExtractToFile(yol, true);
            n++;
        }
        return n;
    }

    // ------------------------------------------------------------------ kurulum (initdb)
    static async Task Kur()
    {
        Bildir("kuruluyor", "Veritabanı ilk kez hazırlanıyor (initdb)...");
        var gecici = VeriKlasor + ".yeni";
        if (Directory.Exists(gecici)) Directory.Delete(gecici, true);
        var parola = Convert.ToBase64String(RandomNumberGenerator.GetBytes(30)).Replace('+', 'x').Replace('/', 'y');
        var pw = Path.Combine(Kok, $"pw_{Guid.NewGuid():N}.tmp");
        try
        {
            File.WriteAllText(pw, parola + "\n");
            var (kod, cikti) = await Calistir(Bin("initdb"), new[]
            {
                "-D", gecici, "-U", Kullanici, "--pwfile=" + pw, "--auth=scram-sha-256", "-E", "UTF8", "--locale=C", "--no-instructions",
            }, 300);
            if (kod != 0) throw new HataMesaji("initdb başarısız: " + Son(cikti));
        }
        finally { try { File.Delete(pw); } catch { } }
        File.AppendAllText(Path.Combine(gecici, "postgresql.conf"),
            "\n# Ürün Resim İndirici\nlisten_addresses = '127.0.0.1'\nmax_connections = 20\nshared_buffers = 32MB\n");
        ParolaYaz(parola);
        if (Directory.Exists(VeriKlasor)) Directory.Delete(VeriKlasor, true);   // yarım kalmış eski kurulum (PG_VERSION yok)
        Directory.Move(gecici, VeriKlasor);
    }

    static void ParolaYaz(string parola)
    {
        var y = ParolaDosyasi;
        File.WriteAllText(y + ".yeni", "URPP1\n" + Convert.ToBase64String(Arsiv.Koruyucu.Koru(Encoding.UTF8.GetBytes(parola))) + "\n" + Arsiv.Koruyucu.Ad + "\n");
        File.Move(y + ".yeni", y, true);
    }

    /// <summary>Dış bir araçla (HeidiSQL, DBeaver, pgAdmin, psql) bağlanmak için bilgiler. Parola yalnızca
    /// bu Windows kullanıcısının DPAPI'siyle çözülebilir; günlüğe yazılmaz.</summary>
    public static JsonObject BaglantiBilgisi()
    {
        if (Durum != "calisiyor" || Port is null) throw new HataMesaji("Veritabanı çalışmıyor; önce Ayarlar → Veritabanı'ndan başlat.");
        var parola = ParolaOku() ?? throw new HataMesaji("Veritabanı parolası okunamadı (başka Windows kullanıcısı?).");
        return new JsonObject
        {
            ["sunucu"] = "127.0.0.1", ["port"] = Port, ["kullanici"] = Kullanici, ["veritabani"] = VeritabaniAdi,
            ["parola"] = parola, ["psql"] = Bin("psql"),
        };
    }

    static string ParolaOku()
    {
        try
        {
            var s = File.ReadAllLines(ParolaDosyasi);
            if (s.Length < 2 || s[0] != "URPP1") return null;
            if ((s.Length > 2 ? s[2].Trim() : "dpapi") != Arsiv.Koruyucu.Ad) return null;
            return Encoding.UTF8.GetString(Arsiv.Koruyucu.Ac(Convert.FromBase64String(s[1].Trim())));
        }
        catch (Exception e) when (e is IOException or CryptographicException or FormatException) { return null; }
    }

    // ------------------------------------------------------------------ port ve sunucu
    static int? KayitliPort()
    {
        try { return JsonNode.Parse(File.ReadAllText(AyarDosyasi))?["port"]?.GetValue<int>(); } catch { return null; }
    }

    static void PortKaydet(int port) =>
        File.WriteAllText(AyarDosyasi, new JsonObject { ["port"] = port, ["surum"] = PgSurum }.ToJsonString());

    internal static bool PortBos(int port)
    {
        try { var l = new TcpListener(IPAddress.Loopback, port); l.Start(); l.Stop(); return true; }
        catch (SocketException) { return false; }
    }

    internal static int BosPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }

    static bool PostgresSureciMi(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return !p.HasExited && p.ProcessName.Equals("postgres", StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    static async Task<bool> BaglantiDene(int port, string parola)
    {
        try
        {
            await using var c = new NpgsqlConnection(Baglanti(port, parola, "postgres"));
            await c.OpenAsync();
            return true;
        }
        catch { return false; }
    }

    /// <summary>postmaster.pid: 1. satır PID, 4. satır port.</summary>
    internal static (int pid, int port) PidOku(string yol)
    {
        try
        {
            using var fs = new FileStream(yol, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var r = new StreamReader(fs);
            var s = r.ReadToEnd().Split('\n');
            int.TryParse(s.ElementAtOrDefault(0)?.Trim(), out var pid);
            int.TryParse(s.ElementAtOrDefault(3)?.Trim(), out var port);
            return (pid, port);
        }
        catch { return (0, 0); }
    }

    static async Task<int> SunucuyuBaslat(string parola)
    {
        var pidDosya = Path.Combine(VeriKlasor, "postmaster.pid");
        if (File.Exists(pidDosya))
        {
            var (pid, port0) = PidOku(pidDosya);
            if (pid > 0 && PostgresSureciMi(pid))
            {
                // Çalışan sunucu (ör. önceki motor zorla kapandı): ona bağlan
                for (int i = 0; i < 10; i++)
                {
                    if (port0 > 0 && await BaglantiDene(port0, parola))
                    {
                        if (AnaSurec) _bizBaslattik = true;
                        Gunluk.Yaz($"Çalışan veritabanı sunucusu bulundu (PID {pid}, port {port0}).");
                        return port0;
                    }
                    await Task.Delay(1000);
                }
                Gunluk.Yaz("Çalışan ama cevap vermeyen veritabanı sunucusu durduruluyor...");
                await Calistir(Bin("pg_ctl"), new[] { "stop", "-D", VeriKlasor, "-m", "fast", "-w", "-t", "30" }, 45, tamCikti: false);
            }
            if (File.Exists(pidDosya) && !(pid > 0 && PostgresSureciMi(pid)))
            {
                try { File.Delete(pidDosya); Gunluk.Yaz("Bayat postmaster.pid silindi (sunucu önceki oturumda düzgün kapanmamış)."); } catch { }
            }
        }
        // Sabit port 1959 (dış araçla bağlanırken hep aynı adres). Başka bir program tutuyorsa yedek port seçilir ve günlüğe yazılır.
        var port = SabitPort;
        if (!PortBos(port))
        {
            var k = KayitliPort() ?? 0;
            port = k > 0 && k != SabitPort && PortBos(k) ? k : BosPort();
            Gunluk.Yaz($"Port {SabitPort} başka bir programda kullanılıyor; veritabanı geçici olarak {port} portunda açılıyor.");
        }
        PortKaydet(port);
        var (kod, cikti) = await Calistir(Bin("pg_ctl"), new[]
        {
            "start", "-D", VeriKlasor, "-l", SunucuLogu, "-w", "-t", "90", "-o", $"-p {port} -c listen_addresses=127.0.0.1",
        }, 120, tamCikti: false);
        if (kod != 0 || !await BaglantiDene(port, parola))
        {
            string log = "";
            try { using var fs = new FileStream(SunucuLogu, FileMode.Open, FileAccess.Read, FileShare.ReadWrite); using var r = new StreamReader(fs); log = r.ReadToEnd(); } catch { }
            throw new HataMesaji($"pg_ctl start başarısız (kod {kod}): {Son(cikti)} {Son(log)}".Trim());
        }
        _bizBaslattik = true;
        return port;
    }

    static async Task VeritabaniOlustur(int port, string parola)
    {
        await using var c = new NpgsqlConnection(Baglanti(port, parola, "postgres"));
        await c.OpenAsync();
        await using var k = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @d", c);
        k.Parameters.AddWithValue("d", VeritabaniAdi);
        if (await k.ExecuteScalarAsync() != null) return;
        await using var o = new NpgsqlCommand($"CREATE DATABASE {VeritabaniAdi} ENCODING 'UTF8' LC_COLLATE 'C' LC_CTYPE 'C' TEMPLATE template0", c);
        await o.ExecuteNonQueryAsync();
    }

    /// <summary>Dış araçlarla bağlanmak için kullanıcının kendi seçtiği parolayla yönetici (SUPERUSER) rolü
    /// oluşturur ya da parolasını değiştirir. Parola hiçbir dosyaya yazılmaz; PostgreSQL yalnızca SCRAM özetini saklar.
    /// Programın kendi bağlantısı ("urun", rastgele parola) etkilenmez.</summary>
    public static async Task YoneticiAyarla(string kullanici, string parola)
    {
        kullanici = (kullanici ?? "").Trim();
        if (!System.Text.RegularExpressions.Regex.IsMatch(kullanici, "^[a-z_][a-z0-9_]{0,30}$"))
            throw new HataMesaji("Kullanıcı adı küçük harf, rakam ve _ olmalı (ör. root).");
        if (kullanici is Kullanici or "postgres") throw new HataMesaji($"\"{kullanici}\" programın kendi kullanıcısı; başka bir ad seç (ör. root).");
        if ((parola ?? "").Length < 8) throw new HataMesaji("Parola en az 8 karakter olmalı.");
        if (Durum != "calisiyor" || Port is null) throw new HataMesaji("Veritabanı çalışmıyor; önce başlat.");
        var p = ParolaOku() ?? throw new HataMesaji("Veritabanı parolası okunamadı.");
        await using var c = new NpgsqlConnection(Baglanti(Port.Value, p, "postgres"));
        await c.OpenAsync();
        // Komut hata verirse PostgreSQL metnini (parola içinde) kendi günlüğüne yazmasın
        await using (var k = new NpgsqlCommand("SET password_encryption = 'scram-sha-256'; SET log_min_error_statement = 'panic'; " +
                                               "SET log_statement = 'none'; SET log_min_duration_statement = -1", c)) await k.ExecuteNonQueryAsync();
        bool var_;
        await using (var k = new NpgsqlCommand("SELECT 1 FROM pg_roles WHERE rolname = @r", c))
        {
            k.Parameters.AddWithValue("r", kullanici);
            var_ = await k.ExecuteScalarAsync() != null;
        }
        // CREATE/ALTER ROLE parametre almaz: parola tırnak içinde, ' ikilenerek (standard_conforming_strings açık)
        var lit = "'" + parola.Replace("'", "''") + "'";
        var sql = var_ ? $"ALTER ROLE \"{kullanici}\" WITH LOGIN SUPERUSER PASSWORD {lit}"
                       : $"CREATE ROLE \"{kullanici}\" WITH LOGIN SUPERUSER PASSWORD {lit}";
        try { await using var k = new NpgsqlCommand(sql, c); await k.ExecuteNonQueryAsync(); }
        catch (PostgresException e) { throw new HataMesaji("Yönetici kaydedilemedi: " + e.MessageText); }   // SQL metni (parola) günlüğe düşmesin
    }

    // ------------------------------------------------------------------ durdurma, yeniden başlatma, yedek
    /// <summary>Günlük kuyruğunu yazar, depoyu dosyaya döndürür ve (bu süreç başlattıysa) sunucuyu durdurur.</summary>
    public static void Durdur(bool sunucuyu = true)
    {
        Task<JsonObject> b;
        lock (Kilit) b = _baslatma;
        try { b?.Wait(TimeSpan.FromSeconds(1)); } catch { }
        _depo?.Bosalt(TimeSpan.FromSeconds(3));
        Depo.DosyayaDon();
        _depo = null;
        if (sunucuyu && _bizBaslattik && OperatingSystem.IsWindows() && File.Exists(Bin("pg_ctl")))
        {
            try { Calistir(Bin("pg_ctl"), new[] { "stop", "-D", VeriKlasor, "-m", "fast", "-w", "-t", "20" }, 30, tamCikti: false).Wait(); } catch { }
            _bizBaslattik = false;
        }
        Port = null;
        if (Durum == "calisiyor") Durum = "kapali";
    }

    public static async Task<JsonObject> Yeniden()
    {
        Bildir("baslatiliyor", "Veritabanı yeniden başlatılıyor...");
        await Task.Run(() => Durdur());
        Kapali = false;
        return await Baslat(indir: true);
    }

    /// <summary>pg_dump ile düz SQL yedeği (şifreli API anahtarları ve şifreli günlükler dahil).</summary>
    public static async Task<string> Yedek(string hedef, CancellationToken t)
    {
        if (Durum != "calisiyor" || Port == null) throw new HataMesaji("Veritabanı çalışmıyor; yedek alınamaz (dosya modunda veriler dosyalardadır).");
        if (string.IsNullOrWhiteSpace(hedef)) throw new HataMesaji("Yedek dosyası seçilmedi.");
        var parola = ParolaOku() ?? throw new HataMesaji("Veritabanı parolası okunamadı.");
        var (kod, cikti) = await Calistir(Bin("pg_dump"), new[]
        {
            "-h", "127.0.0.1", "-p", Port.Value.ToString(Py.CI), "-U", Kullanici, "-d", VeritabaniAdi, "-F", "p", "-E", "UTF8",
            "--no-owner", "-f", hedef,
        }, 600, ortam: new() { ["PGPASSWORD"] = parola });
        if (kod != 0) throw new HataMesaji("pg_dump başarısız: " + Son(cikti));
        return hedef;
    }

    // ------------------------------------------------------------------ süreç
    static string Son(string s)
    {
        s = (s ?? "").Trim();
        return s.Length > 400 ? "…" + s[^400..] : s;
    }

    /// <summary>
    /// Aracı çalıştırır. Çıktı borulara alınır; <paramref name="tamCikti"/> false ise yalnızca sürecin bitmesi beklenir
    /// (pg_ctl start'ın başlattığı sunucu boruları açık tutar).
    /// </summary>
    static async Task<(int kod, string cikti)> Calistir(string exe, IEnumerable<string> args, int zamanSn,
        Dictionary<string, string> ortam = null, bool tamCikti = true)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true,
            WorkingDirectory = Kok,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        psi.Environment["LC_MESSAGES"] = "C";
        if (ortam != null) foreach (var (k, v) in ortam) psi.Environment[k] = v;
        var sb = new StringBuilder();
        using var p = new Process { StartInfo = psi };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
        p.Start();
        try { p.StandardInput.Close(); } catch { }
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        var bitti = await Task.Run(() => p.WaitForExit(zamanSn * 1000));
        if (!bitti)
        {
            try { p.Kill(true); } catch { }
            lock (sb) return (-1, sb + " (zaman aşımı)");
        }
        if (tamCikti)
            try { await Task.Run(() => p.WaitForExit()).WaitAsync(TimeSpan.FromSeconds(5)); } catch (TimeoutException) { }
        lock (sb) return (p.ExitCode, sb.ToString());
    }
}
