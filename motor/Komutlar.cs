using System.Text.Json.Nodes;

namespace UrunMotor;

/// <summary>Arayüzden gelen komutlar.</summary>
public static class Komutlar
{
    // ------------------------------------------------------------------ JSON yardımcıları
    static string S(JsonObject a, string k, string v = "")
    {
        var n = a[k];
        if (n == null) return v;
        return n.GetValueKind() == System.Text.Json.JsonValueKind.String ? n.GetValue<string>() : n.ToJsonString();
    }
    static double D(JsonObject a, string k, double v)
    {
        var n = a[k];
        if (n == null) return v;
        if (n.GetValueKind() == System.Text.Json.JsonValueKind.Number) return double.Parse(n.ToJsonString(), Py.CI);
        if (n.GetValueKind() == System.Text.Json.JsonValueKind.String && double.TryParse(Py.Strip(n.GetValue<string>()).Replace(',', '.'),
                System.Globalization.NumberStyles.Float, Py.CI, out var d) && double.IsFinite(d)) return d;
        if (n.GetValueKind() == System.Text.Json.JsonValueKind.String && n.GetValue<string>().Trim().Length > 0)
            throw new HataMesaji($"'{n.GetValue<string>()}' sayı değil (Fiyat/KDV sayı olmalı).");
        return v;
    }
    static int I(JsonObject a, string k, int v) => (int)Math.Round(D(a, k, v));
    static bool B(JsonObject a, string k, bool v = false)
    {
        var n = a[k];
        return n == null ? v : n.GetValueKind() switch
        {
            System.Text.Json.JsonValueKind.True => true,
            System.Text.Json.JsonValueKind.False => false,
            _ => v,
        };
    }
    static List<string> L(JsonObject a, string k) =>
        a[k] is JsonArray d ? d.Where(x => x != null).Select(x => x.GetValue<string>()).ToList() : new List<string>();

    /// <summary>Resim kütüphanesindeki ürün klasörü ve ürün adı; ikisi de kütüphanenin dışına çıkamaz.</summary>
    static string UrunKlasoru(JsonObject a, out string ad)
    {
        var kok = S(a, "cikti"); ad = S(a, "ad");
        if (kok.Length == 0) throw new HataMesaji("Resim ana klasörü seçilmedi.");
        var klasor = Sql.KlasorYolu(kok, S(a, "yol"));
        if (ad.Trim(' ', '.').Length == 0 || ad.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 || !Temizlik.AltindaMi(klasor, kok))
            throw new HataMesaji("Geçersiz ürün ya da kategori adı.");
        return klasor;
    }

    /// <summary>Arayüzün gönderdiği canlı (Pro db) ve kaynak (müşteri SQL yedekleri) yollarını Temizlik'e bildirir.</summary>
    static void KorunanlariAyarla(JsonObject a) => Temizlik.CanliYollariAyarla(L(a, "canli"), L(a, "kaynak"));

    static JsonNode Sayi(double? d) => d.HasValue ? JsonValue.Create(d.Value) : null;

    public static JsonArray KategoriJson(List<Kategori> k, string resimKok = null, Dictionary<string, string> gercek = null) =>
        new(k.Select(x =>
        {
            string klasor = null;
            if (resimKok != null || gercek != null)
            {
                if (gercek == null || !gercek.TryGetValue(x.Yol, out klasor)) klasor = Sql.KlasorYolu(resimKok ?? "", x.Yol);
            }
            return (JsonNode)new JsonObject
            {
                ["yol"] = x.Yol,
                ["urunler"] = new JsonArray(x.Urunler.Select(u => (JsonNode)new JsonObject
                {
                    ["ad"] = u.Ad, ["arama"] = u.Arama, ["fiyat"] = Sayi(u.Fiyat),
                    ["porsiyonlar"] = new JsonArray(u.Porsiyonlar.Select(p => (JsonNode)new JsonObject { ["ad"] = p.Ad, ["fiyat"] = Sayi(p.Fiyat) }).ToArray()),
                    ["resim"] = klasor != null ? Sql.ResimBul(klasor, gercek != null ? u.Arama : u.Ad) : null,
                }).ToArray()),
            };
        }).ToArray());

    static Yapay.Saglayici Saglayici(JsonObject a)
    {
        var s = a["saglayici"] as JsonObject ?? new JsonObject();
        foreach (var k in new[] { "geminiAnahtar", "mistralAnahtar", "groqAnahtar", "nvidiaAnahtar" }) Gunluk.GizliEkle(S(s, k));
        return new Yapay.Saglayici(S(s, "ad", "gemini"), S(s, "geminiAnahtar"), S(s, "model"), S(s, "mistralAnahtar"), S(s, "groqAnahtar"),
            S(s, "nvidiaAnahtar"));
    }

    static Dictionary<string, Arama.Kirpma> Kirpmalar(JsonObject a)
    {
        var d = new Dictionary<string, Arama.Kirpma>();
        if (a["kirpmalar"] is JsonObject k)
            foreach (var (ad, v) in k)
                if (v is JsonObject o && o["kutu"] is JsonArray kutu && kutu.Count == 4)
                    d[ad] = new Arama.Kirpma(S(o, "dosya"), kutu.Select(x => x.GetValue<double>()).ToArray());
        return d;
    }

    static JsonObject KirpmaJson(Dictionary<string, Arama.Kirpma> k)
    {
        var o = new JsonObject();
        foreach (var (ad, v) in k)
            o[ad] = new JsonObject { ["dosya"] = v.Dosya, ["kutu"] = new JsonArray(v.Kutu.Select(x => (JsonNode)JsonValue.Create(x)).ToArray()) };
        return o;
    }

