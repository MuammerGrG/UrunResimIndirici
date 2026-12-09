using System.Buffers.Binary;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace UrunMotor;

/// <summary>Firma anahtarını diskte korur (Windows'ta DPAPI). Testlerde / Windows dışında TestKoruyucu kullanılır.</summary>
public interface IAnahtarKoruyucu
{
    string Ad { get; }
    byte[] Koru(byte[] anahtar);
    byte[] Ac(byte[] korunmus);
}

/// <summary>Windows DPAPI (ProtectedData, CurrentUser): anahtar yalnızca aynı Windows kullanıcısıyla açılır.</summary>
[SupportedOSPlatform("windows")]
public sealed class DpapiKoruyucu : IAnahtarKoruyucu
{
    static readonly byte[] Ek = Encoding.UTF8.GetBytes("UrunResimIndirici/arsiv/v1");
    public string Ad => "dpapi";
    public byte[] Koru(byte[] anahtar) => ProtectedData.Protect(anahtar, Ek, DataProtectionScope.CurrentUser);
    public byte[] Ac(byte[] korunmus) => ProtectedData.Unprotect(korunmus, Ek, DataProtectionScope.CurrentUser);
}

/// <summary>
/// YALNIZCA test / Windows dışı için: anahtar programdaki sabit bir anahtarla AES-GCM ile sarılır.
/// Gerçek koruma değildir; Windows'ta hiçbir zaman varsayılan olarak seçilmez.
/// </summary>
public sealed class TestKoruyucu : IAnahtarKoruyucu
{
    static readonly byte[] Sabit = SHA256.HashData(Encoding.UTF8.GetBytes("UrunResimIndirici/test-koruyucu"));
    public string Ad => "test";
    public byte[] Koru(byte[] anahtar)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var c = new byte[anahtar.Length]; var etiket = new byte[16];
        using (var g = new AesGcm(Sabit, 16)) g.Encrypt(nonce, anahtar, c, etiket);
        return nonce.Concat(etiket).Concat(c).ToArray();
    }
    public byte[] Ac(byte[] k)
    {
        var d = new byte[k.Length - 28];
        using (var g = new AesGcm(Sabit, 16)) g.Decrypt(k.AsSpan(0, 12), k.AsSpan(28), k.AsSpan(12, 16), d);
        return d;
    }
}

/// <summary>
/// Firma arşivinin şifrelenmesi (KVKK, "durağan veri şifreleme").
/// Firmalar\&lt;Firma&gt;\ klasöründe uygulamanın sakladığı müşteri veritabanı / SQL kopyaları &lt;ad&gt;.enc olarak tutulur:
///   - her firmanın kendi rastgele 256 bit anahtarı vardır: &lt;Firma&gt;\.anahtar (Windows'ta DPAPI ile korunur);
///   - dosya biçimi: "URIA" | sürüm(1) | dosya kimliği(16) | parçalar…  her parça: düz uzunluk(4, LE) | nonce(12) | etiket(16) | şifreli;
///     parçanın ek verisi (AAD) = dosya kimliği | parça sırası(8) | son parça mı(1): parçalar yer değiştiremez, dosya kesilemez.
/// Anahtar dosyası silinince (kripto-imha) o firmanın .enc dosyaları bir daha açılamaz.
/// Teslim klasörüne yazılan çıktı (kullanıcının müşteriye götürdüğü dosya) düz kalır; burası yalnızca uygulamanın kendi kopyasıdır.
/// </summary>
public static class Arsiv
{
    public const string Uzanti = ".enc";
    public const string AnahtarDosyasi = ".anahtar";
    public const string MetaDosyasi = ".arsiv.json";
    public const string ImhaIsareti = ".imha_edildi";
    public const string CalismaKlasoru = ".gecici";
    const int ParcaBoyu = 1 << 20;
    static readonly byte[] Sihir = "URIA"u8.ToArray();
    const byte Surum = 1;

    /// <summary>Anahtar koruyucu: Windows'ta DPAPI, başka sistemde (ve testte istenirse) TestKoruyucu.</summary>
    public static IAnahtarKoruyucu Koruyucu { get; set; } = VarsayilanKoruyucu();

    static IAnahtarKoruyucu VarsayilanKoruyucu() => OperatingSystem.IsWindows() ? new DpapiKoruyucu() : new TestKoruyucu();

    static readonly object Kilit = new();

