using SkiaSharp;

namespace UrunMotor;

/// <summary>600×600 JPEG üretimi, SQL için sıkıştırma, yedek görsel ve broşürden kesme.</summary>
public static class Resim
{
    public const int Boyut = 600;
    public const int MaksResim = 70 * 1024;
    public static readonly string[] Uzantilar = { ".jpg", ".jpeg", ".png", ".webp", ".gif", ".bmp" };

    static void Ciz(SKCanvas c, SKBitmap kaynak, SKRect hedef)
    {
        using var p = new SKPaint { FilterQuality = SKFilterQuality.High, IsAntialias = true };
        c.DrawBitmap(kaynak, hedef, p);
    }

    public static bool ResimMi(string yol) => Uzantilar.Contains(Path.GetExtension(yol ?? "").ToLowerInvariant());

    /// <summary>Bellekte açılacak en büyük resim: 100 milyon piksel (≈ 400 MB). Birkaç KB'lık bir dosya "50000×50000" diyebilir;
    /// büyük JPEG küçültülerek açılır, küçültülemeyen reddedilir.</summary>
    internal const long AzamiPiksel = 100_000_000;

    /// <summary>Resim çözücüsü; tanınmayan biçimde null. Yalnızca programın kullandığı biçimler (JPEG, PNG, GIF, WebP, BMP, ICO)
    /// çözücüye verilir: internetten gelen veri, hiç kullanılmayan ham fotoğraf (DNG) çözücüsü gibi karmaşık kodlara ulaşmaz.</summary>
    internal static SKCodec KodAc(byte[] veri) => BilinenBicim(veri) ? SKCodec.Create(new MemoryStream(veri)) : null;

    internal static bool BilinenBicim(ReadOnlySpan<byte> v)
    {
        ReadOnlySpan<byte> jpeg = [0xFF, 0xD8, 0xFF], png = [0x89, 0x50, 0x4E, 0x47], ico = [0, 0, 1, 0];
        return v.StartsWith(jpeg) || v.StartsWith(png) || v.StartsWith("GIF8"u8) || v.StartsWith("BM"u8) || v.StartsWith(ico)
            || (v.Length >= 12 && v.StartsWith("RIFF"u8) && v[8..].StartsWith("WEBP"u8));
    }

    public static SKBitmap Coz(byte[] veri)
    {
        try
        {
            using var kod = KodAc(veri);
            if (kod == null) return null;
            int en = kod.Info.Width, boy = kod.Info.Height;
            foreach (var olcek in new[] { 0.5f, 0.25f, 0.125f })
            {
                if ((long)en * boy <= AzamiPiksel) break;
                var k = kod.GetScaledDimensions(olcek);
                (en, boy) = (k.Width, k.Height);
            }
            if ((long)en * boy > AzamiPiksel) return null;
            var bilgi = new SKImageInfo(en, boy, SKColorType.Rgba8888, SKAlphaType.Premul);
            var bmp = new SKBitmap(bilgi);
            var sonuc = kod.GetPixels(bilgi, bmp.GetPixels());
            if (sonuc != SKCodecResult.Success && sonuc != SKCodecResult.IncompleteInput) { bmp.Dispose(); return null; }
            // EXIF yönü (telefon fotoğrafları)
            return Dondur(bmp, kod.EncodedOrigin);
        }
        catch { return null; }
    }

    /// <summary>Resmin eni ve boyu; pikseller çözülmez, yalnızca başlık okunur. Resim değilse null.</summary>
    public static (int en, int boy)? Boyutlar(byte[] veri)
    {
        try
        {
            using var kod = KodAc(veri);
            if (kod == null) return null;
            return (kod.Info.Width, kod.Info.Height);
        }
        catch { return null; }
    }