    /// <summary>Başlıksız listeyi kategorilere ayırır: varsa yapay zekâ, yoksa yerleşik sınıflandırıcı.</summary>
    static async Task<(string metin, string yontem)> Siniflandir(string metin, Yapay.Saglayici s, Is c, bool yapayZeka)
    {
        if (!Metin.BasliksizMi(metin)) return (metin, "hazir");
        if (yapayZeka && (s.Ad == "ollama" || s.AnahtarVar))
        {
            try
            {
                var yeni = await Yapay.ListeyiDuzenle(metin, s, c.Log, c.T);
                if (Py.SplitLines(yeni).Any(x => Py.Strip(x).StartsWith("#", StringComparison.Ordinal))) return (yeni, "yapay");
            }
            catch (OperationCanceledException) when (c.T.IsCancellationRequested) { throw; }
            catch (Exception e) { c.Log($"Yapay zekâ ile ayrılamadı ({(e.Message.Length > 150 ? e.Message[..150] : e.Message)})."); }
        }
        c.Log("Yerleşik sınıflandırıcı ile kategorilere ayrılıyor...");
        return (Metin.YerelSiniflandir(metin), "yerel");
    }

    static int Say(List<Kategori> k) => k.Sum(x => x.Urunler.Count);

    /// <summary>Resim kontrolü açık ve yapay zekâ anahtarı varsa: adaylardan ürünü gösteren resmi seçtiren işlev.</summary>
    static Func<List<string>, string, string, string, Task<int>> Dogrulayici(JsonObject a, Is c, bool yemek = true)
    {
        if (!B(a, "resimKontrol", true)) return null;
        var s = Saglayici(a);
        if (s.Ad == "ollama" || !s.AnahtarVar) return null;
        return (dosyalar, ad, arama, yol) => Yapay.ResimSec(dosyalar, ad, arama, yol.Replace("/", " / "), s, c.T, yemek);
    }

    static readonly string[] ManavKategori = { "sebze", "meyve", "yesillik", "kuruyemis" };

    /// <summary>Kendine özel arama terimi olmayan ürünlere (ör. "Hot Chick") yapay zekâyla "acılı tavuk burger" gibi terim yazar.</summary>
    /// <summary>Arayüzün gönderdiği vtDosyalar: dizi → veritabanındaki resimler açık (seçili dosyalar öncelik sırasıyla),
    /// yoksa kapalı.</summary>
    static async Task<DbResim.Secim> VtSecim(JsonObject a, Is c, Action<string> log = null)
    {
        if (a["vtDosyalar"] is not JsonArray) return null;
        var dosyalar = L(a, "vtDosyalar");
        try { return await Task.Run(() => DbResim.Hazirla(dosyalar, log, c.T), c.T); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            c.Log("Veritabanındaki resimler kullanılamıyor: " + e.Message);
            return null;
        }
    }

    /// <summary>İnternette aranacak ürünlere yapay zekâyla arama terimi yazar; yazılan ürün sayısı döner.</summary>
    static async Task<int> AramaTerimleriYaz(List<Kategori> k, Yapay.Saglayici s, Is c, HashSet<Urun> aranacak)
    {
        if (s.Ad == "ollama" || !s.AnahtarVar) return 0;
        var eksik = new List<(Kategori kat, Urun u)>();
        foreach (var kat in k)
        {
            var ust = Metin.Norm(kat.Yol.Split('/')[0]);
            if (ManavKategori.Any(ust.Contains)) continue;
            foreach (var u in kat.Urunler)
                if (aranacak.Contains(u) && Metin.PorsNorm(u.Arama) == Metin.PorsNorm(u.Ad)) eksik.Add((kat, u));
        }
        if (eksik.Count == 0) return 0;
        c.Log($"{eksik.Count} ürün için yapay zekâyla arama terimi yazılıyor (doğru resim için)...");
        int n = 0;
        try
        {
            for (int i = 0; i < eksik.Count; i += 120)
            {
                var grup = eksik.Skip(i).Take(120).ToList();
                var terim = await Yapay.AramaTerimleri(grup.Select(x => (x.kat.Yol.Replace("/", " / "), x.u.Ad)).ToList(), s, c.Log, c.T);
                for (int j = 0; j < grup.Count; j++)
                    if (terim.TryGetValue(j + 1, out var t) && Py.Strip(t).Length > 0)
                    {
                        grup[j].u.Arama = Metin.GuvenliAd(t.Replace("|", " "));
                        n++;
                    }
            }
            c.Log($"  {n} ürüne arama terimi yazıldı.\n");
        }
        catch (OperationCanceledException) when (c.T.IsCancellationRequested) { throw; }
        catch (Exception e) { c.Log($"  Arama terimleri yazılamadı ({(e.Message.Length > 120 ? e.Message[..120] : e.Message)}); kategori adıyla aranacak."); }
        return n;
    }

