using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;

namespace UrunMotor;

/// <summary>
/// Müşterinin kendi veritabanındaki ürün resimleri. Üç veritabanı da okunur:
///   1) POS SQL yedeği: tbl_urun.urunresim, ham JPEG/PNG (X'FFD8…', 0xFFD8… ya da _binary '…')
///   2) Satış SQL yedeği: tbl_hizlikategoriurun.hizliurunresim, JPEG'in base64 metni (X'2F396A…' = "/9j/…")
///   3) Pro (SQLite): products.image yalnızca dosya yoludur; dosyalar .db'nin yanındaki product-images klasöründedir
/// Yalnızca ürün tabloları okunur (izin listesi): müşteri, sipariş, personel ve ayar tablolarına bakılmaz.
/// Canlı Pro veritabanı açılmaz; geçici kopyası okunur ve silinir.
/// Resimler <see cref="Klasor"/> altında, her kaynak dosya için ayrı klasörde (vt_…) olduğu gibi saklanır. Klasör
/// adında ve indekste dosya ya da dükkân adı geçmez.
/// </summary>
public static class DbResim
{
    public static string Klasor { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "UrunResimIndirici", "Veritabani_Resimleri");

    const string IndeksDosyasi = "indeks.json";
    const int IndeksSurumu = 1, AzamiKaynak = 60, KucukSinir = 200;
    const RegexOptions CI = RegexOptions.CultureInvariant, CII = CI | RegexOptions.IgnoreCase;
    static readonly object Kilit = new();

    /// <summary>Bir ürünün veritabanındaki resmi. Ozet: resmin içerik özeti.</summary>
    public sealed record Kayit(string Ad, string Yol, int En, int Boy, string Ozet)
    {
        /// <summary>.kullanilan_resimler.json'a yazılan işaret. İçeriğe bağlıdır: aynı adlı ürünün başka müşterideki
        /// resmi "daha önce kullanıldı" sayılmaz.</summary>
        public string Isaret => "vt:" + Ozet;
        /// <summary>200 px altı (ör. Satış butonu 217×123): kütüphanedeki hazır resmin yerine geçirilmez.</summary>
        public bool Kucuk => Math.Min(En, Boy) < KucukSinir;
    }

    public sealed record UrunResmi(string Ad, byte[] Veri, int En, int Boy);

    public sealed class Okunan
    {
        public string Bicim;
        public readonly List<UrunResmi> Resimler = new();
        /// <summary>Pro: veritabanında resim yolu olup dosyası bulunamayan ürün sayısı.</summary>
        public int DosyasiYok;
    }

    // ------------------------------------------------------------------ okuma
    /// <summary>SQL yedeği ya da Pro veritabanındaki ürün resimleri. Firma arşivindeki şifreli kopya da olabilir.</summary>
    public static Okunan Oku(string yol, CancellationToken t = default)
    {
        using var kaynak = Arsiv.Hazirla(yol);
        if (!File.Exists(kaynak.Yol)) throw new HataMesaji("Dosya bulunamadı: " + yol);
        if (SqliteMi(kaynak.Yol)) return ProOku(kaynak.Yol, Path.GetDirectoryName(Path.GetFullPath(yol)), t);
        return DumpCoz(Sql.DumpOku(kaynak.Yol).metin, t);
    }

