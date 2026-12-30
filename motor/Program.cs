using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace UrunMotor;

/// <summary>
/// Arayüz (Electron) ile satır satır JSON konuşan motor.
///   istek : {"id":1,"komut":"ayristir","arg":{...}}
///   cevap : {"id":1,"tamam":true,"sonuc":...}  /  {"id":1,"tamam":false,"hata":"...","kod":"anahtar"}
///   olay  : {"olay":"log","id":1,"metin":"..."}  {"olay":"urun",...}  {"olay":"ilerleme",...}
/// </summary>
public static class Program
{
    public const string Surum = "4.4.0";

    static readonly object YazKilit = new();
    static TextWriter _cikis;
    static readonly ConcurrentDictionary<long, CancellationTokenSource> Isler = new();
    public static readonly JsonSerializerOptions Js = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.Never,
    };

    public static void Gonder(object o)
    {
        var s = o is JsonNode n ? n.ToJsonString(Js) : JsonSerializer.Serialize(o, Js);
        lock (YazKilit) { var w = _cikis ?? Console.Out; w.WriteLine(s); w.Flush(); }
    }

    public static async Task<int> Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        if (args.Length > 0 && args[0] == "--surum") { Console.WriteLine(Surum); return 0; }

        // Başlattığımız araçlar (pg_ctl → postgres sunucusu, yt-dlp …) motorun stdin/stdout borularını miras almasın:
        // yoksa sunucu çalıştıkça arayüz motorun kapandığını göremez.
        StdKalitimKapat();
        _cikis = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = false, NewLine = "\n" };
        var giris = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        Gonder(new { olay = "hazir", surum = Surum });
        Gunluk.Yaz($"Motor v{Surum} başladı");
        if (Veritabani.AnaSurec) _ = Task.Run(() => Temizlik.EskiGecicileriSil());
        var gorevler = new List<Task>();
        string satir;
        while ((satir = await giris.ReadLineAsync()) != null)
        {
            if (string.IsNullOrWhiteSpace(satir)) continue;
            long id, hedef = 0; string komut; JsonObject arg;
            try
            {
                var istek = JsonNode.Parse(satir) as JsonObject ?? throw new JsonException();
                id = istek["id"]?.GetValue<long>() ?? 0;
                komut = istek["komut"]?.GetValue<string>() ?? "";
                arg = istek["arg"] as JsonObject ?? new JsonObject();
                if (komut == "iptal") hedef = arg["id"]?.GetValue<long>() ?? 0;
            }
            // Beklenmeyen türde bir alan (ör. id metin) motoru düşürmesin
            catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException or ArgumentException)
            { Gonder(new { olay = "log", id = 0, metin = "Motor: bozuk istek atlandı." }); continue; }
            if (komut == "iptal")
            {
                // İş tam bu anda bitip CTS'sini kapatmış olabilir: iptal sessizce yok sayılır (motor çökmesin)
                if (Isler.TryGetValue(hedef, out var c)) IptalEt(c);
                Gonder(new { id, tamam = true, sonuc = (object)null });
                continue;
            }
            if (komut == "kapat") break;
            var cts = new CancellationTokenSource();
            Isler[id] = cts;
            gorevler.Add(Task.Run(() => Calistir(id, komut, arg, cts.Token)));
            gorevler.RemoveAll(g => g.IsCompleted);
        }
        // Giriş kapandı: arayüz kapanmıştır, işleri durdur. (Denemede MOTOR_BEKLE=1 ise bitmelerini bekle.)
        if (Environment.GetEnvironmentVariable("MOTOR_BEKLE") == "1")
            try { await Task.WhenAll(gorevler).WaitAsync(TimeSpan.FromSeconds(180)); } catch { }
        foreach (var c in Isler.Values) IptalEt(c);
        try { await Task.WhenAll(gorevler).WaitAsync(TimeSpan.FromSeconds(3)); } catch { }
        if (Veritabani.AnaSurec) Temizlik.CozulmusGunlukleriSil();
        // Günlük kuyruğu yazılır, veritabanı (bu süreç başlattıysa) durdurulur
        try { Veritabani.Durdur(); } catch { }
        return 0;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr GetStdHandle(int n);
    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetHandleInformation(IntPtr h, uint maske, uint bayrak);

    static void StdKalitimKapat()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            foreach (var n in new[] { -10, -11, -12 })   // STD_INPUT / OUTPUT / ERROR
            {
                var h = GetStdHandle(n);
                if (h != IntPtr.Zero && h != new IntPtr(-1)) SetHandleInformation(h, 1 /* HANDLE_FLAG_INHERIT */, 0);
            }
        }
        catch { }
    }

    static void IptalEt(CancellationTokenSource c)
    {
        try { c.Cancel(); }
        catch (ObjectDisposedException) { }
        catch (AggregateException) { }   // iptal geri çağrısındaki hata motoru düşürmesin
    }

    static async Task Calistir(long id, string komut, JsonObject arg, CancellationToken t)
    {
        var ctx = new Is(id, t);
        try
        {
            var sonuc = await Komutlar.Yurut(komut, arg, ctx);
            Gonder(new JsonObject { ["id"] = id, ["tamam"] = true, ["sonuc"] = sonuc });
        }
        catch (Exception) when (t.IsCancellationRequested)   // iptal sırasında ağ / dosya hatası da "durduruldu"dur
        {
            Gonder(new { id, tamam = false, hata = "İşlem durduruldu.", kod = "iptal" });
        }
        catch (Yapay.AnahtarHatasi e) { Gonder(new { id, tamam = false, hata = e.Message, kod = "anahtar" }); }
        catch (HataMesaji e) { Gunluk.Yaz($"HATA ({komut}): {e.Message}"); Gonder(new { id, tamam = false, hata = e.Message, kod = "" }); }
        catch (Exception e)
        {
            Gunluk.Yaz($"HATA ({komut}): {e}");
            var m = e is IOException or UnauthorizedAccessException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            Gonder(new { id, tamam = false, hata = m, kod = "", ayrinti = e.ToString() });
        }
        finally
        {
            if (Isler.TryRemove(id, out var c)) c.Dispose();
        }
    }
}

/// <summary>Bir isteğin bağlamı: log, olay ve iptal.</summary>
public sealed class Is
{
    public readonly long Id;
    public readonly CancellationToken T;
    public Is(long id, CancellationToken t) { Id = id; T = t; }
    public void Log(string m)
    {
        Gunluk.Yaz(m);
        Program.Gonder(new { olay = "log", id = Id, metin = m });
    }
    public void Olay(string ad, JsonObject veri)
    {
        veri["olay"] = ad;
        veri["id"] = Id;
        Program.Gonder(veri);
    }
}