    static SKBitmap Dondur(SKBitmap bmp, SKEncodedOrigin yon)
    {
        if (yon == SKEncodedOrigin.TopLeft || yon == SKEncodedOrigin.Default) return bmp;
        bool yanlama = yon is SKEncodedOrigin.LeftTop or SKEncodedOrigin.RightTop or SKEncodedOrigin.RightBottom or SKEncodedOrigin.LeftBottom;
        var yeni = new SKBitmap(yanlama ? bmp.Height : bmp.Width, yanlama ? bmp.Width : bmp.Height);
        using (var c = new SKCanvas(yeni))
        {
            switch (yon)
            {
                case SKEncodedOrigin.BottomRight: c.RotateDegrees(180, bmp.Width / 2f, bmp.Height / 2f); break;
                case SKEncodedOrigin.RightTop: c.Translate(yeni.Width, 0); c.RotateDegrees(90); break;
                case SKEncodedOrigin.LeftBottom: c.Translate(0, yeni.Height); c.RotateDegrees(270); break;
                case SKEncodedOrigin.TopRight: c.Scale(-1, 1, bmp.Width / 2f, 0); break;
                case SKEncodedOrigin.BottomLeft: c.Scale(1, -1, 0, bmp.Height / 2f); break;
                case SKEncodedOrigin.LeftTop: c.Translate(yeni.Width, 0); c.RotateDegrees(90); c.Scale(1, -1, 0, bmp.Height / 2f); break;
                case SKEncodedOrigin.RightBottom: c.Translate(0, yeni.Height); c.RotateDegrees(270); c.Scale(1, -1, 0, bmp.Height / 2f); break;
            }
            c.DrawBitmap(bmp, 0, 0);
        }
        bmp.Dispose();
        return yeni;
    }

    /// <summary>Resmi oran korunarak 600×600 beyaz zemine ortalar (büyütme dahil).</summary>
    public static SKBitmap Kare(SKBitmap img, bool buyut = true)
    {
        double oran = Math.Min((double)Boyut / img.Width, (double)Boyut / img.Height);
        if (!buyut) oran = Math.Min(oran, 1.0);
        int w = Math.Max(1, (int)Math.Round(img.Width * oran, MidpointRounding.ToEven));
        int h = Math.Max(1, (int)Math.Round(img.Height * oran, MidpointRounding.ToEven));
        var tuval = new SKBitmap(Boyut, Boyut, SKColorType.Rgba8888, SKAlphaType.Premul);
        using var c = new SKCanvas(tuval);
        c.Clear(SKColors.White);
        Ciz(c, img, SKRect.Create((Boyut - w) / 2, (Boyut - h) / 2, w, h));
        return tuval;
    }

    /// <summary>
    /// <see cref="Kare"/> dikdörtgen resmi beyaz şeritlerle kareye tamamlar. Resim başka bir orana sığdırılırken (Satış
    /// butonu 217×123) şeritler atılmazsa gereksiz küçülür. Yalnızca bir eksende karşılıklı beyaz şerit varken (resim
    /// öteki eksende kenara dayanıyorken) asıl resmin alanı döner; beyaz zeminli ürün fotoğrafına dokunulmaz.
    /// </summary>
    public static SKRectI SeritsizAlan(SKBitmap img)
    {
        var p = img.Pixels;
        int en = img.Width, boy = img.Height;
        bool Beyaz(int x, int y) { var c = p[y * en + x]; return c.Red >= 245 && c.Green >= 245 && c.Blue >= 245; }
        bool SatirBeyaz(int y) { for (int x = 0; x < en; x++) if (!Beyaz(x, y)) return false; return true; }
        bool SutunBeyaz(int x) { for (int y = 0; y < boy; y++) if (!Beyaz(x, y)) return false; return true; }
        int dikey = 0, yatay = 0;
        while (dikey < boy * 2 / 5 && SatirBeyaz(dikey) && SatirBeyaz(boy - 1 - dikey)) dikey++;
        while (yatay < en * 2 / 5 && SutunBeyaz(yatay) && SutunBeyaz(en - 1 - yatay)) yatay++;
        if (dikey >= 8 && yatay <= 2) return new SKRectI(0, dikey, en, boy - dikey);
        if (yatay >= 8 && dikey <= 2) return new SKRectI(yatay, 0, en - yatay, boy);
        return new SKRectI(0, 0, en, boy);
    }

    public static byte[] Jpeg(SKBitmap bmp, int kalite)
    {
        using var img = SKImage.FromBitmap(bmp);
        using var d = img.Encode(SKEncodedImageFormat.Jpeg, kalite);
        return d.ToArray();
    }

    /// <summary>600×600 JPEG baytları; resim açılamıyorsa ya da (<paramref name="kucukDeOlur"/> değilse) 200 px'ten küçükse null.</summary>
    public static byte[] KareJpeg(byte[] veri, bool kucukDeOlur = false)
    {
        using var img = Coz(veri);
        if (img == null || (!kucukDeOlur && (img.Width < 200 || img.Height < 200))) return null;
        using var kare = Kare(img);
        return Jpeg(kare, 90);
    }

