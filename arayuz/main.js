// Ürün Resim İndirici — Electron ana süreç
// Arayüz (src/) ↔ preload ↔ burası ↔ Motor.exe (C#, satır satır JSON)
const { app, BrowserWindow, ipcMain, dialog, shell, protocol, nativeTheme, clipboard, nativeImage } = require('electron');
const path = require('path');
const fs = require('fs');
const os = require('os');
const { spawn, execFile } = require('child_process');
const gunluk = require('./gunluk');

const GITHUB = { owner: 'MuammerGrG', repo: 'UrunResimIndirici' };
let pencere = null;

// ------------------------------------------------------------------ ayarlar
const ayarYolu = () => path.join(app.getPath('userData'), 'ayarlar.json');
const belgeler = () => path.join(app.getPath('documents'), 'UrunResimIndirici');
const VARSAYILAN = () => ({
  saglayici: 'gemini', geminiAnahtar: '', groqAnahtar: '', nvidiaAnahtar: '', mistralAnahtar: '', model: '', ollamaModel: '',
  cikti: path.join(belgeler(), 'Urun_Resimleri'), yerelArsiv: '', firmalar: path.join(belgeler(), 'Firmalar'),
  // Teslim klasörü: POS çıktısının DÜZ (şifresiz) kopyası buraya yazılır. Firmalar klasöründeki arşiv kopyası şifrelidir (KVKK).
  teslim: path.join(belgeler(), 'Teslim'), kvkkGun: 15,
  ek: '', adet: 1, klasorArama: false, otomatikCikti: true,
  ciktiModu: 'sql', sql: '', satisSql: '', proDb: '', proKullanici: os.userInfo().username || '',
  proOpsiyonlar: 'Soğanlı, Soğansız, Domatesli, Domatessiz, Marullu, Marulsuz, Soslu, Sossuz, Patatesli, Patatessiz, Turşulu, Turşusuz, Mayonezli, Mayonezsiz, Ketçaplı, Ketçapsız, Acılı, Acısız',
  proIcecekOpsiyon: false, proDemoTemizle: true, fiyat: 1, kdv: 10, seviye: 1, sutunlar: null,
  tema: 'sistem', eskiAktarildi: false,
  // Müzik İndirici
  muzikKlasor: muzikVarsayilan(), muzikKalite: '320', muzikAdet: 100, muzikUlke: 'TR', muzikSanatciKlasoru: true,
  // Tek Resim (isteğe bağlı, kullanıcının kendi ücretsiz anahtarları)
  pexelsAnahtar: '', pixabayAnahtar: '',
  // Yerel PostgreSQL (ayarlar, şifreli günlükler, imha kaydı). Kapalıysa ya da başlatılamazsa dosya modunda çalışılır.
  veritabani: true,
});
// Gizli ayarlar (adı "Anahtar" ile biten her alan): motor şifreleyip saklar (veritabanı ya da anahtarlar.enc.json);
// ayarlar.json'a ve veritabanına asla düz yazılmaz.
const GIZLI_ANAHTARLAR = ['geminiAnahtar', 'groqAnahtar', 'nvidiaAnahtar', 'mistralAnahtar', 'pexelsAnahtar', 'pixabayAnahtar'];
const gizliMi = (k) => /.Anahtar$/.test(k);
// Eski Müzik İndirici (Python) şarkıları Müzik\MuzikIndirici\music altına indiriyordu; varsa aynı yerden devam edilir
// (mükerrer kontrolü eski dosyaları da tanır).
function muzikVarsayilan() {
  const muzik = app.getPath('music');
  const eski = path.join(muzik, 'MuzikIndirici', 'music');
  try { if (fs.statSync(eski).isDirectory()) return eski; } catch { /* yok */ }
  return path.join(muzik, 'UrunResimIndirici');
}
let ayar = VARSAYILAN();