    // ------------------------------------------------------------------ anahtar
    public static string AnahtarYolu(string firmaKlasor) => Path.Combine(firmaKlasor, AnahtarDosyasi);

    /// <summary>Firmanın anahtarını okur; yoksa ve <paramref name="olustur"/> ise yenisini üretip kaydeder, değilse null.</summary>
    public static byte[] Anahtar(string firmaKlasor, bool olustur)
    {
        lock (Kilit)
        {
            var y = AnahtarYolu(firmaKlasor);
            if (File.Exists(y))
            {
                var satirlar = File.ReadAllLines(y);
                if (satirlar.Length < 2 || satirlar[0] != "URIK1") throw new HataMesaji("Firma anahtar dosyası bozuk; şifreli arşiv açılamıyor.");
                var koruyucu = satirlar.Length > 2 ? satirlar[2].Trim() : "dpapi";
                if (koruyucu != Koruyucu.Ad)
                    throw new HataMesaji($"Firma anahtarı başka bir koruyucuyla ({koruyucu}) yazılmış; bu bilgisayarda / kullanıcıda açılamaz.");
                try { return Koruyucu.Ac(Convert.FromBase64String(satirlar[1].Trim())); }
                catch (Exception e) when (e is CryptographicException or FormatException)
                { throw new HataMesaji("Firma anahtarı açılamadı (başka Windows kullanıcısı ya da başka bilgisayar)."); }
            }
            if (!olustur) return null;
            Directory.CreateDirectory(firmaKlasor);
            var anahtar = RandomNumberGenerator.GetBytes(32);
            var gecici = y + ".yeni";
            File.WriteAllText(gecici, "URIK1\n" + Convert.ToBase64String(Koruyucu.Koru(anahtar)) + "\n" + Koruyucu.Ad + "\n");
            File.Move(gecici, y, false);
            try { File.SetAttributes(y, File.GetAttributes(y) | FileAttributes.Hidden); } catch { }
            return anahtar;
        }
    }

    // ------------------------------------------------------------------ akış şifreleme
    static byte[] Aad(byte[] kimlik, long sira, bool son)
    {
        var a = new byte[16 + 8 + 1];
        kimlik.CopyTo(a, 0);
        BinaryPrimitives.WriteInt64LittleEndian(a.AsSpan(16), sira);
        a[24] = son ? (byte)1 : (byte)0;
        return a;
    }

    public static void Sifrele(byte[] anahtar, Stream giris, Stream cikis)
    {
        var kimlik = RandomNumberGenerator.GetBytes(16);
        cikis.Write(Sihir); cikis.WriteByte(Surum); cikis.Write(kimlik);
        var a = new byte[ParcaBoyu]; var b = new byte[ParcaBoyu];
        int na = TamOku(giris, a);
        long sira = 0;
        using var g = new AesGcm(anahtar, 16);
        while (true)
        {
            // Bir sonraki parçayı önceden oku: son parça işaretlenebilsin (boş dosyada da bir son parça yazılır)
            int nb = na == ParcaBoyu ? TamOku(giris, b) : 0;
            bool son = nb == 0;
            var nonce = RandomNumberGenerator.GetBytes(12);
            var sifreli = new byte[na]; var etiket = new byte[16];
            g.Encrypt(nonce, a.AsSpan(0, na), sifreli, etiket, Aad(kimlik, sira, son));
            Span<byte> uz = stackalloc byte[4];
            BinaryPrimitives.WriteInt32LittleEndian(uz, na);
            cikis.Write(uz); cikis.Write(nonce); cikis.Write(etiket); cikis.Write(sifreli);
            if (son) break;
            (a, b) = (b, a); na = nb; sira++;
        }
        Array.Clear(a); Array.Clear(b);
    }

