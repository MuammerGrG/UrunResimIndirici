# Ürün Resim İndirici

Müşterinin menüsünden (fotoğraf, broşür, PDF, yazılı liste ya da Excel) kategorili ürün listesi çıkarır,
her ürün için **600×600 JPEG** resim bulur ve POS programının veritabanını (kategoriler, ürünler,
porsiyonlar, resimler, ödeme tipleri) doğru Türkçe karakterlerle doldurur.

## İndir ve kur
**[Releases](../../releases/latest)** → `UrunResimIndirici-Kurulum-x.y.z.exe` dosyasını indir ve çalıştır.
Kurulum yönetici izni istemez; masaüstüne ve Başlat menüsüne kısayol koyar.

> Windows "bilinmeyen yayımcı" uyarısı verirse **Ek bilgi → Yine de çalıştır**.

Eski (3.x) sürümden geçiyorsan programdaki **Güncelle** butonu kurulumu kendisi indirir.
Yeni sürüm ilk açılışta eski ayarları (API anahtarı, SQL dosyası, resim klasörü) otomatik bulur;
bulamazsa **Ayarlar → Eski sürümün ayarlarını içe aktar** ile `ayarlar.json` dosyasını göster.

## Kullanım
1. **Kaynak** — menü resimlerini sürükle ya da yazılı listeyi yapıştır. İkisi birden varsa broşürdeki
   ürün fotoğrafları kesilir, fiyatlar yazılı listeden alınır. Altıdan çok sayfalı menü bölüm bölüm okunup
   birleştirilir. Excel ve hazır resim klasörü/zip de olur.
2. **Ürün listesi** — sağda kategoriler, fiyatlar ve porsiyonlar (Az / Tam / 1,5 / Duble…) canlı görünür;
   soldaki metinden düzelt.
3. **Resimler** — tek tuşla indirir. Beğenmediğin resimde **Farklı resim** ya da **Dosya seç**;
   dosyayı karta sürükleyip bırakmak da olur; elle seçtiğin resmi toplu indirme değiştirmez.
   Ürünün resmi başka bir firma ya da kategori için daha önce indirildiyse internette aranmadan **ürün arşivinden**
   kullanılır (**Ürün arşivindeki resimleri kullan**). Arşiv, ortak resim kütüphanesidir ve indirdikçe büyür. Aynı adlı
   başka ürünler karışmasın diye kategoriye de bakılır: "Karışık", Tostlar'da tost, Pizzalar'da pizzadır.
   Çıktı için seçtiğin SQL yedeği, Satış yedeği ya da Pro veritabanında ürünün resmi varsa internette aramadan o
   kullanılır (**Veritabanındaki resimleri kullan**);
   başka bir yedekten almak için **Veritabanından resim al…**. Yalnızca ürün tabloları okunur. Pro resimleri
   ayrı tuttuğu için `product-images` klasörü `.db` dosyasının yanında olmalı.
4. **POS çıktısı** — `.sql` yedeği ya da Pro veritabanı düz olarak `Teslim\<firma>` klasörüne yazılır;
   uygulamanın `Firmalar\<firma>` arşivindeki kopyası şifrelenir (aşağıdaki KVKK bölümü). Yedek mysqldump,
   HeidiSQL ya da phpMyAdmin'den olabilir.