// Ayarlar motor üzerinden okunur / yazılır (ayar_oku / ayar_yaz): API anahtarları orada şifrelenir.
let anaSayac = 5000000;
function dosyadanAyar() {
  try { return JSON.parse(fs.readFileSync(ayarYolu(), 'utf8')); } catch { return {}; }
}
async function ayarOku() {
  try {
    const r = await motorIstek('ayar_oku', {}, ++anaSayac);
    delete r._depo;
    ayar = { ...VARSAYILAN(), ...r };
  } catch (e) {
    // Motor yoksa: dosyadaki ayarlar (şifreli anahtarlar motor gelince okunur)
    ayar = { ...VARSAYILAN(), ...dosyadanAyar() };
    logDosya('Uyarı: ayarlar motor olmadan okundu: ' + (e?.hata || e?.message || e));
  }
  for (const k of GIZLI_ANAHTARLAR) gunluk.gizliEkle(ayar[k]);
}
async function ayarYaz() {
  for (const k of GIZLI_ANAHTARLAR) gunluk.gizliEkle(ayar[k]);
  try {
    const r = await motorIstek('ayar_yaz', { ayar }, ++anaSayac);
    delete r._depo;
    ayar = { ...VARSAYILAN(), ...r };
  } catch (e) {
    // Yedek: gizli olmayan ayarlar dosyaya; yeni anahtarlar düz yazılmaz (yalnızca bu oturumda bellekte kalır)
    try {
      const eski = dosyadanAyar();
      const duz = {};
      for (const [k, v] of Object.entries(ayar)) duz[k] = gizliMi(k) ? (eski[k] || '') : v;
      fs.mkdirSync(path.dirname(ayarYolu()), { recursive: true });
      fs.writeFileSync(ayarYolu(), JSON.stringify(duz, null, 2), 'utf8');
      logDosya('Uyarı: ayarlar motor olmadan kaydedildi; yeni API anahtarları bu oturumdan sonra saklanmaz: ' + (e?.hata || e?.message || e));
    } catch (h) { logDosya('Ayar yazılamadı: ' + h.message); }
  }
}

// Eski (Python, v3.x) sürümün ayarlar.json'unu içe aktarır
async function eskiAyarlariAktar(json, klasor) {
  const e = JSON.parse(json);
  const aktar = {
    geminiAnahtar: e.gemini_key, mistralAnahtar: e.mistral_key, saglayici: e.saglayici, model: e.gemini_model,
    ollamaModel: e.ollama_model, ek: e.ek, adet: e.adet, klasorArama: e.klasor_arama,
    ciktiModu: e.cikti_modu, sql: e.sql, proDb: e.pro_db, proKullanici: e.pro_kullanici, proOpsiyonlar: e.pro_opsiyonlar,
    proIcecekOpsiyon: e.pro_icecek_opsiyon, proDemoTemizle: e.pro_demo_temizle, fiyat: e.fiyat, kdv: e.kdv,
    seviye: e.kategori_seviye, sutunlar: e.sql_sutunlar,
  };
  const cikti = e.cikti || (klasor && path.join(klasor, 'Urun_Resimleri'));
  if (cikti && fs.existsSync(cikti)) aktar.cikti = cikti;
  const firmalar = e.firmalar || (klasor && path.join(klasor, 'Firmalar'));
  if (firmalar && fs.existsSync(firmalar)) aktar.firmalar = firmalar;
  let n = 0;
  for (const [k, v] of Object.entries(aktar)) if (v !== undefined && v !== null && v !== '') { ayar[k] = v; n++; }
  ayar.eskiAktarildi = true;
  await ayarYaz();
  return n;
}

function kurulumKaynagi() {
  return new Promise((coz) => {
    if (process.platform !== 'win32') return coz('');
    execFile('reg', ['query', 'HKCU\\Software\\UrunResimIndirici', '/v', 'KurulumKaynagi'], { windowsHide: true }, (h, cikti) => {
      const m = !h && /KurulumKaynagi\s+REG_SZ\s+(.+)/.exec(cikti || '');
      coz(m ? m[1].trim() : '');
    });
  });
}