    public static async Task<JsonNode> Yurut(string komut, JsonObject a, Is c)
    {
        switch (komut)
        {
            case "surum":
                return new JsonObject { ["surum"] = Program.Surum };

            case "ayristir":
            {
                var metin = S(a, "metin");
                var k = Metin.ListeyiAyristir(metin);
                return new JsonObject
                {
                    ["kategoriler"] = KategoriJson(k, a["resimKok"] != null ? S(a, "resimKok") : null),
                    ["odeme"] = new JsonArray(Metin.OdemeKodlariBul(metin).Select(x => (JsonNode)x).ToArray()),
                    ["basliksiz"] = Metin.BasliksizMi(metin), ["urunSayisi"] = Say(k),
                };
            }

            case "siniflandir":
            {
                var (metin, yontem) = await Siniflandir(S(a, "metin"), Saglayici(a), c, B(a, "yapayZeka", true));
                if (yontem != "hazir") c.Log("Kategoriler hazır (listeyi kutuda görebilirsin).\n");
                return new JsonObject { ["metin"] = metin, ["yontem"] = yontem };
            }

            case "menu_oku":
            {
                var dosyalar = Klasor.MenuDosyalari(L(a, "yollar"));
                if (dosyalar.Count == 0) throw new HataMesaji("Resim (jpg/png/webp) veya PDF bulunamadı.");
                var s = Saglayici(a);
                var liste = Py.Strip(S(a, "liste"));
                if (liste.Length > 0) c.Log("Yazılı liste broşürle karşılaştırılacak.");
                c.Log($"{dosyalar.Count} menü dosyası okunuyor ({s.Ad})...");
                string metin; Dictionary<string, Arama.Kirpma> kirp = new(); List<string> farklar = new(), eksik = new();
                if (s.Ad == "ollama")
                {
                    metin = await Yapay.MenuyuOku(dosyalar, s, c.Log, c.T);
                    if (liste.Length > 0) metin = liste + "\n\n" + metin;
                }
                else
                {
                    var b = await Yapay.BrosurOku(dosyalar, liste, s, c.Log, c.T);
                    (metin, kirp, farklar) = (b.Metin, b.Kirpmalar, b.Farklar);
                    if (liste.Length > 0) eksik = Metin.ListeEksikKontrol(liste, metin);
                }
                var sayi = Say(Metin.ListeyiAyristir(metin));
                c.Log($"Menü okundu: {sayi} ürün, {kirp.Count} ürünün fotoğrafı broşürden alınacak.");
                foreach (var f in farklar) c.Log("  • " + f);
                if (eksik.Count > 0) c.Log("  ! Listede olup sonuçta bulamadığım satırlar (kontrol et, gerekirse elle ekle): " + string.Join(", ", eksik));
                return new JsonObject
                {
                    ["metin"] = metin, ["kirpmalar"] = KirpmaJson(kirp),
                    ["farklar"] = new JsonArray(farklar.Select(x => (JsonNode)x).ToArray()),
                    ["eksik"] = new JsonArray(eksik.Select(x => (JsonNode)x).ToArray()),
                    ["dosyalar"] = new JsonArray(dosyalar.Select(x => (JsonNode)x).ToArray()),
                    ["urunSayisi"] = sayi,
                };
            }

            case "indir":
            {
                var metin = S(a, "metin");
                var (yeni, yontem) = await Siniflandir(metin, Saglayici(a), c, B(a, "yapayZeka", true));
                if (yontem != "hazir")
                {
                    c.Olay("metin", new JsonObject { ["metin"] = yeni });
                    c.Log("Kategoriler hazır (listeyi kutuda görebilirsin).\n");
                }
                var k = Metin.ListeyiAyristir(yeni);
                if (k.Count == 0) throw new HataMesaji("Önce menüyü okut veya ürün listesini yapıştır.");
                var vt = await VtSecim(a, c);
                if (vt != null && vt.Dosyalar.Sum(d => d.Adet) is > 0 and var vtResim)
                {
                    int eslesen = k.Sum(x => x.Urunler.Count(u => vt.Bul(u.Ad) != null));
                    c.Log($"Seçili veritabanında {vtResim} ürün resmi var; " + (eslesen > 0 ? $"listedeki {eslesen} ürünle eşleşti.\n" : "listedeki adlarla eşleşen yok.\n"));
                }
                var cikti = S(a, "cikti");
                if (cikti.Length == 0) throw new HataMesaji("Resim ana klasörü seçilmedi.");
                // Ürün arşivi: kütüphanede başka kategoride (başka firma için) duran aynı ürünün resmi. "Var olanları yeniden indir"de kullanılmaz.
                UrunArsivi arsiv = null;
                if (B(a, "arsivden") && !B(a, "yenile"))
                {
                    arsiv = await Task.Run(() => UrunArsivi.Oku(cikti, c.T), c.T);
                    if (arsiv.Sayi > 0) c.Log($"Ürün arşivinde {arsiv.Sayi} resim var; listedeki ürünlerden arşivde olanlar internette aranmaz.\n");
                }
                async Task AramaTerimleri(HashSet<Urun> aranacak)
                {
                    if (!B(a, "yapayZeka", true) || await AramaTerimleriYaz(k, Saglayici(a), c, aranacak) == 0) return;
                    var odemeSatirlari = Py.SplitLines(yeni).Select(Py.Strip).Where(Metin.OdemeSatiriMi).ToList();
                    yeni = Metin.ListeYaz(k) + (odemeSatirlari.Count > 0 ? "\n\n" + string.Join("\n", odemeSatirlari) : "");
                    c.Olay("metin", new JsonObject { ["metin"] = yeni });
                }
                int toplam = Say(k), sira = 0, arsivden = 0;
                bool ustune = B(a, "vtUstune");
                var elle = L(a, "elle").ToHashSet();                    // bu oturumda "Dosya seç" / "Farklı resim" ile seçilenler
                var basarisiz = await Arama.HepsiniIndir(k, cikti, Math.Max(1, I(a, "adet", 1)), S(a, "ek"), c.Log,
                    (yol, u, durum, resim) =>
                    {
                        sira++;
                        if (durum == Arama.Durum.Arsiv) arsivden++;
                        c.Olay("urun", new JsonObject
                        {
                            ["yol"] = yol, ["ad"] = u.Ad, ["durum"] = durum.ToString().ToLowerInvariant(), ["resim"] = resim,
                            ["sira"] = sira, ["toplam"] = toplam,
                        });
                    },
                    B(a, "klasorArama"), B(a, "yenile"), Kirpmalar(a), c.T, Program.Surum, S(a, "yerelArsiv"),
                    Dogrulayici(a, c, Metin.YemekListesiMi(k)) is { } dg ? (kat, u, d) => dg(d, u.Ad, u.Arama, kat.Yol) : null,
                    vt, (kat, u) => ustune && !elle.Contains($"{kat.Yol}/{u.Ad}"), (kat, u) => elle.Contains($"{kat.Yol}/{u.Ad}"), arsiv, AramaTerimleri);
                return new JsonObject
                {
                    ["metin"] = yeni, ["basarisiz"] = new JsonArray(basarisiz.Select(x => (JsonNode)x).ToArray()), ["arsivden"] = arsivden,
                    ["kategoriler"] = KategoriJson(k, cikti),
                };
            }

            case "resim_yenile":
            {
                // Galeriden "Farklı resim": daha önce kullanılanlar hariç yeni resim
                var cikti = S(a, "cikti"); var yol = S(a, "yol");
                var klasor = UrunKlasoru(a, out var ad);
                var kayit = Arama.KullanilanOku(cikti);
                var anahtar = $"{yol.Replace('/', Path.DirectorySeparatorChar)}/{ad}";
                if (!kayit.TryGetValue(anahtar, out var liste)) kayit[anahtar] = liste = new();

                var sorgu = Arama.Sorgu(ad, S(a, "arama", ad), yol, S(a, "ek"), B(a, "klasorArama"));
                var yemek = S(a, "metin").Length == 0 || Metin.YemekListesiMi(Metin.ListeyiAyristir(S(a, "metin")));
                var (durum, _) = await Arama.UrunIndir(ad, sorgu, klasor, 1, c.Log, liste, true, c.T, S(a, "yerelArsiv"), yol,
                    Dogrulayici(a, c, yemek) is { } dg ? d => dg(d, ad, S(a, "arama", ad), yol) : null, yemek, await VtSecim(a, c));
                Arama.KullanilanYaz(cikti, kayit);
                return new JsonObject { ["durum"] = durum.ToString().ToLowerInvariant(), ["resim"] = Sql.ResimBul(klasor, ad) };
            }

            case "resim_ayarla":
            {
                // Galeriden "Dosya seç": kullanıcının seçtiği resim 600×600 yapılıp konur
                var klasor = UrunKlasoru(a, out var ad);
                // Eski resim ancak yenisi hazır olunca silinir (seçilen dosya açılamazsa eskisi kalır)
                var jpeg = Resim.KareJpeg(await File.ReadAllBytesAsync(S(a, "dosya"), c.T), kucukDeOlur: true)
                           ?? throw new HataMesaji("Seçilen dosya resim olarak açılamadı.");
                var hedef = Arama.ResimDegistir(klasor, ad, jpeg);
                Arama.IsaretleriKaldir(S(a, "cikti"), S(a, "yol"), ad);
                c.Log($"  ✓ {ad} (elle seçilen resim konuldu)");
                return new JsonObject { ["resim"] = hedef };
            }

            case "resim_sil":
            {
                var klasor = UrunKlasoru(a, out var ad);
                foreach (var f in Arama.MevcutResimler(klasor, ad)) File.Delete(Path.Combine(klasor, f));
                return new JsonObject { ["resim"] = null };
            }

            case "arsiv_say":
                // Resimler sayfasında "Ürün arşivindeki resimleri kullan" seçeneğinin yanında görünür
                return new JsonObject { ["sayi"] = await Task.Run(() => UrunArsivi.Oku(S(a, "cikti"), c.T).Sayi, c.T) };

            case "galeri":
            {
                var metin = S(a, "metin");
                if (Metin.BasliksizMi(metin)) metin = Metin.YerelSiniflandir(metin);
                return new JsonObject { ["kategoriler"] = KategoriJson(Metin.ListeyiAyristir(metin), S(a, "cikti")) };
            }

            case "klasor_tara":
            {
                var tr = Klasor.Tara(S(a, "yol"));
                return new JsonObject
                {
                    ["kategoriler"] = KategoriJson(tr.Kategoriler, null, tr.Gercek),
                    ["metin"] = Metin.KategorileriYaz(tr.Kategoriler), ["urunSayisi"] = Say(tr.Kategoriler),
                };
            }

            case "sql":
            case "satis":
            case "pro":
            {
                List<Kategori> k; Dictionary<string, string> gercek = null; string resimKok;
                var metin = S(a, "metin");
                if (S(a, "klasor").Length > 0)
                {
                    c.Log($"Klasör taranıyor: {S(a, "klasor")}");
                    var tr = Klasor.Tara(S(a, "klasor"));
                    if (Say(tr.Kategoriler) == 0) throw new HataMesaji("Klasörde resim bulunamadı.");
                    c.Log($"{tr.Kategoriler.Count} klasör, {Say(tr.Kategoriler)} ürün resmi bulundu.");
                    (k, gercek, resimKok) = (tr.Kategoriler, tr.Gercek, S(a, "klasor"));
                }
                else
                {
                    if (Metin.BasliksizMi(metin)) metin = Metin.YerelSiniflandir(metin);
                    k = Metin.ListeyiAyristir(metin);
                    if (k.Count == 0) throw new HataMesaji("Ürün listesi boş.");
                    resimKok = S(a, "resimKok");
                }
                var odeme = Metin.OdemeKodlariBul(metin);
                double fiyat = D(a, "fiyat", 1), kdv = D(a, "kdv", 10);
                int seviye = I(a, "seviye", 1);
                c.Log($"Firma: {S(a, "firma", "Firmasiz")}");
                // KVKK: teslim çıktısı düz yazılır; uygulamanın firma arşivindeki kopyası şifrelenir (arsiv = Firmalar\<firma>)
                var arsiv = S(a, "arsiv"); var firmalarKok = S(a, "firmalar");
                var hedefYol = S(a, "hedef");
                if (arsiv.Length > 0 && firmalarKok.Length > 0 && !string.Equals(Path.GetDirectoryName(Path.GetFullPath(arsiv).TrimEnd(Path.DirectorySeparatorChar)),
                        Path.GetFullPath(firmalarKok).TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                    throw new HataMesaji("Firma adı geçersiz: arşiv klasörü Firmalar klasörünün altında olmalı.");
                if (arsiv.Length > 0 && firmalarKok.Length > 0 && hedefYol.Length > 0 && Temizlik.AltindaMi(hedefYol, firmalarKok))
                    throw new HataMesaji("Teslim klasörü, şifreli firma arşivinin (Firmalar) içinde olamaz. Ayarlar → Teslim klasörü'nden başka bir klasör seç.");
                void Arsivle(string dosya)
                {
                    if (arsiv.Length == 0 || !File.Exists(dosya)) return;
                    Arsiv.Sakla(arsiv, dosya);
                    c.Log($"Arşiv kopyası şifrelendi (KVKK): {Path.GetFileName(arsiv)}\\{Path.GetFileName(dosya)}{Arsiv.Uzanti}");
                }
                // Kaynak arşivdeki şifreli dosyaysa (.enc) firma klasöründe geçici olarak çözülür, iş bitince silinir
                using var kaynak = Arsiv.Hazirla(komut == "pro" ? S(a, "db") : S(a, "dump"));
                if (kaynak.Cozuldu) c.Log("Şifreli arşivdeki kaynak geçici olarak çözüldü.");
                if (komut == "satis")
                {
                    var r = Satis.Olustur(kaynak.Yol, k, resimKok, hedefYol, fiyat, seviye, c.Log, gercek, c.T);
                    Arsivle(hedefYol);
                    return new JsonObject
                    {
                        ["kategori"] = r.Kategori, ["urun"] = r.Urun, ["hedef"] = S(a, "hedef"),
                        ["eksik"] = new JsonArray(r.Eksik.Select(x => (JsonNode)x).ToArray()),
                    };
                }
                if (komut == "sql")
                {
                    var elle = new Dictionary<string, Dictionary<string, string>>();
                    var sabit = new Dictionary<string, Dictionary<string, string>>();
                    if (a["sutunlar"] is JsonObject su)
                        foreach (var (tablo, v) in su)
                        {
                            if (v is not JsonObject vo) continue;
                            if (tablo == "sabitler")
                            {
                                foreach (var (t2, v2) in vo)
                                    if (v2 is JsonObject o2) sabit[t2] = o2.ToDictionary(x => x.Key, x => x.Value?.ToString() ?? "NULL");
                            }
                            else elle[tablo] = vo.ToDictionary(x => x.Key, x => x.Value?.ToString());
                        }
                    var r = Sql.SqlOlustur(kaynak.Yol, k, resimKok, hedefYol, fiyat, kdv, seviye, elle, c.Log, gercek, odeme, sabit, c.T);
                    Arsivle(hedefYol);
                    return new JsonObject
                    {
                        ["kategori"] = r.Kategori, ["urun"] = r.Urun, ["hedef"] = S(a, "hedef"),
                        ["eksik"] = new JsonArray(r.Eksik.Select(x => (JsonNode)x).ToArray()),
                    };
                }
                else
                {
                    var r = Pro.DbOlustur(kaynak.Yol, k, resimKok, hedefYol, fiyat, kdv, seviye, c.Log, gercek, odeme,
                        S(a, "kullanici"), S(a, "opsiyonlar", Pro.OpsiyonVarsayilan), B(a, "icecekOpsiyon"), B(a, "demoTemizle", true), c.T);
                    Arsivle(r.DbYolu);
                    return new JsonObject
                    {
                        ["kategori"] = r.Kategori, ["urun"] = r.Urun, ["hedef"] = r.DbYolu, ["resimKlasoru"] = r.ResimKlasoru,
                        ["eksik"] = new JsonArray(r.Eksik.Select(x => (JsonNode)x).ToArray()),
                    };
                }
            }

            case "pro_demo_temizle":
                return new JsonObject { ["yedek"] = Pro.DemoTemizleDosya(S(a, "db"), c.Log) };

            case "firma_adi":
            {
                using var pro = Arsiv.Hazirla(S(a, "pro"));
                using var sql = Arsiv.Hazirla(S(a, "sql"));
                return new JsonObject
                {
                    ["ad"] = pro.Yol?.Length > 0 && File.Exists(pro.Yol) ? Pro.FirmaAdi(pro.Yol)
                        : sql.Yol?.Length > 0 && File.Exists(sql.Yol) ? Sql.FirmaAdiBul(sql.Yol) : "",
                };
            }

            case "excel_oku":
            {
                var metin = Excel.Oku(S(a, "yol"));
                return new JsonObject { ["metin"] = metin, ["urunSayisi"] = Say(Metin.ListeyiAyristir(metin)) };
            }

            case "excel_yaz":
            {
                var metin = S(a, "metin");
                if (Metin.BasliksizMi(metin)) metin = Metin.YerelSiniflandir(metin);
                var k = Metin.ListeyiAyristir(metin);
                if (k.Count == 0) throw new HataMesaji("Ürün listesi boş.");
                var n = Excel.Yaz(k, S(a, "resimKok"), S(a, "hedef"), S(a, "firma"));
                c.Log($"Excel'e aktarıldı: {S(a, "hedef")}  ({n} ürün)");
                return new JsonObject { ["urun"] = n, ["hedef"] = S(a, "hedef") };
            }

            case "arama_sonuclari":
            {
                // Teşhis: bir aramanın sıralanmış sonuçları ve puanları
                var ad = S(a, "ad");
                var sonuc = await Arama.ResimAra(S(a, "sorgu"), 1, c.Log, null, c.T);
                return new JsonArray(sonuc.Take(15).Select(r => (JsonNode)new JsonObject
                {
                    ["puan"] = Arama.SonucPuani(r, ad), ["yemek"] = Arama.YemekPuani(r), ["alaka"] = Arama.AlakaPuani(r, ad),
                    ["baslik"] = r.GetValueOrDefault("title"), ["sayfa"] = r.GetValueOrDefault("url"), ["resim"] = r.GetValueOrDefault("image"),
                }).ToArray());
            }

            case "modeller":
                return new JsonArray((await Yapay.GeminiModelleri(S(a, "anahtar"), c.T)).Select(x => (JsonNode)x).ToArray());

            case "liste_yaz":
            {
                var k = Metin.ListeyiAyristir(S(a, "metin"));
                return new JsonObject { ["metin"] = Metin.KategorileriYaz(k) };
            }

            // ---------------------------------------------------------- müzik indirici
            case "muzik_ara":
                return await Muzik.Ara(a, c);

            case "muzik_indir":
                // Arka plan işi: her komut ayrı görevde çalıştığından diğer komutları bekletmez
                return await Muzik.IndirHepsi(a, c);

            case "muzik_iptal":
                return new JsonObject { ["durdurulan"] = Muzik.IptalEt() };

            // ---------------------------------------------------------- önceki firmadan kalanlar
            case "temizlik_tara":
            {
                KorunanlariAyarla(a);
                var liste = Temizlik.Tara(S(a, "firmalar"), S(a, "cikti"), S(a, "gecici"));
                return new JsonObject
                {
                    ["ogeler"] = new JsonArray(liste.Select(o => (JsonNode)new JsonObject
                    {
                        ["path"] = o.Yol, ["tur"] = o.Tur, ["boyut"] = o.Boyut, ["tarih"] = o.Tarih.ToString("yyyy-MM-dd HH:mm", Py.CI), ["firma"] = o.Firma,
                    }).ToArray()),
                    ["toplam"] = liste.Sum(o => o.Boyut),
                };
            }

            case "temizlik_yap":
            {
                KorunanlariAyarla(a);
                var r = Temizlik.Yap(L(a, "yollar"), S(a, "firmalar"), S(a, "cikti"), S(a, "gecici"), c.Log);
                c.Log($"Temizlik: {r.Silinen.Count} öğe {(r.CopKutusu ? "Geri Dönüşüm Kutusu'na gönderildi" : "silindi")}" +
                      (r.Hatali.Count > 0 ? $", {r.Hatali.Count} öğe silinemedi." : "."));
                return new JsonObject
                {
                    ["silinen"] = new JsonArray(r.Silinen.Select(x => (JsonNode)x).ToArray()),
                    ["hatali"] = new JsonArray(r.Hatali.Select(x => (JsonNode)x).ToArray()),
                    ["bosalan"] = r.Bosalan, ["copKutusu"] = r.CopKutusu,
                };
            }

            // ---------------------------------------------------------- ayarlar (API anahtarları şifreli; Electron ana süreci okur/yazar)
            case "ayar_oku":
            {
                var o = Depo.AyarOku();
                o["_depo"] = Depo.Etkin.Tur;
                return o;
            }

            case "ayar_yaz":
            {
                if (a["ayar"] is not JsonObject yeni) throw new HataMesaji("Ayar gönderilmedi.");
                yeni.Remove("_depo");
                var o = Depo.AyarYaz(yeni);
                o["_depo"] = Depo.Etkin.Tur;
                return o;
            }

            // ---------------------------------------------------------- yerel veritabanı (PostgreSQL)
            case "vt_baslat":
            {
                if (!B(a, "kullan", true))
                {
                    Veritabani.Kapali = true;
                    if (Depo.PgMi) await Task.Run(() => Veritabani.Durdur());
                    return Veritabani.DurumJson();
                }
                Veritabani.Kapali = false;
                return await Veritabani.Baslat(B(a, "indir", true));
            }

            case "vt_durum":
                return Veritabani.DurumJson();

            case "vt_bilgi":
            {
                var b = Veritabani.BaglantiBilgisi();
                c.Log("Veritabanı bağlantı bilgileri gösterildi (parola günlüğe yazılmadı).");
                return b;
            }

            case "db_resimleri":
            {
                // Seçili veritabanlarındaki ürün resimleri listeyle ne kadar eşleşiyor, kaçının kütüphanede zaten resmi var?
                c.Log("Veritabanındaki ürün resimleri okunuyor…");
                var vt = await VtSecim(a, c, c.Log) ?? new DbResim.Secim();
                var metin = S(a, "metin"); var cikti = S(a, "cikti");
                // Başlıksız listede kategori (dolayısıyla kütüphanedeki yeri) indirirken belli olur: cakisan = -1 (bilinmiyor)
                bool basliksiz = Metin.BasliksizMi(metin);
                var kayit = cikti.Length > 0 ? Arama.KullanilanOku(cikti) : new();
                var elle = L(a, "elle").ToHashSet();
                int eslesen = 0, cakisan = 0;
                var ornek = new JsonArray();
                foreach (var kat in Metin.ListeyiAyristir(basliksiz ? Metin.YerelSiniflandir(metin) : metin))
                    foreach (var u in kat.Urunler)
                    {
                        if (vt.Bul(u.Ad) is not { } r) continue;
                        eslesen++;
                        if (basliksiz || cikti.Length == 0 || r.Kucuk || elle.Contains($"{kat.Yol}/{u.Ad}")) continue;
                        var isaretler = kayit.GetValueOrDefault($"{kat.Yol.Replace('/', Path.DirectorySeparatorChar)}/{u.Ad}") ?? new();
                        if (isaretler.Contains(r.Isaret) || isaretler.Contains(Arama.YedekIsareti)
                            || Arama.MevcutResimler(Sql.KlasorYolu(cikti, kat.Yol), u.Ad).Count == 0) continue;
                        cakisan++;
                        if (ornek.Count < 4) ornek.Add(u.Ad);
                    }
                return new JsonObject
                {
                    ["kimlik"] = vt.Kimlik, ["eslesen"] = eslesen, ["cakisan"] = basliksiz && eslesen > 0 ? -1 : cakisan, ["ornek"] = ornek,
                    ["dosyalar"] = new JsonArray(vt.Dosyalar.Select(x => (JsonNode)new JsonObject
                    {
                        ["yol"] = x.Yol, ["bicim"] = x.Bicim, ["adet"] = x.Adet, ["dosyasiYok"] = x.DosyasiYok, ["hata"] = x.Hata,
                    }).ToArray()),
                };
            }

            case "vt_yonetici":
            {
                await Veritabani.YoneticiAyarla(S(a, "kullanici", "root"), S(a, "parola"));
                c.Log($"Veritabanı yönetici kullanıcısı ayarlandı: {S(a, "kullanici", "root")} (parola saklanmadı, günlüğe yazılmadı).");
                return new JsonObject { ["kullanici"] = S(a, "kullanici", "root") };
            }

            case "vt_yeniden":
                return await Veritabani.Yeniden();

            case "vt_yedek":
            {
                await Veritabani.Gerekirse();
                var hedef = await Veritabani.Yedek(S(a, "hedef"), c.T);
                c.Log($"Veritabanı yedeği alındı: {hedef} (şifreli API anahtarları ve şifreli günlükler içerir).");
                return new JsonObject { ["hedef"] = hedef };
            }

            // ---------------------------------------------------------- günlükler (veritabanında ya da şifreli dosyada)
            case "log_yaz":
                Gunluk.Yaz(S(a, "mesaj"), S(a, "kaynak", "arayuz"));
                return null;

            case "log_gunler":
                await Veritabani.Gerekirse();
                return new JsonObject
                {
                    ["klasor"] = Depo.PgMi ? "PostgreSQL (gunluk tablosu, mesajlar şifreli)" : Gunluk.Klasor,
                    ["gunler"] = new JsonArray(Gunluk.Gunler().Select(x => (JsonNode)x).ToArray()),
                    ["saklama"] = Gunluk.SaklamaGun,
                };

            case "log_coz":
            {
                var dosya = S(a, "dosya");
                string metin;
                if (dosya.Length > 0)
                {
                    if (!File.Exists(dosya)) throw new HataMesaji("Günlük dosyası bulunamadı: " + dosya);
                    metin = Gunluk.DosyaCoz(dosya);
                }
                else
                {
                    var gun = S(a, "gun");
                    if (!System.Text.RegularExpressions.Regex.IsMatch(gun, @"^\d{4}-\d{2}-\d{2}$")) throw new HataMesaji("Gün seçilmedi.");
                    await Veritabani.Gerekirse();
                    metin = Depo.Etkin.LogOku(gun) ?? throw new HataMesaji("Bu güne ait günlük yok: " + gun);
                    dosya = Depo.PgMi ? "PostgreSQL" : Gunluk.DosyaYolu(DateTime.ParseExact(gun, "yyyy-MM-dd", Py.CI));
                }
                var hedef = S(a, "hedef");
                if (hedef.Length > 0) await File.WriteAllTextAsync(hedef, metin, new System.Text.UTF8Encoding(true), c.T);
                return new JsonObject { ["metin"] = metin, ["hedef"] = hedef.Length > 0 ? hedef : null, ["dosya"] = dosya };
            }

            // ---------------------------------------------------------- KVKK: arşiv, saklama süresi, imha, anonim kopya
            case "kvkk_durum":
            {
                KorunanlariAyarla(a);
                int gun = Kvkk.GunSiniri(I(a, "gun", Kvkk.VarsayilanGun));
                return new JsonObject
                {
                    ["gun"] = gun, ["kayit"] = Kvkk.KayitYolu,
                    ["firmalar"] = new JsonArray(Kvkk.Durum(S(a, "firmalar"), gun, DateTime.Now).Select(d => (JsonNode)new JsonObject
                    {
                        ["klasor"] = d.Klasor, ["ad"] = d.Ad, ["imha"] = d.ImhaEdildi, ["sonIs"] = d.SonIs.ToString("yyyy-MM-dd HH:mm", Py.CI),
                        ["kalanGun"] = d.KalanGun, ["sifreli"] = d.Sifreli, ["duz"] = d.Duz,
                        ["otomatik"] = d.Uygulamanin || Kvkk.KokUygulamanin(S(a, "firmalar")),
                    }).ToArray()),
                };
            }

            case "kvkk_otomatik":
            case "kvkk_suresi_dolanlar":
            {
                // Otomatik: açılışta, yalnızca saklama süresi dolmuş (son işi süreden eski) arşivler. Elle: onay kelimesi şart.
                KorunanlariAyarla(a);
                var firmalar = S(a, "firmalar");
                if (firmalar.Length == 0 || !Directory.Exists(firmalar)) return new JsonObject { ["imha"] = new JsonArray(), ["sifrelenen"] = 0 };
                var elle = komut == "kvkk_suresi_dolanlar";
                if (elle && S(a, "onay") != Kvkk.OnayKelimesi) throw new HataMesaji("İmha onaylanmadı.");
                try { Kvkk.KokDenetle(firmalar, S(a, "cikti")); }
                catch (HataMesaji e) when (!elle) { c.Log("KVKK denetimi atlandı: " + e.Message); return new JsonObject { ["imha"] = new JsonArray(), ["sifrelenen"] = 0 }; }
                int gun = Kvkk.GunSiniri(I(a, "gun", Kvkk.VarsayilanGun));
                Kvkk.AdlariTarafsizlastir(firmalar);
                var kodlar = new JsonArray();
                // Kullanıcının seçtiği klasörde uygulamanın oluşturmadığı klasörler de olabilir (başka işlerinin yedekleri): sormadan dokunulmaz
                bool yalniz = !elle && !Kvkk.KokUygulamanin(firmalar);
                if (yalniz && Kvkk.Durum(firmalar, gun, DateTime.Now).Count(d => !d.ImhaEdildi && !d.Uygulamanin) is > 0 and var yabanci)
                    c.Log($"KVKK: Firmalar klasöründe uygulamanın oluşturmadığı {yabanci} klasör var; otomatik şifreleme ve imha bunlara dokunmadı (Temizlik bölümünden elle yapabilirsin).");
                foreach (var k in Kvkk.SuresiDolanlar(firmalar, gun, DateTime.Now, yalniz))
                {
                    try { kodlar.Add(Kvkk.FirmaImha(k, firmalar, $"{(elle ? "elle: süresi dolanlar" : "otomatik: açılış")} ({gun} gün saklama)", c.Log).FirmaKodu); }
                    catch (Exception e) when (e is not OperationCanceledException) { c.Log($"  ✗ Bir firma arşivi imha edilemedi: {(e is HataMesaji ? e.Message : e.GetType().Name)}"); }
                }
                if (kodlar.Count > 0) c.Log($"KVKK: saklama süresi ({gun} gün) dolan {kodlar.Count} firmanın kişisel verileri imha edildi.");
                int sifrelenen = Kvkk.EskiDuzleriSifrele(firmalar, c.Log, yalniz);
                if (sifrelenen > 0) c.Log($"KVKK: önceki sürümün firma klasörlerine düz yazdığı {sifrelenen} dosya şifrelendi (düz kopya için Temizlik → Çözüp kaydet).");
                return new JsonObject { ["imha"] = kodlar, ["sifrelenen"] = sifrelenen };
            }

            case "kvkk_imha":
            {
                KorunanlariAyarla(a);
                if (S(a, "onay") != Kvkk.OnayKelimesi) throw new HataMesaji("İmha onaylanmadı.");
                var r = Kvkk.FirmaImha(S(a, "klasor"), S(a, "firmalar"), "elle: firma için hemen imha", c.Log);
                return new JsonObject { ["kod"] = r.FirmaKodu, ["klasor"] = r.YeniKlasor };
            }

            case "kvkk_kayit":
                await Veritabani.Gerekirse();
                return new JsonObject { ["yol"] = Depo.Etkin.ImhaYeri, ["satirlar"] = new JsonArray(Kvkk.KayitOku().Select(x => (JsonNode)x).ToArray()) };

            case "anonim_kopya":
            {
                KorunanlariAyarla(a);
                var l = Kvkk.AnonimKopya(S(a, "klasor"), S(a, "firmalar"), c.Log);
                return new JsonObject { ["dosyalar"] = new JsonArray(l.Select(x => (JsonNode)x).ToArray()), ["klasor"] = Path.Combine(S(a, "klasor"), "anonim") };
            }

            case "arsiv_coz":
            {
                // Firmanın şifreli arşiv dosyalarını kullanıcının seçtiği klasöre düz olarak çözer
                KorunanlariAyarla(a);
                var klasor = S(a, "klasor"); var hedef = S(a, "hedef");
                if (!Temizlik.AltindaMi(klasor, S(a, "firmalar")) || !Directory.Exists(klasor)) throw new HataMesaji("Firma arşivi bulunamadı.");
                if (hedef.Length == 0) throw new HataMesaji("Hedef klasör seçilmedi.");
                if (Temizlik.AltindaMi(hedef, S(a, "firmalar"))) throw new HataMesaji("Çözülen kopya şifreli arşivin (Firmalar) içine yazılamaz.");
                var yazilan = new JsonArray();
                foreach (var f in Directory.GetFiles(klasor, "*" + Arsiv.Uzanti))
                {
                    var ad = Path.GetFileName(f)[..^Arsiv.Uzanti.Length];
                    var y = Path.Combine(hedef, ad);
                    for (int i = 2; File.Exists(y); i++) y = Path.Combine(hedef, $"{Path.GetFileNameWithoutExtension(ad)} ({i}){Path.GetExtension(ad)}");
                    Arsiv.CozDosyaya(f, y);
                    yazilan.Add(y);
                    c.Log($"  ✓ çözüldü: {y}");
                }
                if (yazilan.Count == 0) throw new HataMesaji("Bu firmanın arşivinde şifreli dosya yok.");
                return new JsonObject { ["dosyalar"] = yazilan };
            }

            // ---------------------------------------------------------- Tek Resim (bağımsız mod, TekResim.cs)
            case var tek when tek.StartsWith("tek_", StringComparison.Ordinal):
                return await TekResim.Yurut(komut, a, c);

            default:
                throw new HataMesaji($"Bilinmeyen komut: {komut}");
        }
    }
}