    static bool SqliteMi(string yol)
    {
        using var f = new FileStream(yol, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var b = new byte[15];
        return f.ReadAtLeast(b, b.Length, throwOnEndOfStream: false) == b.Length && Encoding.ASCII.GetString(b) == "SQLite format 3";
    }

    static readonly Regex UrunTablosu = new("urun|ürün|product", CII);
    static readonly Regex KisiselTablo = new("musteri|member|customer|adres|siparis|order|odeme|payment|eleman|personel|user|ayar|setting|firma|sms|vardiya|shift", CII);
    static bool UrunTablosuMu(string tablo) => UrunTablosu.IsMatch(tablo) && !KisiselTablo.IsMatch(tablo);

    // urunad, urun_adi, hizliurunad, name … (urunkategoriad, urunad_ing değil)
    static readonly Regex AdSutunu = new(@"^(?:\w*urun_?(?:ad[ıi]?|isi?m[ıi]?)|(?:product_?)?name|ad[ıi]?|isim)$", CII);
    static readonly Regex ResimSutunu = new("resim|image|foto|gorsel|picture", CII);

    static (int ad, int resim) SutunSec(IReadOnlyList<(string ad, string tip)> s)
    {
        static bool Yazi(string t) => t.Length == 0 || t.Contains("char") || t.Contains("text");
        static bool Ikili(string t) => t.Contains("blob") || t.Contains("binary");
        int ad = -1, resim = -1;
        for (int i = 0; i < s.Count; i++)
        {
            if (ad < 0 && AdSutunu.IsMatch(s[i].ad) && Yazi(s[i].tip)) ad = i;
            if (!ResimSutunu.IsMatch(s[i].ad)) continue;
            // blob, metin sütununa (resim adresi olabilir) yeğlenir
            if (resim < 0 || (Ikili(s[i].tip) && !Ikili(s[resim].tip))) resim = i;
        }
        return (ad, resim);
    }

    // ------------------------------------------------------------------ MySQL yedeği
    static readonly Regex InsertBasi = new(
        @"\GINSERT\s+(?:IGNORE\s+)?INTO\s+(?:[`""]?\w+[`""]?\.)?[`""]?(\w+)[`""]?\s*(?:\(([^)]*)\)\s*)?VALUES\s*", CII);

    /// <summary>MySQL-Front, mysqldump, HeidiSQL, phpMyAdmin yedekleri (tek ya da çok satırlı INSERT).</summary>
    public static Okunan DumpCoz(string dump, CancellationToken t = default)
    {
        var sonuc = new Okunan { Bicim = "SQL yedeği" };
        var tablolar = new Dictionary<string, List<Sutun>>(StringComparer.OrdinalIgnoreCase);
        int i = 0;
        while ((i = dump.IndexOf("INSERT", i, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            t.ThrowIfCancellationRequested();
            var m = IfadeBasiMi(dump, i) ? InsertBasi.Match(dump, i) : Match.Empty;
            if (!m.Success) { i += 6; continue; }
            i = m.Index + m.Length;
            var tablo = m.Groups[1].Value;
            int adI = -1, resimI = -1;
            if (UrunTablosuMu(tablo))
            {
                if (!tablolar.TryGetValue(tablo, out var s))
                {
                    try { s = Sql.SutunlariBul(dump, tablo); } catch (HataMesaji) { s = new(); }
                    tablolar[tablo] = s;
                }
                var adlar = m.Groups[2].Success
                    ? m.Groups[2].Value.Split(',').Select(x => x.Trim(' ', '\t', '\r', '\n', '`', '"')).ToList()
                    : s.Select(x => x.Ad).ToList();
                (adI, resimI) = SutunSec(adlar.Select(a =>
                    (a, s.FirstOrDefault(x => x.Ad.Equals(a, StringComparison.OrdinalIgnoreCase))?.Tip ?? "")).ToList());
            }
            if (adI < 0 || resimI < 0) { i = DemetleriOku(dump, i, null); continue; }
            if (tablo.Contains("hizli", StringComparison.OrdinalIgnoreCase)) sonuc.Bicim = "Satış SQL yedeği";
            i = DemetleriOku(dump, i, alan =>
            {
                if (alan.Count <= Math.Max(adI, resimI)) return;
                var ad = MetinDeger(dump[alan[adI].bas..alan[adI].son]);
                if (string.IsNullOrWhiteSpace(ad)) return;
                if (ResimCoz(IkiliDeger(dump[alan[resimI].bas..alan[resimI].son])) is { } r)
                    sonuc.Resimler.Add(new UrunResmi(ad.Trim(), r.veri, r.en, r.boy));
            });
        }
        return sonuc;
    }

    /// <summary>"INSERT" bir SQL ifadesinin başında mı? (Metin değerinin içinde geçen "insert" değil.)</summary>
    static bool IfadeBasiMi(string s, int i)
    {
        while (--i >= 0 && (s[i] == ' ' || s[i] == '\t')) { }
        return i < 0 || s[i] is '\n' or '\r' or ';' or '\uFEFF';
    }

    /// <summary>VALUES'tan sonrasını ifadenin sonuna (;) kadar okur; her demet için alanların [bas, son) aralıklarını verir.</summary>
    static int DemetleriOku(string s, int i, Action<List<(int bas, int son)>> demet)
    {
        var alanlar = new List<(int, int)>();
        int derinlik = 0, bas = i;
        bool tirnak = false;
        for (; i < s.Length; i++)
        {
            char c = s[i];
            if (tirnak)
            {
                if (c == '\\') i++;
                else if (c == '\'') tirnak = false;          // '' (ikilenmiş tırnak) kapanıp hemen yeniden açılır
                continue;
            }
            switch (c)
            {
                case '\'': tirnak = true; break;
                case '(':
                    if (derinlik++ == 0) { alanlar = new(); bas = i + 1; }
                    break;
                case ',':
                    if (derinlik == 1) { alanlar.Add((bas, i)); bas = i + 1; }
                    break;
                case ')':
                    if (derinlik > 0 && --derinlik == 0) { alanlar.Add((bas, i)); demet?.Invoke(alanlar); }
                    break;
                case ';':
                    if (derinlik == 0) return i + 1;
                    break;
            }
        }
        return s.Length;
    }

    // ------------------------------------------------------------------ SQL değerleri
    static readonly Regex KarakterOneki = new(@"^_[a-z0-9]+\s*(?=[x0'])", CII);                       // _binary '…', _utf8 X'…'
    static readonly Regex Donustur = new(@"^CONVERT\s*\(\s*(.+?)\s+USING\s+\w+\s*\)$", CII | RegexOptions.Singleline);

    static string Temiz(string v)
    {
        v = (v ?? "").Trim();
        if (v.Length == 0 || v.Equals("NULL", StringComparison.OrdinalIgnoreCase)) return null;
        return v[0] == '_' ? KarakterOneki.Replace(v, "") : v;
    }

    static byte[] Hex(string v)
    {
        try
        {
            if (v.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) return Convert.FromHexString(v.AsSpan(2));
            if (v.Length >= 3 && v[0] is 'X' or 'x' && v[1] == '\'' && v[^1] == '\'') return Convert.FromHexString(v.AsSpan(2, v.Length - 3));
        }
        catch (FormatException) { }
        return null;
    }

    static string Tirnakli(string v) => v.Length >= 2 && v[0] == '\'' && v[^1] == '\'' ? Sql.Coz(v[1..^1]) : null;

    /// <summary>SQL değeri → metin: 'x', X'…', 0x…, CONVERT(0x… USING utf8); NULL → null.</summary>
    public static string MetinDeger(string deger)
    {
        var v = Temiz(deger);
        if (v == null) return null;
        var m = Donustur.Match(v);
        if (m.Success && (v = Temiz(m.Groups[1].Value)) == null) return null;
        if (Hex(v) is { } b) return Encoding.UTF8.GetString(b);
        return Tirnakli(v) is { } s ? Utf8Onar(s) : v;
    }

    /// <summary>SQL değeri → baytlar. Tırnaklı değer, mysqldump'ın kaçışlı ham baytları ya da base64 metin olabilir.</summary>
    static byte[] IkiliDeger(string deger)
    {
        var v = Temiz(deger);
        if (v == null) return null;
        if (Hex(v) is { } b) return b;
        if (Tirnakli(v) is not { } s) return null;
        // Yedek 1254 olarak okunduysa bazı baytlar 0xFF üstü harflere dönüşmüştür (0xFE → ş); aynı kodlamayla geri alınır
        return s.Any(c => c > 0xFF) ? CodePagesEncodingProvider.Instance.GetEncoding(1254).GetBytes(s) : Encoding.Latin1.GetBytes(s);
    }

    // Ham bayt içeren yedek Latin1 / 1254 olarak okunur; o zaman UTF-8 yazılmış adlar bozuk görünür ("AyÅŸe" → "Ayşe")
    static readonly Encoding[] TekBayt =
    {
        Encoding.GetEncoding("iso-8859-1", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
        CodePagesEncodingProvider.Instance.GetEncoding(1254, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback),
    };
    static readonly UTF8Encoding KatiUtf8 = new(false, true);
    // Türkçe harflerin (ve €, – gibi işaretlerin) UTF-8'deki ilk baytı tek baytlı okununca bu harflerden biri olur
    static readonly char[] Utf8Izi = { 'Â', 'Ã', 'Ä', 'Å', 'â' };
    internal static string Utf8Onar(string s)
    {
        if (s.IndexOfAny(Utf8Izi) < 0) return s;
        foreach (var k in TekBayt)
            try { return KatiUtf8.GetString(k.GetBytes(s)); }
            catch (ArgumentException) { }                    // bu kodlamadan gelmiyor ya da UTF-8 değil: ad zaten doğru
        return s;
    }

    // ------------------------------------------------------------------ resim baytları
    static ReadOnlySpan<byte> Png => new byte[] { 0x89, 0x50, 0x4E, 0x47 };
    static string Uzanti(ReadOnlySpan<byte> b)
    {
        if (b.Length < 12) return null;
        if (b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return ".jpg";
        if (b.StartsWith(Png)) return ".png";
        if (b.StartsWith("GIF8"u8)) return ".gif";
        if (b.StartsWith("RIFF"u8) && b[8..].StartsWith("WEBP"u8)) return ".webp";
        return b.StartsWith("BM"u8) ? ".bmp" : null;
    }

    /// <summary>Ham resim ya da resmin base64 metni → (resim baytları, en, boy). Resim değilse null.</summary>
    public static (byte[] veri, int en, int boy)? ResimCoz(byte[] b)
    {
        if (b == null || b.Length < 24) return null;
        if (Uzanti(b) != null) return Olc(b);
        // base64 metin: Satış programı "/9j/…" yazar; "data:image/jpeg;base64," önekli de olabilir
        int bas = 0;
        if (b.AsSpan().StartsWith("data:"u8))
        {
            bas = b.AsSpan(0, Math.Min(b.Length, 100)).IndexOf((byte)',') + 1;
            if (bas == 0) return null;
        }
        foreach (var x in b.AsSpan(bas, Math.Min(16, b.Length - bas)))
            if (!char.IsAsciiLetterOrDigit((char)x) && x is not ((byte)'+' or (byte)'/' or (byte)'=' or (byte)'\r' or (byte)'\n')) return null;
        var s = string.Concat(Encoding.ASCII.GetString(b, bas, b.Length - bas).Where(c => !char.IsWhiteSpace(c)));
        try
        {
            var c = Convert.FromBase64String(s[..(s.Length - s.Length % 4)]);         // blob sınırında kesilmiş olabilir
            return Uzanti(c) != null ? Olc(c) : null;
        }
        catch (FormatException) { return null; }
    }

    static (byte[] veri, int en, int boy)? Olc(byte[] b)
    {
        if (Resim.Boyutlar(b) is not { } o || o.en < 16 || o.boy < 16) return null;
        return (b, o.en, o.boy);
    }

    // ------------------------------------------------------------------ Pro (SQLite)
    static readonly Regex GeciciKlasor = new("^dbresim_[0-9a-f]{8}$", CI);
    /// <summary>Pro veritabanının okunurken kullanılan geçici kopyasının klasörü mü? (Temizlik de tanır.)</summary>
    public static bool GeciciMi(string klasorAdi) => GeciciKlasor.IsMatch(klasorAdi ?? "");

    static Okunan ProOku(string db, string klasor, CancellationToken t)
    {
        var sonuc = new Okunan { Bicim = "Pro veritabanı" };
        // Program yarıda kapandıysa kalan kopyalar kişisel veri içerir
        foreach (var d in Directory.EnumerateDirectories(Path.GetTempPath(), "dbresim_*"))
            if (GeciciMi(Path.GetFileName(d)) && Directory.GetLastWriteTimeUtc(d) < DateTime.UtcNow.AddHours(-1))
                try { Directory.Delete(d, true); } catch { }
        var gecici = Path.Combine(Path.GetTempPath(), "dbresim_" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(gecici);
        try
        {
            var kopya = Path.Combine(gecici, "kopya.db");
            Kopyala(db, kopya);
            if (File.Exists(db + "-wal")) Kopyala(db + "-wal", kopya + "-wal");
            using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = kopya, Pooling = false }.ToString());
            c.Open();
            static string Tirnak(string ad) => "\"" + ad.Replace("\"", "\"\"") + "\"";
            var tablolar = Satirlar(c, "SELECT name FROM sqlite_master WHERE type='table'").Select(r => Yazi(r[0])).Where(UrunTablosuMu).ToList();
            foreach (var tablo in tablolar)
            {
                var sutunlar = Satirlar(c, $"PRAGMA table_info({Tirnak(tablo)})").Select(r => (ad: Yazi(r[1]), tip: Yazi(r[2]).ToLowerInvariant())).ToList();
                var (adI, resimI) = SutunSec(sutunlar);
                if (adI < 0 || resimI < 0) continue;
                foreach (var r in Satirlar(c, $"SELECT {Tirnak(sutunlar[adI].ad)}, {Tirnak(sutunlar[resimI].ad)} FROM {Tirnak(tablo)}"))
                {
                    t.ThrowIfCancellationRequested();
                    var ad = Yazi(r[0]).Trim();
                    if (ad.Length == 0 || r[1] == null) continue;
                    var ham = r[1] as byte[];
                    if (ham == null)
                    {
                        var s = Yazi(r[1]).Trim();
                        if (s.Length == 0) continue;
                        ham = Encoding.UTF8.GetBytes(s);
                        if (ResimCoz(ham) == null)
                        {
                            var yol = ResimDosyasi(s, klasor);
                            if (yol == null) { sonuc.DosyasiYok++; continue; }
                            ham = File.ReadAllBytes(yol);
                        }
                    }
                    if (ResimCoz(ham) is { } x) sonuc.Resimler.Add(new UrunResmi(ad, x.veri, x.en, x.boy));
                }
            }
        }
        catch (SqliteException e) { throw new HataMesaji("Pro veritabanı okunamadı: " + e.Message); }
        finally { try { Directory.Delete(gecici, true); } catch { } }
        return sonuc;
    }

    static string Yazi(object o) => Convert.ToString(o, CultureInfo.InvariantCulture) ?? "";

    static IEnumerable<object[]> Satirlar(SqliteConnection c, string sql)
    {
        using var k = c.CreateCommand();
        k.CommandText = sql;
        using var r = k.ExecuteReader();
        while (r.Read())
        {
            var d = new object[r.FieldCount];
            for (int i = 0; i < d.Length; i++) d[i] = r.IsDBNull(i) ? null : r.GetValue(i);
            yield return d;
        }
    }

    static void Kopyala(string kaynak, string hedef)
    {
        using var g = new FileStream(kaynak, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var h = File.Create(hedef);
        g.CopyTo(h);
    }

    /// <summary>
    /// Pro'nun tuttuğu yoldan resim dosyası. Önce .db'nin yanındaki product-images klasörüne bakılır. Yolun kendisi yalnızca
    /// Pro'nun resim klasörü dışındaysa kullanılır: bu bilgisayardaki aynı adlı dosya (u1.jpg …) başka bir müşterinin
    /// veritabanına ait olabilir. Ağ yolları (\\sunucu\…) hiç açılmaz.
    /// </summary>
    static string ResimDosyasi(string yol, string klasor)
    {
        var ad = yol.Replace('\\', '/').Split('/')[^1];
        if (ad.Length == 0 || ad.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
        var yaninda = Path.Combine(klasor ?? "", "product-images", ad);
        if (File.Exists(yaninda)) return yaninda;
        bool surucuYolu = yol.Length > 3 && char.IsAsciiLetter(yol[0]) && yol[1] == ':' && yol[2] is '\\' or '/';
        return surucuYolu && !yol.Contains("product-images", StringComparison.OrdinalIgnoreCase) && Resim.ResimMi(yol) && File.Exists(yol) ? yol : null;
    }

    // ------------------------------------------------------------------ ürün adı eşleştirme
    static readonly Regex Ayrac = new(@"[^\p{L}\p{N}]+", CI);
    static readonly Regex HarfSayi = new(@"(?<=\p{N})(?=\p{L})|(?<=\p{L})(?=\p{N})", CI);
    static readonly Dictionary<string, string> Esanlam = new()
    {
        ["cola"] = "kola", ["l"] = "lt", ["litre"] = "lt", ["gram"] = "gr", ["g"] = "gr", ["kilo"] = "kg",
        ["pors"] = "porsiyon", ["prs"] = "porsiyon", ["por"] = "porsiyon",
    };
    static readonly HashSet<string> Dolgu = new() { "ve", "ile", "adet", "porsiyon" };
    static readonly HashSet<string> Birim = new() { "lt", "ml", "cl", "gr", "kg" };

    /// <summary>"COLA 2.5 LT" ve "Cola 2,5lt" → kola 2 5 lt. Sayılar korunur: "Menü 1" ile "Menü 2" ayrı üründür.</summary>
    internal static string[] Jetonlar(string ad)
    {
        var s = Metin.Norm(Metin.Emojisiz(ad ?? "")).Normalize(NormalizationForm.FormD);
        s = string.Concat(s.Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
        return Py.SplitWs(HarfSayi.Replace(Ayrac.Replace(s, " "), " ")).Select(k => Esanlam.GetValueOrDefault(k, k)).ToArray();
    }

    static bool SayiMi(string k) => k.All(char.IsDigit);

    /// <summary>Kelime sırasından ve dolgu kelimelerden bağımsız: "Patates Porsiyon" = "PORSİYON PATATES".</summary>
    internal static string Takim(IEnumerable<string> j)
    {
        var d = j.Where(k => !Dolgu.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToArray();
        return d.All(SayiMi) ? null : string.Join(' ', d);
    }

    /// <summary>Ölçüsü atılmış: "SU 0,5 LT" → su. Sayı yalnızca ölçü biriminden hemen önceyse atılır ("Menü 1" kalır).</summary>
    internal static string[] Olcusuz(string[] j)
    {
        var d = new List<string>();
        foreach (var k in j)
        {
            if (!Birim.Contains(k) || d.Count == 0 || !SayiMi(d[^1])) { d.Add(k); continue; }
            while (d.Count > 0 && SayiMi(d[^1])) d.RemoveAt(d.Count - 1);
        }
        return d.ToArray();
    }

    /// <summary>"Menü 1", "Kampanya 2" gibi adlar her işletmede başka bir şeydir: başka firmanın resmi kullanılmaz.</summary>
    internal static bool IsletmeyeOzel(string[] j) => j.Any(k => k.StartsWith("menu", StringComparison.Ordinal)
        || k.StartsWith("kampanya", StringComparison.Ordinal) || k.StartsWith("firsat", StringComparison.Ordinal));

    // ------------------------------------------------------------------ kaynak klasörü (vt_…)
    sealed class IndeksSatiri
    {
        public string Ad { get; set; }
        public string Dosya { get; set; }
        public int En { get; set; }
        public int Boy { get; set; }
        public string Ozet { get; set; }
    }
    sealed class Indeks
    {
        public int Surum { get; set; }
        public string Bicim { get; set; }
        public int DosyasiYok { get; set; }
        public List<IndeksSatiri> Urunler { get; set; } = new();
    }
    static readonly JsonSerializerOptions Json = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    sealed class Kaynak
    {
        public string Bicim, Kimlik = "";
        public int DosyasiYok, Adet;
        readonly Dictionary<string, Kayit> _birebir = new(), _takim = new(), _olcusuz = new();

        public static Kaynak Yukle(string klasor)
        {
            try
            {
                var i = JsonSerializer.Deserialize<Indeks>(File.ReadAllText(Path.Combine(klasor, IndeksDosyasi)));
                if (i == null || i.Surum != IndeksSurumu) return null;
                var k = new Kaynak
                {
                    Bicim = i.Bicim, DosyasiYok = i.DosyasiYok,
                    Kimlik = DbResim.Ozet(Encoding.ASCII.GetBytes(string.Concat(i.Urunler.Select(x => x.Ozet))))[..8],
                };
                foreach (var u in i.Urunler)
                {
                    var yol = Path.Combine(klasor, Path.GetFileName(u.Dosya ?? ""));
                    if (File.Exists(yol)) k.Ekle(new Kayit(u.Ad, yol, u.En, u.Boy, u.Ozet));
                }
                return i.Urunler.Count > 0 && k.Adet == 0 ? null : k;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
        }

        void Ekle(Kayit r)
        {
            var j = Jetonlar(r.Ad);
            if (j.Length == 0) return;
            Adet++;
            _birebir.TryAdd(string.Join(' ', j), r);
            if (Takim(j) is { } t) _takim.TryAdd(t, r);
            // Ölçüsüz ad yalnızca tek ürünü gösteriyorsa işe yarar ("COLA 1 LT" + "COLA 2.5 LT" → hangisi belli değil)
            if (Olcusuz(j) is var o && o.Length < j.Length && Takim(o) is { } ot && !_olcusuz.TryAdd(ot, r)) _olcusuz[ot] = null;
        }

        public Kayit Bul(string[] j)
        {
            if (_birebir.TryGetValue(string.Join(' ', j), out var r)) return r;
            if (Takim(j) is not { } t) return null;
            return _takim.TryGetValue(t, out r) || _olcusuz.TryGetValue(t, out r) ? r : null;
        }
    }

    static string Ozet(byte[] b) => Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant();

    /// <summary>Kaynağın değişip değişmediği: boyut + tarih (Pro'da -wal ve product-images klasörü de).</summary>
    static string Imza(string yol)
    {
        var s = new StringBuilder();
        foreach (var f in new[] { new FileInfo(yol), new FileInfo(yol + "-wal") })
            if (f.Exists) s.Append(f.Length).Append('-').Append(f.LastWriteTimeUtc.Ticks).Append(';');
        var resimler = new DirectoryInfo(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(yol)) ?? "", "product-images"));
        if (resimler.Exists) s.Append(resimler.LastWriteTimeUtc.Ticks);
        return Ozet(Encoding.ASCII.GetBytes(s.ToString()))[..8];
    }

    static Kaynak KaynakHazirla(string dosya, out string klasor, CancellationToken t)
    {
        var gercek = File.Exists(dosya) ? dosya : dosya + Arsiv.Uzanti;
        if (!File.Exists(gercek)) throw new HataMesaji("dosya bulunamadı");
        var onek = "vt_" + Ozet(Encoding.UTF8.GetBytes(Path.GetFullPath(dosya).ToLowerInvariant()))[..8];
        klasor = Path.Combine(Klasor, $"{onek}_{Imza(gercek)}");
        var indeks = Path.Combine(klasor, IndeksDosyasi);
        if (Kaynak.Yukle(klasor) is { } hazir)
        {
            try { File.SetLastWriteTimeUtc(indeks, DateTime.UtcNow); } catch { }     // en son kullanılan en son budanır
            return hazir;
        }
        Yaz(klasor, Oku(dosya, t), t);
        // Aynı dosyanın önceki hâli ve çok eski kaynaklar
        foreach (var d in Directory.EnumerateDirectories(Klasor, onek + "_*"))
            if (!string.Equals(d, klasor, StringComparison.OrdinalIgnoreCase)) try { Directory.Delete(d, true); } catch { }
        foreach (var d in Directory.GetDirectories(Klasor, "vt_*")
                     .OrderByDescending(d => File.GetLastWriteTimeUtc(Path.Combine(d, IndeksDosyasi))).Skip(AzamiKaynak))
            try { Directory.Delete(d, true); } catch { }
        return Kaynak.Yukle(klasor) ?? new Kaynak();
    }

    static void Yaz(string klasor, Okunan o, CancellationToken t)
    {
        if (Directory.Exists(klasor)) Directory.Delete(klasor, true);                 // yarım kalmış yazım
        Directory.CreateDirectory(klasor);
        var ind = new Indeks { Surum = IndeksSurumu, Bicim = o.Bicim, DosyasiYok = o.DosyasiYok };
        var dosyalar = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // Aynı ürün birden çok satırdaysa en büyük resmi alınır
        foreach (var g in o.Resimler.GroupBy(x => string.Join(' ', Jetonlar(x.Ad))).Where(g => g.Key.Length > 0))
        {
            t.ThrowIfCancellationRequested();
            var r = g.OrderByDescending(x => (long)x.En * x.Boy).ThenByDescending(x => x.Veri.Length).First();
            var ad = string.Concat(Metin.GuvenliAd(Metin.Emojisiz(r.Ad)).Where(c => !char.IsControl(c)));
            if (ad.Length > 80) ad = ad[..80];
            ad = ad.Trim(' ', '.');
            if (ad.Length == 0) ad = "urun";
            var uzanti = Uzanti(r.Veri);
            var dosya = ad + uzanti;
            for (int n = 2; !dosyalar.Add(dosya); n++) dosya = $"{ad} ({n}){uzanti}";
            File.WriteAllBytes(Path.Combine(klasor, dosya), r.Veri);
            ind.Urunler.Add(new IndeksSatiri { Ad = r.Ad, Dosya = dosya, En = r.En, Boy = r.Boy, Ozet = Ozet(r.Veri)[..16] });
        }
        File.WriteAllText(Path.Combine(klasor, IndeksDosyasi), JsonSerializer.Serialize(ind, Json), new UTF8Encoding(false));
    }

    // ------------------------------------------------------------------ kullanım
    public sealed record DosyaSonucu(string Yol, string Bicim, int Adet, int DosyasiYok, string Hata);

    /// <summary>Bir işte kullanılacak veritabanı resimleri: seçili dosyalar (bu müşterinin) + daha önce okunmuş diğerleri.</summary>
    public sealed class Secim
    {
        internal readonly List<object> Secili = new(), Arsivdekiler = new();
        public readonly List<DosyaSonucu> Dosyalar = new();
        /// <summary>Seçili dosyaların içerik kimliği (aynı soruyu tekrar sormamak için).</summary>
        public string Kimlik = "";

        /// <summary>Seçili dosyalarda (öncelik sırasıyla) adı tutan ürünün resmi.</summary>
        public Kayit Bul(string ad) => Ara(Secili, Jetonlar(ad));

        /// <summary>Daha önce okunmuş başka veritabanlarında adı tutan ürünün resmi. Oradaki kategori bilinmediğinden, ürünün ne
        /// olduğunu ancak kategorisi söylüyorsa ("Karışık", Tostlar'da) bakılmaz.</summary>
        public Kayit ArsivBul(string ad, string kategoriYolu = null)
        {
            var j = Jetonlar(ad);
            return IsletmeyeOzel(j) || !UrunArsivi.AyniUrun(ad, kategoriYolu, null) ? null : Ara(Arsivdekiler, j);
        }

        static Kayit Ara(List<object> kaynaklar, string[] j)
        {
            if (j.Length == 0) return null;
            foreach (Kaynak k in kaynaklar)
                if (k.Bul(j) is { } r) return r;
            return null;
        }
    }

    /// <summary>Seçili dosyaları okur (değişmediyse yeniden okumaz) ve daha önce okunmuş kaynakları yükler.</summary>
    public static Secim Hazirla(IEnumerable<string> dosyalar, Action<string> log = null, CancellationToken t = default)
    {
        log ??= _ => { };
        var secim = new Secim();
        lock (Kilit)
        {
            Directory.CreateDirectory(Klasor);
            var secili = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in dosyalar.Where(x => !string.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var ad = Path.GetFileName(d);
                try
                {
                    var k = KaynakHazirla(d, out var klasor, t);
                    secili.Add(klasor);
                    secim.Secili.Add(k);
                    secim.Kimlik += k.Kimlik + ";";
                    secim.Dosyalar.Add(new DosyaSonucu(d, k.Bicim, k.Adet, k.DosyasiYok, null));
                    if (k.Adet > 0) log($"  ✓ {ad} ({k.Bicim}): {k.Adet} ürün resmi" + (k.DosyasiYok > 0 ? $", {k.DosyasiYok} ürünün resim dosyası yok" : ""));
                    else if (k.DosyasiYok > 0)
                        log($"  ! {ad}: {k.DosyasiYok} ürünün resmi var ama dosyaları bulunamadı. Pro resimleri ayrı tutar: product-images klasörünü .db dosyasının yanına kopyala.");
                    else log($"  • {ad} ({k.Bicim}): içinde ürün resmi yok");
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    log($"  ✗ {ad}: veritabanındaki resimler okunamadı ({e.Message})");
                    secim.Dosyalar.Add(new DosyaSonucu(d, null, 0, 0, e.Message));
                }
            }
            foreach (var klasor in Directory.GetDirectories(Klasor, "vt_*").Where(k => !secili.Contains(k))
                         .OrderByDescending(k => File.GetLastWriteTimeUtc(Path.Combine(k, IndeksDosyasi))))
                if (Kaynak.Yukle(klasor) is { Adet: > 0 } k) secim.Arsivdekiler.Add(k);
        }
        return secim;
    }
}