    public static void Coz(byte[] anahtar, Stream giris, Stream cikis)
    {
        var bas = new byte[4 + 1 + 16];
        if (TamOku(giris, bas) != bas.Length || !bas.AsSpan(0, 4).SequenceEqual(Sihir) || bas[4] != Surum)
            throw new CryptographicException("Şifreli arşiv dosyası değil ya da sürümü tanınmıyor.");
        var kimlik = bas.AsSpan(5, 16).ToArray();
        using var g = new AesGcm(anahtar, 16);
        var ust = new byte[4 + 12 + 16];
        long sira = 0;
        while (true)
        {
            if (TamOku(giris, ust) != ust.Length) throw new CryptographicException("Şifreli dosya kesik (son parça yok).");
            int n = BinaryPrimitives.ReadInt32LittleEndian(ust);
            if (n < 0 || n > ParcaBoyu) throw new CryptographicException("Şifreli dosya bozuk.");
            var sifreli = new byte[n];
            if (TamOku(giris, sifreli) != n) throw new CryptographicException("Şifreli dosya kesik.");
            var duz = new byte[n];
            // Yalnızca son parça kısa olabilir; tam boy parça dosyanın sonundaysa sondur. İşaret AAD'de olduğundan
            // dosya bir parça sınırında kesilirse etiket tutmaz.
            bool son = n < ParcaBoyu || giris.Position == giris.Length;
            g.Decrypt(ust.AsSpan(4, 12), sifreli, ust.AsSpan(16, 16), duz, Aad(kimlik, sira, son));
            cikis.Write(duz);
            Array.Clear(duz);
            if (son)
            {
                if (giris.Position != giris.Length) throw new CryptographicException("Şifreli dosyanın sonunda fazladan veri var.");
                return;
            }
            sira++;
        }
    }

    static int TamOku(Stream s, byte[] b)
    {
        int n = 0, r;
        while (n < b.Length && (r = s.Read(b, n, b.Length - n)) > 0) n += r;
        return n;
    }

    /// <summary>Dosya şifreli arşiv biçiminde mi (ilk baytlar)?</summary>
    public static bool SifreliMi(string yol)
    {
        try
        {
            using var f = File.OpenRead(yol);
            var b = new byte[5];
            return TamOku(f, b) == 5 && b.AsSpan(0, 4).SequenceEqual(Sihir);
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ dosya düzeyi
    /// <summary>
    /// Düz dosyanın şifreli kopyasını firma arşivine yazar: &lt;firmaKlasor&gt;\&lt;ad&gt;.enc (aynı adlısı varsa değişir).
    /// Önce geçici dosyaya yazılır, sonra yerine taşınır. Firma meta bilgisi (son iş zamanı) güncellenir.
    /// </summary>
    public static string Sakla(string firmaKlasor, string duzDosya, string ad = null)
    {
        Directory.CreateDirectory(firmaKlasor);
        var anahtar = Anahtar(firmaKlasor, olustur: true);
        var hedef = Path.Combine(firmaKlasor, Metin.GuvenliAd(ad ?? Path.GetFileName(duzDosya)) + Uzanti);
        var gecici = hedef + ".yaziliyor";
        try
        {
            using (var g = new FileStream(duzDosya, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var c = new FileStream(gecici, FileMode.Create, FileAccess.Write, FileShare.None))
                Sifrele(anahtar, g, c);
            File.Move(gecici, hedef, true);
        }
        finally
        {
            Array.Clear(anahtar);
            if (File.Exists(gecici)) try { File.Delete(gecici); } catch { }
        }
        MetaGuncelle(firmaKlasor, DateTime.Now);
        return hedef;
    }

    /// <summary>Şifreli dosyayı belleğe çözer (anahtar yoksa / silinmişse HataMesaji).</summary>
    public static byte[] CozBellek(string sifreliDosya)
    {
        var firma = Path.GetDirectoryName(Path.GetFullPath(sifreliDosya));
        var anahtar = Anahtar(firma, olustur: false)
                      ?? throw new HataMesaji("Bu şifreli dosyanın anahtarı yok (imha edilmiş olabilir); dosya açılamaz.");
        try
        {
            using var g = File.OpenRead(sifreliDosya);
            using var m = new MemoryStream();
            Coz(anahtar, g, m);
            return m.ToArray();
        }
        catch (CryptographicException) { throw new HataMesaji("Şifreli dosya açılamadı (anahtar uymuyor ya da dosya bozuk)."); }
        finally { Array.Clear(anahtar); }
    }

    /// <summary>Şifreli dosyayı <paramref name="hedef"/> yoluna düz olarak çözer.</summary>
    public static void CozDosyaya(string sifreliDosya, string hedef)
    {
        var firma = Path.GetDirectoryName(Path.GetFullPath(sifreliDosya));
        var anahtar = Anahtar(firma, olustur: false)
                      ?? throw new HataMesaji("Bu şifreli dosyanın anahtarı yok (imha edilmiş olabilir); dosya açılamaz.");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(hedef)));
            using var g = File.OpenRead(sifreliDosya);
            using var c = new FileStream(hedef, FileMode.Create, FileAccess.Write, FileShare.None);
            Coz(anahtar, g, c);
        }
        catch (CryptographicException)
        {
            try { File.Delete(hedef); } catch { }
            throw new HataMesaji("Şifreli dosya açılamadı (anahtar uymuyor ya da dosya bozuk).");
        }
        finally { Array.Clear(anahtar); }
    }