async function eskiyiOtomatikBul() {
  if (ayar.eskiAktarildi) return null;
  const adaylar = [];
  const kaynak = await kurulumKaynagi();
  if (kaynak) adaylar.push(kaynak);
  for (const k of ['desktop', 'downloads', 'documents']) {
    try {
      const d = app.getPath(k);
      adaylar.push(d, path.join(d, 'UrunResimIndirici'), path.join(d, 'Ürün Resim İndirici'));
    } catch { /* yok */ }
  }
  for (const k of adaylar) {
    const y = path.join(k, 'ayarlar.json');
    try {
      const json = fs.readFileSync(y, 'utf8');
      const e = JSON.parse(json);
      if (!('gemini_key' in e) && !('cikti' in e) && !('sql' in e)) continue;
      const n = await eskiAyarlariAktar(json, k);
      return { klasor: k, sayi: n };
    } catch { /* yok */ }
  }
  ayar.eskiAktarildi = true;
  await ayarYaz();
  return null;
}

// ------------------------------------------------------------------ log dosyası
// KVKK: düz metin son_log.txt artık yazılmaz (eskisi açılışta silinir); tüm loglar maskelenip şifreli günlüğe gider.
const eskiLogYolu = () => path.join(app.getPath('userData'), 'son_log.txt');
// Şifreli günlüğün klasörü: kurulum klasörü\log (yazılamazsa %LOCALAPPDATA%\UrunResimIndirici\log)
const logKlasoruAday = () => path.join(app.isPackaged ? path.dirname(process.execPath) : __dirname, 'log');
// Motor çalışıyorsa satır ona gider (veritabanında şifreli günlük; yoksa onun şifreli dosyası), değilse doğrudan şifreli dosyaya.
function logDosya(m, sifreli = true) {
  if (!sifreli) return;   // motorun kendi log olayları motor tarafında zaten yazılır
  if (motor.hazirMi && motor.surec) {
    try {
      motor.surec.stdin.write(JSON.stringify({ id: ++anaSayac, komut: 'log_yaz', arg: { mesaj: gunluk.maskele(m), kaynak: 'arayuz' } }) + '\n');
      return;
    } catch { /* aşağıda dosyaya */ }
  }
  gunluk.yaz(m);
}

// ------------------------------------------------------------------ motor
const motor = { surec: null, sayac: 0, bekleyen: new Map(), tampon: '', hazir: null, hazirMi: false };

function motorYolu() {
  if (app.isPackaged) return path.join(process.resourcesPath, 'motor', 'Motor.exe');
  return process.env.MOTOR || path.join(__dirname, '..', 'motor-cikti', process.platform === 'win32' ? 'Motor.exe' : 'Motor');
}

function motorBaslat() {
  const yol = motorYolu();
  motor.tampon = '';
  let hazirCoz;
  motor.hazir = new Promise((c) => { hazirCoz = c; });
  const s = spawn(yol, [], { windowsHide: true, stdio: ['pipe', 'pipe', 'pipe'], env: { ...process.env, LOG_KLASORU: gunluk.klasor() || logKlasoruAday(), VERI_KLASORU: app.getPath('userData'), URUN_ANA: '1' } });
  motor.surec = s;
  s.stdout.setEncoding('utf8');
  s.stdout.on('data', (parca) => {
    motor.tampon += parca;
    let i;
    while ((i = motor.tampon.indexOf('\n')) >= 0) {
      const satir = motor.tampon.slice(0, i).trim();
      motor.tampon = motor.tampon.slice(i + 1);
      if (!satir) continue;
      let m;
      try { m = JSON.parse(satir); } catch { logDosya('motor: ' + satir); continue; }
      if (m.olay === 'hazir') { motor.hazirMi = true; hazirCoz(m); continue; }
      if (m.olay) {
        if (m.olay === 'log') logDosya(m.metin, false);
        pencere?.webContents.send('motor:olay', m);
        continue;
      }
      const b = motor.bekleyen.get(m.id);
      if (!b) continue;
      motor.bekleyen.delete(m.id);
      if (m.tamam) b.coz(m.sonuc);
      else {
        if (m.ayrinti) logDosya(m.ayrinti);
        b.reddet({ hata: m.hata, kod: m.kod || '' });
      }
    }
  });
  s.stderr.setEncoding('utf8');
  s.stderr.on('data', (d) => logDosya('motor hata: ' + d));
  // Motor kapandıysa stdin'e yazmak EPIPE verir: yakalanmazsa ana süreç düşer
  s.stdin.on('error', (e) => logDosya('Motor girişine yazılamadı: ' + e.message));
  const bekleyenleriReddet = (hata) => {
    for (const b of motor.bekleyen.values()) b.reddet({ hata, kod: 'motor' });
    motor.bekleyen.clear();
  };
  s.on('error', (e) => {
    motor.hazirMi = false;
    logDosya('Motor başlatılamadı: ' + e.message);
    if (motor.surec === s) motor.surec = null;   // bir sonraki istekte yeniden denenir
    hazirCoz({ hata: e.message });
    bekleyenleriReddet('Motor başlatılamadı: ' + e.message);
  });
  s.on('exit', (kod) => {
    motor.hazirMi = false;
    logDosya('Motor kapandı: ' + kod);
    hazirCoz({ hata: 'Motor kapandı' });          // hazır olmasını bekleyen istekler asılı kalmasın
    bekleyenleriReddet('Motor beklenmedik şekilde kapandı; işlemi tekrar başlat.');
    if (motor.surec === s) motor.surec = null;
  });
}