### Araçlar
- **Tek Resim** — listeden, firmadan ve POS çıktısından bağımsız: bir ürün adı ya da kelime yaz, tek
  resim al. Kaynak **Ürün resmi (web)** (DuckDuckGo / Bing, lisansı bilinmez) ya da **Stok resim
  (ücretsiz)**: Openverse ve Wikimedia Commons anahtarsız; Pexels / Pixabay yalnızca Ayarlar'a kendi
  ücretsiz anahtarını girersen. Her adayda kaynak, lisans ve yazar yazar; stok resim kaydedilirken yanına
  `<ad>_atif.txt` atıf dosyası yazılır (ya da **Atıfı kopyala**). Resim indirildiği boyutta kaydedilir
  (JPG / PNG aynen, WebP vb. PNG'ye çevrilir); istersen **Boyutlandır** ile 600×600 kare. **Kaydet…**,
  **Panoya kopyala** ve **Kütüphaneye ekle** (seçilen kategoriye .jpg). Kendi resmini sürükleyip ya da
  Ctrl+V ile yapıştırıp da kaydedebilirsin.
- **Müzik İndirici** — YouTube'dan MP3 (128 / 192 / 320 kbps): tek parça ya da bağlantı, sanatçının en
  iyileri, YouTube listesi, Spotify listesi / albümü (herkese açık sayfadan, anahtarsız) ve ülkeye göre
  YouTube Top 50. Canlı, remix, cover gibi sürümler atlanır; her sanatçıya ayrı klasör, var olan şarkılar
  tekrar inmez. İlk kullanımda ücretsiz yt-dlp, ffmpeg ve YouTube'un artık gerektirdiği Deno bir kez indirilir.
- **Temizlik** — önceki firmadan kalan çıktı / arşiv dosyalarını ve geçici menü klasörlerini listeler, seçilenleri
  Geri Dönüşüm Kutusu'na gönderir. Resim kütüphanesine, seçili kaynak yedeklere, Pro yedeklerine ve POS
  programının canlı veritabanına (-wal / -shm dahil) dokunmaz.
  **Yeni firma** oturumu (liste, ürünler, firma adı, seçili dosyalar) sıfırlar.
- **Günlükler** — yerel veritabanında şifreli tutulur (mesajlar AES-GCM); veritabanı yoksa kurulum klasöründeki
  `log\` altında (yazılamazsa `%LOCALAPPDATA%\UrunResimIndirici\log`) gün gün, bu bilgisayara özel anahtarla
  şifrelenmiş dosyalarda. Dükkân adları
  geçebildiği için **15 gün** saklanır (KVKK), API anahtarları yazılmaz; düz metin log tutulmaz.
  **Ayarlar → Logları aç/çöz** ile okunur.

### Yerel veritabanı (PostgreSQL)
Ayarlar, API anahtarları, günlükler ve imha kaydı her bilgisayarda yerel bir PostgreSQL'de tutulur; kullanıcı bir şey
kurmaz. İlk açılışta EnterpriseDB'nin resmi taşınabilir Windows zip'i (PostgreSQL 17) bir kez indirilir, koddaki
SHA-256 ile doğrulanır ve `%LOCALAPPDATA%\UrunResimIndirici\pgsql` altına açılır; veri `pgveri` klasöründedir
(scram-sha-256, rastgele parola Windows hesabına bağlı DPAPI ile saklanır). Sunucu yalnızca `127.0.0.1`'de çalışır,
program kapanınca durur.
- API anahtarları her zaman şifreli saklanır (uygulama anahtarı DPAPI ile korunur, AES-GCM); ne veritabanında ne
  `ayarlar.json`'da düz durur. Eski sürümün düz yazdığı anahtarlar ilk açılışta şifrelenip dosyada boşaltılır.
- İmha kaydı yalnızca eklenebilir (veritabanında değiştirme / silme tetikleyiciyle reddedilir).
- Veritabanı indirilemez ya da başlatılamazsa program uyarı verip dosya modunda çalışır (şifreli ayar dosyası, şifreli
  günlük dosyaları, `imha_kaydi.txt`); veritabanı açılınca bekleyen dosya verisi oraya taşınır.
- **Ayarlar → Veritabanı**: durum, **Yeniden başlat**, **Yedek al** (pg_dump; yedek şifreli anahtar ve günlükleri içerir).
  Ürün resimleri, firma arşivi (`Firmalar\`) ve teslim dosyaları (`Teslim\`) dosya olarak kalır.

### KVKK (kişisel veriler)
- Firma arşivindeki müşteri veritabanı / SQL kopyaları AES-GCM ile şifrelenir; her firmanın rastgele
  anahtarı Windows hesabına bağlı (DPAPI) korunur. Uygulama gerektiğinde geçici olarak çözer.
- Saklama süresi (varsayılan 15 gün, en fazla 180) dolunca açılışta kişisel veriler geri dönüşsüz
  imha edilir: müşteri kayıtları, sipariş geçmişi, personel ve dükkân bilgileri silinir; kategoriler,
  ürünler, fiyatlar, porsiyonlar, opsiyonlar, resimler, hızlı satış butonları ve ödeme yöntemi tanımları
  (Nakit, Kredi Kartı, yemek kartları — işletme ayarıdır, kişisel veri değildir) kalır. Şifreli asılların
  anahtarı yok edilir, klasör `firma-xxxxxxxx` adını alır. **Temizlik** panelinden elle de yapılabilir.
  Kendiliğinden imha yalnızca programın oluşturduğu firma klasörlerinde çalışır; arşiv klasörüne sonradan konmuş
  başka klasörler listede "elle" görünür ve ancak sen istersen imha edilir.
- Her imha, kişisel veri içermeyen yalnızca-ekleme imha kaydına yazılır (Temizlik → İmha kaydı).
- **Anonim kopya oluştur**: kişisel sütunlar maskelenmiş (Müşteri 1, 05xx xxx xx xx, "-", Örnek Firma) kopya.
- Teslim klasörüne ve POS programının canlı veritabanına hiçbir zaman dokunulmaz.

Menü resmi okumak için ücretsiz bir Gemini anahtarı gerekir
([aistudio.google.com/apikey](https://aistudio.google.com/apikey), kart istemez).
Yedekler (isteğe bağlı, sırayla denenir): Gemini Flash → Gemma (aynı anahtar) → Groq → NVIDIA → Mistral.
NVIDIA için [build.nvidia.com](https://build.nvidia.com)'dan ücretsiz `nvapi-…` anahtarı (dakikada ~40 istek). Yazılı liste,
Excel ve resim indirme anahtarsız çalışır. İnternetsiz okumak istersen Ollama seçilebilir.

## Güncelleme
Program açılışta yeni sürümü kendisi indirir; hazır olunca üstte **Yeniden başlat ve kur** çıkar.
Ayarlar, resim kütüphanesi ve firma dosyaları korunur.

## Geliştirme
| Klasör | İçerik |
|---|---|
| `motor/` | C# (.NET 10) motor: liste ayrıştırma, resim arama/indirme, SQL ve SQLite yazıcı, Excel |
| `motor.tests/` | Motorun testleri (eski Python sürümünün çıktılarıyla birebir karşılaştırma) |
| `arayuz/` | Electron arayüz; motorla satır satır JSON konuşur |

Yeni sürüm: `arayuz/package.json` içindeki `version` değerini artırıp `main` dalına gönder.
GitHub Actions testleri çalıştırır, kurulum dosyasını derler, yayındaki sürümün üstüne güncellemeyi dener ve
**Releases**'e ekler (~15 dk). Bilinen güvenlik açığı olan bir paket varsa yayın durur.