    /// <summary>
    /// Uygulamanın bir dosyaya ihtiyacı olduğunda şeffaf çözme: yol .enc ise (ya da düz yol yok ama yanında .enc varsa)
    /// firma klasörünün içindeki geçici çalışma klasörüne çözülür. Dönen nesne Dispose edilince geçici kopya silinir.
    /// Düz dosyada hiçbir şey yapılmaz.
    /// </summary>
    public static GeciciKopya Hazirla(string yol)
    {
        if (string.IsNullOrWhiteSpace(yol)) return new GeciciKopya(yol, null);
        var enc = yol.EndsWith(Uzanti, StringComparison.OrdinalIgnoreCase) ? yol
            : !File.Exists(yol) && File.Exists(yol + Uzanti) ? yol + Uzanti : null;
        if (enc == null || !File.Exists(enc) || !SifreliMi(enc)) return new GeciciKopya(yol, null);
        var calisma = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(enc)), CalismaKlasoru, Guid.NewGuid().ToString("N")[..10]);
        Directory.CreateDirectory(calisma);
        var duz = Path.Combine(calisma, Path.GetFileName(enc)[..^Uzanti.Length]);
        try { CozDosyaya(enc, duz); }
        catch { try { Directory.Delete(calisma, true); } catch { } throw; }
        return new GeciciKopya(duz, calisma);
    }

    public sealed class GeciciKopya : IDisposable
    {
        public readonly string Yol;
        readonly string _klasor;
        public GeciciKopya(string yol, string klasor) { Yol = yol; _klasor = klasor; }
        public bool Cozuldu => _klasor != null;
        public void Dispose()
        {
            if (_klasor == null) return;
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(_klasor, true); } catch { }
            try
            {
                var ust = Path.GetDirectoryName(_klasor);
                if (Directory.Exists(ust) && !Directory.EnumerateFileSystemEntries(ust).Any()) Directory.Delete(ust);
            }
            catch { }
        }
    }

    // ------------------------------------------------------------------ meta (son iş zamanı)
    public static void MetaGuncelle(string firmaKlasor, DateTime sonIs)
    {
        try
        {
            var y = Path.Combine(firmaKlasor, MetaDosyasi);
            // Windows'ta gizli dosyanın üzerine yazılamaz (UnauthorizedAccess): önce öznitelik kaldırılır
            if (File.Exists(y)) File.SetAttributes(y, FileAttributes.Normal);
            var o = new JsonObject { ["surum"] = 1, ["sonIs"] = sonIs.ToString("yyyy-MM-dd'T'HH:mm:ss", Py.CI) };
            File.WriteAllText(y, o.ToJsonString());
            try { File.SetAttributes(y, File.GetAttributes(y) | FileAttributes.Hidden); } catch { }
        }
        catch { }
    }

    /// <summary>Firmadaki son işin zamanı: meta dosyası, yoksa klasördeki dosyaların en yenisi.</summary>
    public static DateTime SonIs(string firmaKlasor)
    {
        try
        {
            var y = Path.Combine(firmaKlasor, MetaDosyasi);
            if (File.Exists(y) && JsonNode.Parse(File.ReadAllText(y))?["sonIs"]?.GetValue<string>() is { } s
                && DateTime.TryParseExact(s, "yyyy-MM-dd'T'HH:mm:ss", Py.CI, System.Globalization.DateTimeStyles.None, out var t))
                return t;
        }
        catch { }
        var en = DateTime.MinValue;
        try
        {
            foreach (var f in Directory.EnumerateFiles(firmaKlasor))
            {
                var ad = Path.GetFileName(f);
                if (ad.StartsWith('.')) continue;
                var w = File.GetLastWriteTime(f);
                if (w > en) en = w;
            }
        }
        catch { }
        return en == DateTime.MinValue ? Directory.GetLastWriteTime(firmaKlasor) : en;
    }
}