// İstek motora gönderilir; cevap gelince geri.coz(sonuc) / geri.reddet({hata, kod}) çağrılır.
// (Cevap, log olaylarıyla aynı stdout sırasında işlendiği için loglardan önce görünmez.)
async function motorGonder(komut, arg, id, geri) {
  try {
    if (!motor.surec) motorBaslat();
    const h = await motor.hazir;
    if (h && h.hata) throw { hata: 'Motor başlatılamadı: ' + h.hata, kod: 'motor' };
    if (!motor.surec) throw { hata: 'Motor çalışmıyor; işlemi tekrar başlat.', kod: 'motor' };
    motor.bekleyen.set(id, geri);
    motor.surec.stdin.write(JSON.stringify({ id, komut, arg }) + '\n', (h) => {
      if (h && motor.bekleyen.delete(id)) geri.reddet({ hata: 'Motora istek gönderilemedi: ' + h.message, kod: 'motor' });
    });
  } catch (h) {
    motor.bekleyen.delete(id);
    geri.reddet(h && h.hata ? h : { hata: String(h?.message || h), kod: 'motor' });
  }
}

// Ana süreç içinden beklemek için (Promise)
function motorIstek(komut, arg, id) {
  return new Promise((coz, reddet) => { motorGonder(komut, arg, id, { coz, reddet }); });
}

// ------------------------------------------------------------------ pencere
// Uygulama adı Türkçe karakterli; tarayıcı kimliğinde (User-Agent) kalırsa resim:// istekleri
// "ByteString" hatasıyla düşer ve galeri resimleri görünmez. Kimliği ASCII'ye çevir.
app.userAgentFallback = app.userAgentFallback.replace(/Ürün Resim İndirici/g, 'UrunResimIndirici').replace(/[^\x20-\x7e]/g, '');
protocol.registerSchemesAsPrivileged([{ scheme: 'resim', privileges: { standard: true, secure: true, supportFetchAPI: true, stream: true } }]);

