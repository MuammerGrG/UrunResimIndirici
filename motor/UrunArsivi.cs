using System.Text.RegularExpressions;

namespace UrunMotor;

/// <summary>
/// Ürün arşivi: resim kütüphanesindeki (Urun_Resimleri) bütün ürün resimleri. Klasör bütün firmalar için ortaktır ve her
/// indirmede büyür. Listedeki ürünün kendi kategorisinde resmi yoksa, arşivdeki aynı ürünün resmi internette aranmadan kullanılır.
/// Adın aynı olması yetmez: "Karışık", Tostlar'da tost, Pizzalar'da pizzadır (<see cref="AyniUrun"/>).
/// </summary>
public sealed class UrunArsivi
{
    /// <summary>Arşivdeki bir ürün. Adresler: resmin indirildiği adresler; resimle birlikte taşınır ki "Farklı resim" aynısını getirmesin.</summary>
    public sealed record Kayit(string Ad, string Kategori, List<string> Yollar, List<string> Adresler);

    readonly Dictionary<string, List<Kayit>> _adlar = new(StringComparer.Ordinal);
    readonly Dictionary<string, HashSet<string>> _olcusuz = new(StringComparer.Ordinal);
    readonly Dictionary<string, bool> _denetlenen = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Kullanılabilir resim sayısı.</summary>
    public int Sayi { get; private set; }

    static readonly Regex CokluEk = new(@"_(?:10|[1-9])$", RegexOptions.CultureInvariant);          // ad_1, ad_2 … (ürün başına çok resim)

    static bool UrunResmiMi(string yol) => !Path.GetFileName(yol).StartsWith('.') && Resim.ResimMi(yol);