    /// <summary>kare_jpeg_kaydet: 200 px altını reddeder.</summary>
    public static bool KareJpegKaydet(byte[] veri, string hedef, bool kucukDeOlur = false)
    {
        if (KareJpeg(veri, kucukDeOlur) is not { } jpeg) return false;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(hedef)));
        File.WriteAllBytes(hedef, jpeg);
        return true;
    }

    /// <summary>SQL için: 600×600, 70 KB altına sıkıştırılmış JPEG → "0x..." ya da "NULL"</summary>
    public static string ResimHex(string yol)
    {
        if (string.IsNullOrEmpty(yol) || !File.Exists(yol)) return "NULL";
        using var img = Coz(File.ReadAllBytes(yol));
        if (img == null) return "NULL";
        using var kare = img.Width == Boyut && img.Height == Boyut ? img.Copy() : Kare(img, buyut: false);
        byte[] b = null;
        foreach (var q in new[] { 85, 78, 70, 62, 55, 48, 40, 32, 25, 18, 12 })
        {
            b = Jpeg(kare, q);
            if (b.Length <= MaksResim) break;
        }
        return "0x" + Convert.ToHexString(b);
    }

    /// <summary>Küçük önizleme (galeri / Excel) — PNG ya da JPEG baytları.</summary>
    public static byte[] Kucuk(string yol, int boy, bool png = false)
    {
        using var img = Coz(File.ReadAllBytes(yol));
        if (img == null) return null;
        double oran = Math.Min(1.0, Math.Min((double)boy / img.Width, (double)boy / img.Height));
        int w = Math.Max(1, (int)Math.Round(img.Width * oran)), h = Math.Max(1, (int)Math.Round(img.Height * oran));
        using var k = new SKBitmap(w, h);
        using (var c = new SKCanvas(k))
        {
            c.Clear(SKColors.White);
            Ciz(c, img, SKRect.Create(0, 0, w, h));
        }
        using var im = SKImage.FromBitmap(k);
        using var d = im.Encode(png ? SKEncodedImageFormat.Png : SKEncodedImageFormat.Jpeg, 82);
        return d.ToArray();
    }

    // ------------------------------------------------------------------ yedek görsel
    static readonly (SKColor zemin, SKColor ana)[] Paletler =
    {
        (new SKColor(232, 245, 233), new SKColor(46, 125, 50)), (new SKColor(255, 243, 224), new SKColor(230, 81, 0)),
        (new SKColor(227, 242, 253), new SKColor(21, 101, 192)), (new SKColor(252, 228, 236), new SKColor(173, 20, 87)),
        (new SKColor(243, 229, 245), new SKColor(106, 27, 154)), (new SKColor(255, 248, 225), new SKColor(191, 144, 0)),
    };

    /// <summary>Resim, <see cref="YedekGorsel"/>'in çizdiği adı yazılı kart mı? (Köşeler zemin, çerçeve ve daire ana renk, içi beyaz.)</summary>
    public static bool YedekKartMi(byte[] veri)
    {
        using var b = Coz(veri);
        if (b == null || b.Width != Boyut || b.Height != Boyut) return false;
        static bool Yakin(SKColor x, SKColor y, int pay) => Math.Abs(x.Red - y.Red) <= pay && Math.Abs(x.Green - y.Green) <= pay && Math.Abs(x.Blue - y.Blue) <= pay;
        bool Hepsi(SKColor renk, int pay, params (int x, int y)[] n) => n.All(p => Yakin(b.GetPixel(p.x, p.y), renk, pay));
        return Hepsi(SKColors.White, 12, (60, 300), (540, 300))
            && Paletler.Any(p => Hepsi(p.zemin, 12, (4, 4), (595, 4), (4, 595), (595, 595)) && Hepsi(p.ana, 24, (240, 170), (360, 170)) && Hepsi(p.ana, 60, (34, 300), (565, 300)));
    }

    static SKTypeface Yazi(bool kalin)
    {
        foreach (var aile in new[] { "Arial", "Segoe UI", "DejaVu Sans", "Liberation Sans" })
        {
            var t = SKTypeface.FromFamilyName(aile, kalin ? SKFontStyle.Bold : SKFontStyle.Normal);
            if (t != null && t.FamilyName.Equals(aile, StringComparison.OrdinalIgnoreCase)) return t;
        }
        return SKTypeface.FromFamilyName(null, kalin ? SKFontStyle.Bold : SKFontStyle.Normal) ?? SKTypeface.Default;
    }

    /// <summary>Python textwrap.wrap(metin, genislik) (uzun kelimeler bölünür).</summary>
    public static List<string> Sar(string metin, int genislik)
    {
        var satirlar = new List<string>();
        var cur = "";
        foreach (var k0 in Py.SplitWs(metin))
        {
            var k = k0;
            while (k.Length > 0)
            {
                if (cur.Length == 0)
                {
                    if (k.Length <= genislik) { cur = k; k = ""; }
                    else { satirlar.Add(k.Substring(0, genislik)); k = k.Substring(genislik); }
                }
                else if (cur.Length + 1 + k.Length <= genislik) { cur += " " + k; k = ""; }
                else { satirlar.Add(cur); cur = ""; }
            }
        }
        if (cur.Length > 0) satirlar.Add(cur);
        return satirlar;
    }

    /// <summary>Resmi bulunamayan ürün için 600×600, adı yazılı sade kart.</summary>
    public static void YedekGorsel(string ad, string altBaslik, string hedef)
    {
        int toplam = 0;
        foreach (var r in (altBaslik ?? "").EnumerateRunes()) toplam += r.Value;
        var (zemin, ana) = Paletler[toplam % Paletler.Length];
        using var bmp = new SKBitmap(Boyut, Boyut);
        using (var c = new SKCanvas(bmp))
        {
            c.Clear(zemin);
            using var dolgu = new SKPaint { Color = SKColors.White, IsAntialias = true, Style = SKPaintStyle.Fill };
            using var cizgi = new SKPaint { Color = ana, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 8 };
            var kutu = new SKRect(34, 34, 566, 566);
            c.DrawRoundRect(kutu, 40, 40, dolgu);
            c.DrawRoundRect(kutu, 40, 40, cizgi);
            using var daire = new SKPaint { Color = ana, IsAntialias = true };
            c.DrawCircle(300, 170, 80, daire);

            var kalin = Yazi(true);
            var ince = Yazi(false);
            var harf = ad.Length == 0 ? "?" : ad.StartsWith("i", StringComparison.Ordinal) ? "İ" : Py.Upper(ad.Substring(0, char.IsSurrogate(ad[0]) && ad.Length > 1 ? 2 : 1));
            SKPaint Kalem(SKTypeface tf, float boy, SKColor renk) =>
                new SKPaint { Typeface = tf, TextSize = boy, Color = renk, IsAntialias = true, SubpixelText = true };
            using (var p = Kalem(kalin, 100, SKColors.White))
            {
                var w = p.MeasureText(harf);
                c.DrawText(harf, 300 - w / 2, 105 + p.FontMetrics.CapHeight + 8, p);
            }
            var satirlar = Sar(ad, 16).Take(3).ToList();
            if (satirlar.Count == 0) satirlar.Add(ad);
            int boyut = 64;
            using (var p = Kalem(kalin, boyut, new SKColor(33, 33, 33)))
            {
                while (boyut > 26 && satirlar.Max(x => p.MeasureText(x)) > 480) { boyut -= 4; p.TextSize = boyut; }
                int y = 380 - satirlar.Count * (boyut + 12) / 2;
                foreach (var x in satirlar)
                {
                    var w = p.MeasureText(x);
                    c.DrawText(x, 300 - w / 2, y + boyut * 0.8f, p);
                    y += boyut + 12;
                }
            }
            using (var p = Kalem(ince, 30, ana))
            {
                var w = p.MeasureText(altBaslik ?? "");
                c.DrawText(altBaslik ?? "", 300 - w / 2, 505 + 26, p);
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(hedef)));
        File.WriteAllBytes(hedef, Jpeg(bmp, 88));
    }

    // ------------------------------------------------------------------ broşürden kesme
    /// <summary>Broşürdeki ürün fotoğrafını (0-1000 normalize kutu [ymin,xmin,ymax,xmax]) keser.</summary>
    public static bool BrosurdenKes(string dosya, double[] kutu, string hedef)
    {
        if (dosya.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) return false;
        using var img = Coz(File.ReadAllBytes(dosya));
        if (img == null) return false;
        double W = img.Width, H = img.Height;
        double y0 = kutu[0], x0 = kutu[1], y1 = kutu[2], x1 = kutu[3];
        if (y0 > y1) (y0, y1) = (y1, y0);
        if (x0 > x1) (x0, x1) = (x1, x0);
        double px = (x1 - x0) * 0.03, py = (y1 - y0) * 0.03;
        double sol = Math.Max(0, (x0 - px) / 1000 * W), ust = Math.Max(0, (y0 - py) / 1000 * H);
        double sag = Math.Min(W, (x1 + px) / 1000 * W), alt = Math.Min(H, (y1 + py) / 1000 * H);
        if (sag - sol < 40 || alt - ust < 40) return false;
        var alan = new SKRectI((int)sol, (int)ust, (int)sag, (int)alt);
        using var parca = new SKBitmap(alan.Width, alan.Height);
        if (!img.ExtractSubset(parca, alan)) return false;
        using var kopya = parca.Copy();
        using var kare = Kare(kopya);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(hedef)));
        File.WriteAllBytes(hedef, Jpeg(kare, 90));
        return true;
    }

    /// <summary>PDF'lerin sayfalarını JPEG'e çevirir (PDF okuyamayan Groq / Mistral / Ollama için); resimler aynen kalır.
    /// <paramref name="maksSayfa"/> TÜM PDF'lerin toplam sayfa sınırıdır.</summary>
    public static List<string> PdfleriAc(IEnumerable<string> dosyalar, int maksSayfa = 6, Action<string> log = null)
    {
        var liste = dosyalar.ToList();
        var sonuc = new List<string>();
        if (!liste.Any(d => d.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))) return liste;
        EskiPdfKlasorleriniSil();
        int toplam = 0;
        foreach (var d in liste)
        {
            if (!d.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)) { sonuc.Add(d); continue; }
            if (toplam >= maksSayfa) continue;
            var klasor = Path.Combine(Path.GetTempPath(), "menu_pdf_" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(klasor);
            int n = 0;
            try
            {
#pragma warning disable CA1416
                foreach (var sayfa in PDFtoImage.Conversion.ToImages(File.ReadAllBytes(d), options: new PDFtoImage.RenderOptions(Dpi: 150)))
#pragma warning restore CA1416
                {
                    using (sayfa)
                    {
                        if (toplam >= maksSayfa)
                        {
                            log?.Invoke($"   Uyarı: PDF çok uzun, yalnızca ilk {maksSayfa} sayfa okunacak; kalanını ayrı PDF olarak okut.");
                            break;
                        }
                        var yol = Path.Combine(klasor, $"sayfa{++n}.jpg");
                        File.WriteAllBytes(yol, Jpeg(sayfa, 88));
                        sonuc.Add(yol);
                        toplam++;
                    }
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                throw new HataMesaji($"PDF açılamadı ({Path.GetFileName(d)}): {e.Message}");
            }
            if (n == 0) throw new HataMesaji($"PDF'de sayfa yok: {Path.GetFileName(d)}");
        }
        return sonuc;
    }

    /// <summary>%TEMP%\menu_pdf_* klasörlerinden 1 günden eski olanları siler.</summary>
    internal static int EskiPdfKlasorleriniSil(TimeSpan? yas = null)
    {
        int silinen = 0;
        var sinir = DateTime.UtcNow - (yas ?? TimeSpan.FromDays(1));
        try
        {
            foreach (var k in Directory.GetDirectories(Path.GetTempPath(), "menu_pdf_*"))
                try
                {
                    if (Directory.GetLastWriteTimeUtc(k) < sinir) { Directory.Delete(k, true); silinen++; }
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return silinen;
    }

    /// <summary>Yapay zekâya gönderilecek dosya: resimler küçültülüp JPEG, PDF olduğu gibi.</summary>
    public static (string mime, string b64) DosyaHazirla(string yol, int maks = 1600)
    {
        if (yol.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
            return ("application/pdf", Convert.ToBase64String(File.ReadAllBytes(yol)));
        using var img = Coz(File.ReadAllBytes(yol)) ?? throw new Exception("Resim açılamadı: " + Path.GetFileName(yol));
        double oran = Math.Min(1.0, Math.Min((double)maks / img.Width, (double)maks / img.Height));
        int w = Math.Max(1, (int)(img.Width * oran)), h = Math.Max(1, (int)(img.Height * oran));
        using var k = new SKBitmap(w, h);
        using (var c = new SKCanvas(k))
        {
            c.Clear(SKColors.White);
            Ciz(c, img, SKRect.Create(0, 0, w, h));
        }
        return ("image/jpeg", Convert.ToBase64String(Jpeg(k, 88)));
    }

    /// <summary>
    /// Boyut sınırı olan sağlayıcılar (NVIDIA: istek içindeki base64 resim ≈180 000 karakter) için: resim önce
    /// <paramref name="maks"/> px'e küçültülür, base64 sınırı aşarsa kalite, sonra boyut düşürülerek sığdırılır.
    /// </summary>
    public static string SinirliJpegB64(string yol, int maks, int sinirB64)
    {
        using var img = Coz(File.ReadAllBytes(yol)) ?? throw new Exception("Resim açılamadı: " + Path.GetFileName(yol));
        return SinirliJpegB64(img, maks, sinirB64);
    }

    public static string SinirliJpegB64(SKBitmap img, int maks, int sinirB64)
    {
        string son = null;
        for (int boy = maks; boy >= 256; boy = boy * 3 / 4)
        {
            double oran = Math.Min(1.0, Math.Min((double)boy / img.Width, (double)boy / img.Height));
            int w = Math.Max(1, (int)(img.Width * oran)), h = Math.Max(1, (int)(img.Height * oran));
            using var k = new SKBitmap(w, h);
            using (var c = new SKCanvas(k))
            {
                c.Clear(SKColors.White);
                Ciz(c, img, SKRect.Create(0, 0, w, h));
            }
            foreach (var q in new[] { 85, 72, 60 })
            {
                son = Convert.ToBase64String(Jpeg(k, q));
                if (son.Length <= sinirB64) return son;
            }
        }
        if (son != null && son.Length <= sinirB64) return son;
        throw new HataMesaji("Resim, yapay zekâ servisinin boyut sınırına sığdırılamadı.");
    }

    /// <summary>
    /// Aday resimleri numaralı tek bir kolaja dizer (soldan sağa, yukarıdan aşağı 1, 2, …). Bir istekte yalnızca
    /// tek resim alan modeller (NVIDIA Llama 3.2 Vision) için resim kontrolünde kullanılır.
    /// </summary>
    public static SKBitmap Kolaj(IList<string> dosyalar, int kare = 320)
    {
        int n = Math.Max(1, dosyalar.Count);
        int sutun = n <= 2 ? n : n <= 4 ? 2 : 3;
        int satir = (n + sutun - 1) / sutun;
        const int bosluk = 8;
        var bmp = new SKBitmap(sutun * (kare + bosluk) + bosluk, satir * (kare + bosluk) + bosluk);
        using var c = new SKCanvas(bmp);
        c.Clear(new SKColor(60, 60, 60));
        using var zemin = new SKPaint { Color = SKColors.White };
        using var etiketZemin = new SKPaint { Color = new SKColor(200, 0, 0), IsAntialias = true };
        using var yazi = new SKPaint { Typeface = Yazi(true), TextSize = 44, Color = SKColors.White, IsAntialias = true };
        for (int i = 0; i < dosyalar.Count; i++)
        {
            float x = bosluk + (i % sutun) * (kare + bosluk), y = bosluk + (i / sutun) * (kare + bosluk);
            c.DrawRect(SKRect.Create(x, y, kare, kare), zemin);
            SKBitmap img = null;
            try { img = Coz(File.ReadAllBytes(dosyalar[i])); } catch { }
            if (img != null)
                using (img)
                {
                    double oran = Math.Min((double)kare / img.Width, (double)kare / img.Height);
                    float w = (float)(img.Width * oran), h = (float)(img.Height * oran);
                    Ciz(c, img, SKRect.Create(x + (kare - w) / 2, y + (kare - h) / 2, w, h));
                }
            var no = (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            c.DrawRoundRect(SKRect.Create(x + 6, y + 6, 30 + 26 * no.Length, 56), 10, 10, etiketZemin);
            c.DrawText(no, x + 21, y + 50, yazi);
        }
        return bmp;
    }
}