function pencereAc() {
  pencere = new BrowserWindow({
    width: 1320, height: 860, minWidth: 980, minHeight: 640,
    title: 'Ürün Resim İndirici', backgroundColor: nativeTheme.shouldUseDarkColors ? '#14171c' : '#eef1ef',
    autoHideMenuBar: true, show: false,
    icon: path.join(__dirname, 'build', 'icon.ico'),
    webPreferences: { preload: path.join(__dirname, 'preload.js'), contextIsolation: true, nodeIntegration: false, sandbox: true, spellcheck: false },
  });
  pencere.setMenu(null);
  pencere.once('ready-to-show', () => pencere.show());
  // Otomatik deneme (CI): RESIM_DENEME=<resim yolu> ise galerideki gösterim yolu sınanır
  if (process.env.RESIM_DENEME) {
    pencere.webContents.once('did-finish-load', async () => {
      const url = 'resim://yerel/' + encodeURIComponent(process.env.RESIM_DENEME) + '?v=1';
      const g = await pencere.webContents.executeJavaScript(`new Promise(c => { const i = new Image(); i.onload = () => c(i.naturalWidth); i.onerror = () => c(0); i.src = ${JSON.stringify(url)}; })`);
      logDosya('RESIM_DENEME genislik=' + g);
    });
  }
  pencere.loadFile(path.join(__dirname, 'src', 'index.html'));
  pencere.webContents.setWindowOpenHandler(({ url }) => {
    if (/^https:\/\//.test(url)) shell.openExternal(url);
    return { action: 'deny' };
  });
  pencere.webContents.on('will-navigate', (e) => e.preventDefault());
  pencere.webContents.on('console-message', (_e, seviye, mesaj, satir, kaynak) => {
    if (seviye >= 2) logDosya(`arayüz: ${mesaj} (${path.basename(kaynak || '')}:${satir})`);
  });
  pencere.webContents.on('preload-error', (_e, yol, hata) => logDosya(`preload hatası: ${hata?.message || hata}`));
  pencere.webContents.on('render-process-gone', (_e, d) => logDosya(`arayüz kapandı: ${d.reason}`));
}

// ------------------------------------------------------------------ güncelleme
let guncelleyici = null;
let guncellemeSoruldu = false;
// Yeni sürüm inince üstteki küçük şerit gözden kaçıyordu: Windows bildirimi + açık bir soru penceresi
async function guncellemeHazir(surum) {
  if (guncellemeSoruldu) return;
  guncellemeSoruldu = true;
  try {
    const { Notification } = require('electron');
    if (Notification.isSupported()) {
      const n = new Notification({ title: 'Ürün Resim İndirici', body: `v${surum} indirildi. Kurmak için programı yeniden başlat.` });
      n.on('click', () => { if (pencere) { if (pencere.isMinimized()) pencere.restore(); pencere.focus(); } });
      n.show();
    }
  } catch { /* bildirim yoksa pencereyle devam */ }
  if (!pencere) return;
  const r = await dialog.showMessageBox(pencere, {
    type: 'info', title: 'Güncelleme hazır',
    message: `Yeni sürüm v${surum} indirildi.`,
    detail: 'Şimdi yeniden başlatırsan kurulup açılır. "Sonra" dersen program kapanırken kendiliğinden kurulur.\nSüren bir indirme ya da işlem varsa önce onu bitir.',
    buttons: ['Şimdi yeniden başlat', 'Sonra'], defaultId: 0, cancelId: 1, noLink: true,
  });
  if (r.response === 0) {
    try { pencere?.webContents.send('guncelleme', { durum: 'kuruluyor' }); } catch { /* */ }
    setTimeout(() => guncelleyici?.quitAndInstall(false, true), 400);
  }
}
function guncellemeKur() {
  if (!app.isPackaged) return;
  try {
    guncelleyici = require('electron-updater').autoUpdater;
  } catch (e) { logDosya('Güncelleyici yüklenemedi: ' + e.message); return; }
  guncelleyici.autoDownload = true;
  guncelleyici.autoInstallOnAppQuit = true;
  const gonder = (durum, veri = {}) => pencere?.webContents.send('guncelleme', { durum, ...veri });
  guncelleyici.on('update-available', (i) => gonder('var', { surum: i.version, notlar: notTemizle(i.releaseNotes) }));
  guncelleyici.on('update-not-available', () => gonder('guncel'));
  guncelleyici.on('download-progress', (p) => gonder('iniyor', { yuzde: Math.round(p.percent) }));
  guncelleyici.on('update-downloaded', (i) => {
    gonder('hazir', { surum: i.version, notlar: notTemizle(i.releaseNotes) });
    guncellemeHazir(i.version);
  });
  guncelleyici.on('error', (e) => { logDosya('Güncelleme: ' + String(e?.message || e).split('\n')[0]); gonder('hata', { mesaj: String(e?.message || e).slice(0, 200) }); });
  setTimeout(() => guncelleyici.checkForUpdates().catch(() => {}), 4000);
  // Program uzun süre açık kalırsa da yeni sürüm fark edilsin: 3 saatte bir denetle
  setInterval(() => { if (!guncellemeSoruldu) guncelleyici.checkForUpdates().catch(() => {}); }, 3 * 60 * 60 * 1000);
}
function notTemizle(n) {
  const metin = Array.isArray(n) ? n.map((x) => x.note || '').join('\n') : String(n || '');
  return metin.replace(/<[^>]+>/g, '\n').split('\n')
    .filter((x) => !/^\s*(co-authored-by|claude-session|signed-off-by)\s*:/i.test(x) && !x.includes('claude.ai/code'))
    .join('\n').replace(/\n{3,}/g, '\n\n').trim().slice(0, 800);
}

// ------------------------------------------------------------------ IPC
function ipc() {
  ipcMain.handle('ayar:al', () => ({ ...ayar }));
  ipcMain.handle('ayar:kaydet', async (_e, yeni) => {
    ayar = { ...ayar, ...yeni };
    await ayarYaz();
    return { ...ayar };
  });
  ipcMain.handle('ayar:eskiAktar', async () => {
    const r = await dialog.showOpenDialog(pencere, { title: 'Eski sürümün ayarlar.json dosyası', filters: [{ name: 'Ayarlar', extensions: ['json'] }], properties: ['openFile'] });
    if (r.canceled || !r.filePaths[0]) return null;
    const n = await eskiAyarlariAktar(fs.readFileSync(r.filePaths[0], 'utf8'), path.dirname(r.filePaths[0]));
    return { sayi: n, ayar: { ...ayar } };
  });
  ipcMain.handle('ayar:eskiOtomatik', () => eskiyiOtomatikBul());

  let sayac = 0;
  // Cevap, loglarla AYNI kanaldan ('motor:olay', olay:'cevap') gider: böylece "HATA:" son loglardan önce görünmez.
  // invoke yalnızca "alındı" döner.
  ipcMain.handle('motor:istek', (e, { komut, arg, id }) => {
    const i = id || ++sayac + 1000000;
    const wc = e.sender;
    const cevap = (r) => { if (!wc.isDestroyed()) wc.send('motor:olay', { olay: 'cevap', id: i, ...r }); };
    motorGonder(komut, arg || {}, i, {
      coz: (sonuc) => cevap({ tamam: true, sonuc }),
      reddet: (h) => cevap({ tamam: false, ...(h && h.hata ? h : { hata: String(h), kod: '' }) }),
    });
    return { alindi: true, id: i };
  });
  ipcMain.handle('motor:yeniId', () => ++sayac);
  ipcMain.handle('motor:iptal', (_e, id) => { try { motor.surec?.stdin.write(JSON.stringify({ id: 0, komut: 'iptal', arg: { id } }) + '\n'); } catch { /* */ } });

  ipcMain.handle('dosya:ac', async (_e, s = {}) => {
    const r = await dialog.showOpenDialog(pencere, { title: s.baslik, defaultPath: s.yol || undefined, filters: s.filtre, properties: s.ozellik || ['openFile'] });
    return r.canceled ? [] : r.filePaths;
  });
  ipcMain.handle('dosya:kaydetSec', async (_e, s = {}) => {
    const r = await dialog.showSaveDialog(pencere, { title: s.baslik, defaultPath: s.yol, filters: s.filtre });
    return r.canceled ? '' : r.filePath;
  });
  ipcMain.handle('dosya:metinOku', (_e, y) => fs.readFileSync(y, 'utf8'));
  ipcMain.handle('dosya:metinYaz', (_e, y, m) => { fs.mkdirSync(path.dirname(y), { recursive: true }); fs.writeFileSync(y, m, 'utf8'); return true; });
  ipcMain.handle('dosya:var', (_e, y) => !!y && fs.existsSync(y));
  ipcMain.handle('dosya:klasorMu', (_e, y) => { try { return fs.statSync(y).isDirectory(); } catch { return false; } });
  ipcMain.handle('dosya:goster', (_e, y) => {
    if (!y) return;
    if (fs.existsSync(y) && fs.statSync(y).isDirectory()) shell.openPath(y);
    else if (fs.existsSync(y)) shell.showItemInFolder(y);
    else { fs.mkdirSync(y, { recursive: true }); shell.openPath(y); }
  });
  ipcMain.handle('dosya:uygulamaylaAc', (_e, y) => { if (y && fs.existsSync(y)) return shell.openPath(y); return 'yok'; });
  ipcMain.handle('yol:gecici', (_e, ad) => path.join(os.tmpdir(), path.basename(String(ad || 'dosya.txt'))));
  ipcMain.handle('yol:birlestir', (_e, ...p) => path.join(...p));
  ipcMain.handle('yol:ad', (_e, y) => path.basename(y || ''));
  ipcMain.handle('disari', (_e, url) => { if (/^https:\/\//.test(url)) shell.openExternal(url); });
  ipcMain.handle('surum', () => app.getVersion());
  ipcMain.handle('guncelleme:kontrol', async () => {
    if (!guncelleyici) return { durum: 'gelistirme' };
    try { await guncelleyici.checkForUpdates(); return { durum: 'soruldu' }; } catch (e) { return { durum: 'hata', mesaj: e.message }; }
  });
  ipcMain.handle('guncelleme:kur', () => { guncelleyici?.quitAndInstall(false, true); });
  // Tek Resim: pano
  ipcMain.handle('tek:panoyaResim', (_e, y) => {
    const img = y && fs.existsSync(y) ? nativeImage.createFromPath(y) : null;
    if (!img || img.isEmpty()) return false;
    clipboard.writeImage(img);
    return true;
  });
  ipcMain.handle('tek:panodanResim', () => {
    const img = clipboard.readImage();
    if (img.isEmpty()) return '';
    const k = path.join(os.tmpdir(), 'urun_tek_resim');
    fs.mkdirSync(k, { recursive: true });
    const y = path.join(k, `pano_${Date.now()}.png`);
    fs.writeFileSync(y, img.toPNG());
    return y;
  });
  ipcMain.handle('tema', (_e, t) => { nativeTheme.themeSource = t === 'sistem' ? 'system' : t === 'koyu' ? 'dark' : 'light'; });
}

// ------------------------------------------------------------------ başlat
if (!app.requestSingleInstanceLock()) app.quit();
else {
  app.on('second-instance', () => { if (pencere) { if (pencere.isMinimized()) pencere.restore(); pencere.focus(); } });
  app.whenReady().then(async () => {
    gunluk.kur(logKlasoruAday());
    motorBaslat();
    await ayarOku();
    logDosya(`Ürün Resim İndirici v${app.getVersion()} açıldı`);
    try { fs.rmSync(eskiLogYolu(), { force: true }); } catch { /* */ }   // eski sürümlerin düz logu
    nativeTheme.themeSource = ayar.tema === 'koyu' ? 'dark' : ayar.tema === 'acik' ? 'light' : 'system';
    // Galerideki resimler: resim://yerel/<kodlanmış tam yol>  → dosya doğrudan okunur
    protocol.handle('resim', async (istek) => {
      let yol = '';
      try {
        const m = /^resim:\/\/[^/]*\/([^?#]*)/i.exec(istek.url);
        yol = decodeURIComponent(m ? m[1] : '');
        const veri = await fs.promises.readFile(yol);
        const tur = /\.png$/i.test(yol) ? 'image/png' : /\.webp$/i.test(yol) ? 'image/webp' : /\.gif$/i.test(yol) ? 'image/gif' : 'image/jpeg';
        return new Response(veri, { headers: { 'content-type': tur, 'cache-control': 'no-store' } });
      } catch (e) {
        logDosya('Resim gösterilemedi: ' + yol + ' (' + e.message + ')');
        return new Response('', { status: 404 });
      }
    });
    ipc();
    pencereAc();
    guncellemeKur();
    // Yerel veritabanı: ilk açılışta indirilir / kurulur (ilerleme 'vt' olaylarıyla arayüze ve günlüğe), olmazsa dosya modu
    motorIstek('vt_baslat', { kullan: ayar.veritabani !== false, indir: true }, ++anaSayac)
      .catch((e) => logDosya('Veritabanı başlatılamadı: ' + (e?.hata || e)));
  });
  // Kapanış: motor işleri durdurur, günlük kuyruğunu yazar ve veritabanı sunucusunu kapatır; en fazla 10 sn beklenir.
  app.on('window-all-closed', () => {
    const s = motor.surec;
    if (!s) { app.quit(); return; }
    let bitti = false;
    const son = () => { if (!bitti) { bitti = true; app.quit(); } };
    s.once('exit', son);
    setTimeout(son, 10000);
    try { s.stdin.write(JSON.stringify({ id: 0, komut: 'kapat', arg: {} }) + '\n'); } catch { son(); }
  });
}