    /// <summary>Kütüphaneyi ve .kullanilan_resimler.json'u (adı yazılı kart ve broşür işaretleri, resim adresleri) okur.</summary>
    public static UrunArsivi Oku(string kok, CancellationToken t = default)
    {
        var arsiv = new UrunArsivi();
        if (!Directory.Exists(kok)) return arsiv;
        var isaretler = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (anahtar, liste) in Arama.KullanilanOku(kok)) isaretler[anahtar.Replace('\\', '/')] = liste;
        var urunler = new Dictionary<string, Kayit>(StringComparer.OrdinalIgnoreCase);
        foreach (var yol in Klasor.TumDosyalar(kok).Where(UrunResmiMi).OrderBy(x => x, StringComparer.Ordinal))
        {
            t.ThrowIfCancellationRequested();
            var kategori = Path.GetRelativePath(kok, Path.GetDirectoryName(yol)).Replace('\\', '/');
            if (kategori == ".") kategori = "";
            var ad = CokluEk.Replace(Path.GetFileNameWithoutExtension(yol), "");
            var anahtar = $"{kategori}/{ad}";
            if (!urunler.TryGetValue(anahtar, out var k)) urunler[anahtar] = k = new Kayit(ad, kategori, new(), new());
            k.Yollar.Add(yol);
        }
        foreach (var (anahtar, k) in urunler) arsiv.Ekle(k, isaretler.GetValueOrDefault(anahtar));
        return arsiv;
    }

    /// <summary>Bu çalışmada konan resim: aynı ürün listede başka kategoride de varsa ona da kullanılır.</summary>
    public void Ekle(string ad, string kategori, string yol, List<string> isaretler)
    {
        if (yol != null) Ekle(new Kayit(ad, kategori, new() { yol }, new()), isaretler);
    }

    void Ekle(Kayit k, List<string> isaretler)
    {
        // Adı yazılı kart resim değildir; broşürden kesilen fotoğraf da başka bir işletmenin menüsündendir
        if (isaretler != null && (isaretler.Contains(Arama.YedekIsareti) || isaretler.Contains(Arama.BrosurIsareti))) return;
        if (isaretler != null) k.Adresler.AddRange(isaretler.Where(x => !x.StartsWith('#')));
        var j = Kelimeler(k.Ad);
        if (DbResim.Takim(j) is not { } anahtar) return;
        if (!_adlar.TryGetValue(anahtar, out var l)) _adlar[anahtar] = l = new();
        l.Add(k);
        Sayi += k.Yollar.Count;
        // "Ayran 300 ml" → ayran. Yalnızca tek ürünü gösteriyorsa işe yarar ("Cola 1 lt" ve "Cola 2,5 lt" varken "Cola" belirsizdir)
        if (DbResim.Olcusuz(j) is var o && o.Length < j.Length && DbResim.Takim(o) is { } oa)
        {
            if (!_olcusuz.TryGetValue(oa, out var s)) _olcusuz[oa] = s = new(StringComparer.Ordinal);
            s.Add(anahtar);
        }
    }

    /// <summary>Arşivde aynı ürünün en az <paramref name="adet"/> resmi. Birden çoksa kategorisi en yakın, sonra en yeni olan.</summary>
    public Kayit Bul(string ad, string kategoriYolu, int adet = 1)
    {
        var j = Kelimeler(ad);
        if (DbResim.IsletmeyeOzel(j) || DbResim.Takim(j) is not { } anahtar) return null;
        if (!_adlar.TryGetValue(anahtar, out var l)
            && !(_olcusuz.TryGetValue(anahtar, out var s) && s.Count == 1 && _adlar.TryGetValue(s.First(), out l))) return null;
        var kategori = Kelimeler(kategoriYolu);
        return l.Where(k => k.Yollar.Count >= adet && AyniUrun(ad, kategoriYolu, k.Kategori)
                            && !(k.Ad.Equals(ad, StringComparison.OrdinalIgnoreCase) && k.Kategori.Equals(kategoriYolu, StringComparison.OrdinalIgnoreCase)))
            .OrderByDescending(k => Kelimeler(k.Kategori).Intersect(kategori).Count())
            .ThenByDescending(k => File.GetLastWriteTimeUtc(k.Yollar[0]))
            .FirstOrDefault(k => KullanilirMi(k.Yollar[0]));
    }

    // Bozuk dosya kullanılmaz. Eski sürümler adı yazılı kartı işaretlemeden koyuyordu: seçilen aday görünüşünden de denetlenir.
    bool KullanilirMi(string yol)
    {
        if (_denetlenen.TryGetValue(yol, out var k)) return k;
        try { k = File.ReadAllBytes(yol) is var veri && Resim.Boyutlar(veri) != null && !Resim.YedekKartMi(veri); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { k = false; }
        return _denetlenen[yol] = k;
    }

    // ------------------------------------------------------------------ aynı ürün mü?
    static readonly Regex Cogul = new("(?:lar|ler)(?:i|imiz|iniz)?$", RegexOptions.CultureInvariant);

    /// <summary>Türkçe eklerden arındırır: "çorbası" → corba, "böreği" → borek, "pizzalarımız" → pizza. İki tarafa da aynı uygulanır.</summary>
    static string Kok(string k)
    {
        if (k.Length >= 6 && Cogul.Match(k) is { Success: true, Index: >= 3 } m) k = k[..m.Index];
        if (k.Length < 6 || k[^1] is not ('i' or 'u') || Sifat(k)) return k;
        static bool Unlu(char c) => c is 'a' or 'e' or 'i' or 'o' or 'u';
        if (k[^2] == 's' && Unlu(k[^3])) return k[..^2];                                             // çorba-sı, kızartma-sı
        if (Unlu(k[^2])) return k;
        return k[^2] switch { 'b' => k[..^2] + "p", 'g' => k[..^2] + "k", 'd' => k[..^2] + "t", _ => k[..^1] };   // kebab-ı, böreğ-i, pilav-ı
    }

    /// <summary>"kaşarlı", "soslu", "acısız": tek başına bir ürünü anlatmayan sıfat.</summary>
    static bool Sifat(string k) => k.Length >= 4 && (k.EndsWith("li", StringComparison.Ordinal) || k.EndsWith("lu", StringComparison.Ordinal)
                                                     || k.EndsWith("siz", StringComparison.Ordinal) || k.EndsWith("suz", StringComparison.Ordinal));

    static string[] Kelimeler(string s) => DbResim.Jetonlar((s ?? "").Replace('/', ' ')).Select(Kok).ToArray();

    static Dictionary<string, string> Sozluk(string s) => s.Split(';')
        .SelectMany(g => g.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Kok).ToArray() is var k ? k.Select(x => (x, k[0])) : null)
        .ToDictionary(x => x.x, x => x.Item2, StringComparer.Ordinal);

    // Ürünün nasıl göründüğünü söyleyen kelimeler (eş anlamlılar birlikte). Adında varsa ürün kendi başına bellidir: "Adana Dürüm",
    // "Kaşarlı Tost". Yoksa kategorisine bakılır: "Adana", Dürümler'de dürüm, Kebaplar'da porsiyondur.
    static readonly Dictionary<string, string> Bicim = Sozluk(
        "durum wrap; ekmek sandvic sandwich kumru tombik gobit; burger hamburger; pide; lahmacun; pizza; tost; corba; salata; makarna; manti; borek; " +
        "gozleme; kumpir; guvec; tava; sac; kahvalti; omlet; tatli; pasta; dondurma; waffle; krep; kurabiye; icecek mesrubat; kahve; cay; limonata; " +
        "milkshake; smoothie; kokteyl; bira; sarap; sebze meyve yesillik manav kuruyemis; kasap sarkuteri");
    // Yalnızca kategoride anlam katanlar: "Et", Dönerler'de et dönerdir; "Et Döner" ise her kategoride aynıdır
    static readonly Dictionary<string, string> Tur = Sozluk("doner; kofte; tavuk; balik; kokorec; tantuni");

    // Yerleşik sınıflandırıcının tanıdığı ürünler (ayran, künefe, menemen …). Döner, kebap ve tavuk türünü anlatmaz.
    static readonly string[][] Taninan = Metin.Restoran.Where(x => x.Item1 is not ("Döner" or "Kebap" or "Tavuk")).SelectMany(x => x.Item2)
        .Concat(new[] { "nugget", "schnitzel", "sinitzel" }).Select(Kelimeler).Where(k => k.Length > 1 || !Sifat(k[0])).ToArray();

    static readonly HashSet<string> Niteleme = new(StringComparer.Ordinal)
    {
        "karisik", "sade", "buyuk", "kucuk", "orta", "boy", "tam", "yarim", "ceyrek", "tek", "cift", "duble", "mini", "midi", "maxi", "normal", "ekstra",
        "extra", "ozel", "klasik", "spesiyal", "spesyal", "special", "super", "mega", "jumbo", "bol", "az", "cok", "soguk", "sicak", "taze", "gunluk",
        "kirmizi", "beyaz", "siyah", "yesil", "sari", "mavi", "pembe", "mor", "turuncu", "gri",
    };
    static readonly HashSet<string> GenelKategori = new(StringComparer.Ordinal)
    { "cesit", "urun", "yemek", "menu", "diger", "genel", "hazir", "sadece", "ana", "yan", "ev", "gun", "gunun", "ek" };

    static bool NitelemeMi(string k) => k.All(char.IsDigit) || Niteleme.Contains(k) || Sifat(k);

    /// <summary>Kategorinin görünüş hakkında söylediği; adında zaten geçen sayılmaz.</summary>
    static HashSet<string> Gorunus(string[] kategori, HashSet<string> ad)
    {
        var g = new HashSet<string>(StringComparer.Ordinal);
        foreach (var k in kategori.Where(k => !ad.Contains(k)))
            foreach (var (kelime, tur) in Bicim.Concat(Tur))
                if (k == kelime || (kelime.Length >= 5 && k.StartsWith(kelime, StringComparison.Ordinal))) g.Add(tur);      // "kahvaltılıklar"
        return g;
    }

    /// <summary>Adları aynı olan iki ürün, kategorilerine göre aynı görünen ürün mü? Emin olunamıyorsa hayır (internette aranır).</summary>
    public static bool AyniUrun(string ad, string kategoriA, string kategoriB)
    {
        var j = Kelimeler(ad).ToHashSet(StringComparer.Ordinal);
        if (j.Any(Bicim.ContainsKey) || Taninan.Any(t => t.All(j.Contains))) return true;
        string[] a = Kelimeler(kategoriA), b = Kelimeler(kategoriB);
        var ga = Gorunus(a, j);
        if (!ga.SetEquals(Gorunus(b, j))) return false;
        // "Karışık" gibi bir ad ancak iki kategori de aynı şeyi söylüyorsa aynı üründür
        return ga.Count > 0 || !j.All(NitelemeMi) || a.Intersect(b).Any(k => !GenelKategori.Contains(k) && !NitelemeMi(k));
    }
}
