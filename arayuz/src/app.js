// Ürün Resim İndirici — arayüz mantığı
'use strict';
// window.api: preload.js (contextBridge)
const $ = (s, k = document) => k.querySelector(s);
const $$ = (s, k = document) => [...k.querySelectorAll(s)];

const D = {
  ayar: {},
  adim: 'kaynak',
  dosyalar: [],          // menü / broşür dosyaları
  kirpmalar: {},         // broşürden kesilecek ürün fotoğrafları
  kategoriler: [],       // son ayrıştırma
  odeme: [],
  basliksiz: false,
  galeri: new Map(),     // "yol/ad" → {durum, resim}
  elle: new Set(),       // bu oturumda "Dosya seç" / "Farklı resim" ile seçilenler ("yol/ad"): indirme bunları ezmez
  vtEk: [],              // "Veritabanından resim al" ile bu firma için eklenen dosyalar: {yol, adet}
  vtKarar: null,         // kütüphanede de resmi olan ürünlerde hangisi: {kimlik, ustune} (aynı soruyu tekrar sormamak için)
  isler: new Map(),      // süren uzun işlemler: id → ad (ekleme sırasıyla; Durdur en sonuncuyu durdurur)
  ciktiOk: false,
};

// ------------------------------------------------------------------ küçük yardımcılar
const yaziSayi = (n) => (n == null ? '' : Number(n).toLocaleString('tr-TR', { maximumFractionDigits: 2 }));
const kacis = (s) => String(s ?? '').replace(/[&<>"']/g, (c) => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
const resimUrl = (yol) => !yol ? '' : api.resimUrl ? api.resimUrl(yol) : `resim://yerel/${encodeURIComponent(yol)}?v=${Date.now()}`;
const guvenliAd = (s) => String(s || '').replace(/[\\/:*?"<>|]+/g, '').trim().replace(/\.+$/, '').replace(/\s+/g, ' ');
function gecikmeli(fn, ms) { let t; return (...a) => { clearTimeout(t); t = setTimeout(() => fn(...a), ms); }; }

function oturumKaydet() {
  try {
    localStorage.setItem('oturum', JSON.stringify({
      firma: $('#firma').value, liste: $('#liste').value, metin: $('#metin').value,
      dosyalar: D.dosyalar, kirpmalar: D.kirpmalar, adim: D.adim,
    }));
  } catch { /* tarayıcı deposu yoksa önemsiz */ }
}
const oturumKaydetG = gecikmeli(oturumKaydet, 400);

// ------------------------------------------------------------------ kayıt (log)
const kayitSatirlari = [];
function log(m) {
  const satir = String(m ?? '');
  kayitSatirlari.push(satir);
  if (kayitSatirlari.length > 4000) kayitSatirlari.splice(0, 1000);
  const pre = $('#kayit-metin');
  const span = document.createElement('span');
  if (/^(HATA|.*HATASI)|^\s*✗|^Uyarı/.test(satir)) span.className = 'h';
  else if (/^\s*✓/.test(satir)) span.className = 'ok';
  span.textContent = satir + '\n';
  pre.appendChild(span);
  while (pre.childNodes.length > 3000) pre.removeChild(pre.firstChild);
  pre.scrollTop = pre.scrollHeight;
  const gorunen = satir.trim();
  if (gorunen) $('#kayit-son').textContent = gorunen;
}

// ------------------------------------------------------------------ motor
// Motor cevapları log olaylarıyla aynı kanaldan ({olay:'cevap', id, ...}) gelir; bekleyenler id ile çözülür.
const bekleyenCevaplar = new Map();
function cevapBekle(id) {
  return new Promise((coz) => bekleyenCevaplar.set(id, coz));
}

async function motor(komut, arg = {}, { ad, sessiz } = {}) {
  const id = await api.motor.yeniId();
  if (ad) mesgulBasla(id, ad);
  try {
    const bekle = cevapBekle(id);
    let r;
    try {
      const alindi = await api.motor.istek(komut, arg, id);
      // Eski biçim (doğrudan cevap) gelirse onu kullan
      r = alindi && 'tamam' in alindi ? alindi : await bekle;
    } catch (e) {
      r = { tamam: false, hata: String(e?.message || e), kod: 'motor' };
    } finally {
      if (r) bekleyenCevaplar.delete(id);
    }
    if (!r.tamam) {
      const h = new Error(r.hata || 'Bilinmeyen hata');
      h.kod = r.kod;
      throw h;
    }
    return r.sonuc;
  } catch (e) {
    if (!sessiz) {
      if (e.kod === 'iptal') log('Durduruldu.');
      else log('HATA: ' + e.message);
      if (e.kod === 'anahtar') ayarlariAc(e.message || 'Menü okumak için geçerli bir Gemini anahtarı gerekiyor.');
    }
    throw e;
  } finally {
    if (ad) mesgulBitir(id);
  }
}

// Birden fazla iş aynı anda sürebilir (ör. indirme sürerken demo temizliği): hepsi D.isler'de tutulur.
// Bir iş bitince diğerleri meşgul kalır; Durdur / Esc en son başlayanı durdurur.
const sonIs = () => { let s = null; for (const [id, ad] of D.isler) s = { id, ad }; return s; };
function mesgulGoster() {
  const s = sonIs();
  $('#mesgul').hidden = !s;
  $('#mesgul-nokta').classList.toggle('mesgul', !!s);
  if (s) $('#mesgul-yazi').textContent = D.isler.size > 1 ? `${s.ad} (+${D.isler.size - 1} iş)` : s.ad;
  durumlariGuncelle();
}
function mesgulBasla(id, ad) { D.isler.set(id, ad); mesgulGoster(); }
function mesgulBitir(id) { D.isler.delete(id); mesgulGoster(); }

api.motor.olay((o) => {
  if (o.olay === 'cevap') {
    const coz = bekleyenCevaplar.get(o.id);
    if (coz) { bekleyenCevaplar.delete(o.id); coz(o); }
  } else if (o.olay === 'log') log(o.metin);
  else if (o.olay === 'metin') { $('#metin').value = o.metin; listeyiYenile().then(kartlariEsitle); }
  else if (o.olay === 'urun') urunOlayi(o);
  else if (o.olay === 'vt') vtGoster(o);
});

// ------------------------------------------------------------------ soru penceresi
function sor(metin, dugmeler = [{ deger: 'evet', yazi: 'Tamam', birincil: true }]) {
  return new Promise((coz) => {
    const d = $('#soru');
    $('#soru-metin').textContent = metin;
    const k = $('#soru-dugmeler');
    k.innerHTML = '';
    for (const b of dugmeler) {
      const e = document.createElement('button');
      e.value = b.deger; e.textContent = b.yazi; e.className = b.birincil ? 'birincil' : 'hafif';
      k.appendChild(e);
    }
    d.returnValue = '';
    d.onclose = () => coz(d.returnValue || null);
    d.showModal();
  });
}

// ------------------------------------------------------------------ adımlar
function adimaGit(a) {
  D.adim = a;
  for (const b of $$('.adim')) {
    if (b.dataset.adim === a) b.setAttribute('aria-current', 'step');
    else b.removeAttribute('aria-current');
  }
  for (const p of $$('.panel')) p.hidden = p.dataset.panel !== a;
  if (a === 'resim') { galeriYukle(); arsivGoster(); }
  if (a === 'cikti') modGoster();
  if (a === 'temizlik') temizlikTara();
  if (a === 'muzik') muzikFormu();
  $('.sahne').scrollTop = 0;
  oturumKaydetG();
}
for (const b of $$('.adim')) b.addEventListener('click', () => adimaGit(b.dataset.adim));

function durumlariGuncelle() {
  const urun = D.kategoriler.reduce((t, k) => t + k.urunler.length, 0);
  const pors = D.kategoriler.reduce((t, k) => t + k.urunler.reduce((x, u) => x + u.porsiyonlar.length, 0), 0);
  $('#t-kat').textContent = D.kategoriler.length;
  $('#t-urun').textContent = urun;
  $('#t-pors').textContent = pors;
  let resimli = 0;
  for (const k of D.kategoriler) for (const u of k.urunler) if (D.galeri.get(k.yol + '/' + u.ad)?.resim) resimli++;
  $('#t-resim').textContent = D.galeri.size ? `${resimli}/${urun}` : '–';

  $('#b-kaynak').textContent = D.dosyalar.length ? `${D.dosyalar.length} menü dosyası` : $('#liste').value.trim() ? 'yazılı liste' : 'menü, liste ya da Excel';
  $('#b-liste').textContent = urun ? `${urun} ürün, ${D.kategoriler.length} kategori` : 'boş';
  $('#b-resim').textContent = D.galeri.size ? `${resimli} / ${urun} resimli` : 'indirilmedi';
  $('.adim[data-adim="kaynak"]').classList.toggle('bitti', urun > 0);
  $('.adim[data-adim="liste"]').classList.toggle('bitti', urun > 0 && !D.basliksiz);
  $('.adim[data-adim="resim"]').classList.toggle('bitti', urun > 0 && resimli === urun);
  $('.adim[data-adim="cikti"]').classList.toggle('bitti', D.ciktiOk);

  const mesgul = D.isler.size > 0;
  for (const id of ['#btn-oku', '#btn-indir', '#btn-olustur', '#btn-siniflandir', '#btn-demo-temizle', '#btn-kvkk-suresi-dolan']) {
    const e = $(id); if (e) e.disabled = mesgul;
  }
  for (const e of $$('[data-kvkk]')) e.disabled = mesgul;
  $('#btn-temizle').disabled = mesgul || $('#btn-temizle').dataset.secim !== '1';
  $('#btn-oku').disabled = mesgul || !D.dosyalar.length;
  $('#btn-oku').textContent = $('#liste').value.trim() && D.dosyalar.length ? 'Broşürle listeyi birleştir' : 'Menüyü oku';
  $('#btn-indir').textContent = resimIniyor() ? 'İndiriliyor…' : 'Resimleri indir';
}

// ------------------------------------------------------------------ 1) kaynak
function dosyalariGoster() {
  const ul = $('#dosyalar');
  ul.innerHTML = '';
  D.dosyalar.forEach((y, i) => {
    const li = document.createElement('li');
    li.title = y;
    li.textContent = y.split(/[\\/]/).pop();
    const x = document.createElement('button');
    x.textContent = '×'; x.title = 'Çıkar'; x.setAttribute('aria-label', 'Çıkar');
    x.onclick = () => { D.dosyalar.splice(i, 1); dosyalariGoster(); };
    li.appendChild(x);
    ul.appendChild(li);
  });
  durumlariGuncelle();
  oturumKaydetG();
}
function dosyaEkle(yollar) {
  for (const y of yollar) if (y && !D.dosyalar.includes(y)) D.dosyalar.push(y);
  D.kirpmalar = {};
  dosyalariGoster();
}

$('#btn-menu-dosya').onclick = async () => dosyaEkle(await api.dosya.ac({
  baslik: 'Menü resimleri ya da PDF', ozellik: ['openFile', 'multiSelections'],
  filtre: [{ name: 'Menü', extensions: ['jpg', 'jpeg', 'png', 'webp', 'bmp', 'gif', 'pdf'] }, { name: 'Hepsi', extensions: ['*'] }],
}));
$('#btn-menu-klasor').onclick = async () => dosyaEkle(await api.dosya.ac({ baslik: 'Menü klasörü', ozellik: ['openDirectory'] }));

const birak = $('#birak');
birak.addEventListener('dragover', (e) => { e.preventDefault(); birak.classList.add('uzerinde'); });
birak.addEventListener('dragleave', (e) => { if (!birak.contains(e.relatedTarget)) birak.classList.remove('uzerinde'); });
birak.addEventListener('drop', (e) => {
  e.preventDefault();
  birak.classList.remove('uzerinde');
  dosyaEkle([...e.dataTransfer.files].map((f) => api.dosya.yolu(f)));
});
document.addEventListener('dragover', (e) => e.preventDefault());
document.addEventListener('drop', (e) => e.preventDefault());

function saglayici() {
  const a = D.ayar;
  return { ad: a.saglayici || 'gemini', geminiAnahtar: a.geminiAnahtar || '', groqAnahtar: a.groqAnahtar || '', mistralAnahtar: a.mistralAnahtar || '',
    nvidiaAnahtar: a.nvidiaAnahtar || '',
    model: a.saglayici === 'ollama' ? a.ollamaModel || '' : a.model || '' };
}

$('#btn-oku').onclick = async () => {
  const s = saglayici();
  if (s.ad === 'gemini' && !s.geminiAnahtar && !s.groqAnahtar && !s.nvidiaAnahtar && !s.mistralAnahtar) {
    ayarlariAc('Menüyü okumak için ücretsiz Gemini anahtarını bir kez gir.');
    return;
  }
  let liste = $('#liste').value.trim();
  const mevcut = $('#metin').value.trim();
  if (!liste && mevcut && D.basliksiz) liste = mevcut;
  try {
    const r = await motor('menu_oku', { yollar: D.dosyalar, liste, saglayici: s }, { ad: 'Menü okunuyor' });
    if (mevcut && mevcut !== liste) {
      const c = await sor('Ürün listesi kutusu dolu. Okunan menü ne yapılsın?', [
        { deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'ekle', yazi: 'Sonuna ekle' }, { deger: 'degistir', yazi: 'Yerine koy', birincil: true }]);
      if (c === 'iptal' || !c) return;
      $('#metin').value = c === 'ekle' ? mevcut + '\n\n' + r.metin : r.metin;
    } else $('#metin').value = r.metin;
    D.kirpmalar = r.kirpmalar || {};
    log('Listeyi kontrol et, sonra resimlere geç.\n');
    await listeyiYenile();
    adimaGit('liste');
  } catch { /* log'a yazıldı */ }
};

$('#btn-liste-aktar').onclick = async () => {
  const l = $('#liste').value.trim();
  if (!l) return;
  const m = $('#metin').value.trim();
  if (m) {
    const c = await sor('Ürün listesi kutusu dolu.', [{ deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'ekle', yazi: 'Sonuna ekle' }, { deger: 'degistir', yazi: 'Yerine koy', birincil: true }]);
    if (!c || c === 'iptal') return;
    $('#metin').value = c === 'ekle' ? m + '\n' + l : l;
  } else $('#metin').value = l;
  await listeyiYenile();
  adimaGit('liste');
};
$('#btn-liste-temizle').onclick = () => { $('#liste').value = ''; durumlariGuncelle(); oturumKaydetG(); };
$('#liste').addEventListener('input', () => {
  $('#liste-not').textContent = D.dosyalar.length && $('#liste').value.trim() ? 'Menü okunurken bu liste broşürle karşılaştırılır.' : '';
  durumlariGuncelle(); oturumKaydetG();
});

$('#btn-excel-oku').onclick = async () => {
  const [y] = await api.dosya.ac({ baslik: 'Müşterinin Excel ürün listesi', filtre: [{ name: 'Excel', extensions: ['xlsx', 'xlsm', 'xls'] }] });
  if (!y) return;
  try {
    const r = await motor('excel_oku', { yol: y });
    let hedef = '#metin';
    if ($('#metin').value.trim()) {
      const c = await sor('Ürün listesi kutusu dolu. Excel nereye konsun?', [
        { deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'liste', yazi: 'Yazılı liste kutusuna (broşürle karşılaştır)' }, { deger: 'metin', yazi: 'Ürün listesinin yerine', birincil: true }]);
      if (!c || c === 'iptal') return;
      hedef = c === 'liste' ? '#liste' : '#metin';
    }
    $(hedef).value = r.metin;
    log(`Excel'den ${r.urunSayisi} ürün yüklendi: ${y.split(/[\\/]/).pop()}`);
    if (hedef === '#metin') { await listeyiYenile(); adimaGit('liste'); } else durumlariGuncelle();
  } catch { /* */ }
};

$('#btn-txt-oku').onclick = async () => {
  const [y] = await api.dosya.ac({ baslik: 'Liste dosyası', filtre: [{ name: 'Metin', extensions: ['txt'] }, { name: 'Hepsi', extensions: ['*'] }] });
  if (!y) return;
  try { $('#metin').value = await api.dosya.metinOku(y); } catch (e) { log('HATA: Liste dosyası okunamadı: ' + e.message); return; }
  await listeyiYenile();
  adimaGit('liste');
};

$('#btn-hazir-klasor').onclick = async () => {
  const c = await sor('Hazır resimler nerede?', [{ deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'zip', yazi: 'Zip dosyası' }, { deger: 'klasor', yazi: 'Klasör', birincil: true }]);
  if (!c || c === 'iptal') return;
  const [y] = c === 'zip'
    ? await api.dosya.ac({ baslik: 'Resim zip dosyası', filtre: [{ name: 'Zip', extensions: ['zip'] }] })
    : await api.dosya.ac({ baslik: 'Hazır resim klasörü', ozellik: ['openDirectory'] });
  if (!y) return;
  $('#hazirKlasor').value = y;
  $$('input[name="kaynak"]').forEach((r) => { r.checked = r.value === 'klasor'; });
  kaynakDegisti();
  try {
    const r = await motor('klasor_tara', { yol: y }, { ad: 'Klasör taranıyor' });
    log(`${r.kategoriler.length} klasör, ${r.urunSayisi} ürün resmi bulundu.`);
  } catch { /* */ }
  adimaGit('cikti');
};

// ------------------------------------------------------------------ 2) liste
async function listeyiYenile() {
  const metin = $('#metin').value;
  oturumKaydetG();
  try {
    const r = await motor('ayristir', { metin }, { sessiz: true });
    D.kategoriler = r.kategoriler; D.odeme = r.odeme; D.basliksiz = r.basliksiz;
  } catch { D.kategoriler = []; D.odeme = []; D.basliksiz = false; }
  $('#basliksiz').hidden = !D.basliksiz;
  onizlemeCiz();
  durumlariGuncelle();
}
const listeyiYenileG = gecikmeli(listeyiYenile, 300);
$('#metin').addEventListener('input', listeyiYenileG);

function onizlemeCiz() {
  const k = $('#onizleme');
  if (!D.kategoriler.length) {
    k.innerHTML = '<p class="bos">Liste boş. Menüyü okut, yazılı listeyi aktar ya da buraya yapıştır.</p>';
    return;
  }
  const parca = [];
  for (const kat of D.kategoriler) {
    const yol = kat.yol.split('/');
    parca.push(`<div class="on-kat"><h3><span>${kacis(yol[0])}${yol.length > 1 ? ` <span class="on-yol">/ ${kacis(yol.slice(1).join(' / '))}</span>` : ''}</span><small>${kat.urunler.length} ürün</small></h3>`);
    for (const u of kat.urunler) {
      parca.push(`<div class="on-urun"><span>${kacis(u.ad)}</span><span class="fiyat${u.fiyat ? '' : ' yok'}">${u.fiyat ? yaziSayi(u.fiyat) + ' ₺' : 'fiyat yok'}</span>`);
      if (u.porsiyonlar.length) parca.push(`<div class="porsiyonlar">${u.porsiyonlar.map((p) => `<span>${kacis(p.ad)}${p.fiyat ? ' ' + yaziSayi(p.fiyat) + ' ₺' : ''}</span>`).join('')}</div>`);
      parca.push('</div>');
    }
    parca.push('</div>');
  }
  const odemeAd = { NAKIT: 'Nakit', KREDIKARTI: 'Kredi kartı', SODEXO: 'Sodexo / Pluxee', MULTINET: 'Multinet', SMARTICKET: 'Ticket / Edenred', SETCARD: 'Setcard', METROPOL: 'Metropol', PAYEKART: 'Paye', TOKENFLEX: 'Tokenflex', WINWIN: 'Win Win', YEMEKMATIK: 'Yemekmatik', CIOCARD: 'CIO Card', ENCARD: 'En Kart', TEBCARD: 'TEB Kart', BISTRACARD: 'Bistra', MAXIMACARD: 'Maxima', ADVANTAGE: 'Advantage', MAXIMUM: 'Maximum' };
  parca.push(`<div class="odeme-satiri">Seçilecek ödeme tipleri: <span class="etiket">Nakit</span><span class="etiket">Kredi kartı</span>${D.odeme.filter((x) => x !== 'NAKIT' && x !== 'KREDIKARTI').map((x) => `<span class="etiket">${kacis(odemeAd[x] || x)}</span>`).join('')}</div>`);
  k.innerHTML = parca.join('');
}

$('#btn-siniflandir').onclick = async () => {
  try {
    const r = await motor('siniflandir', { metin: $('#metin').value, saglayici: saglayici() }, { ad: 'Kategorilere ayrılıyor' });
    $('#metin').value = r.metin;
    log(r.yontem === 'yapay' ? 'Yapay zekâ ile kategorilere ayrıldı.' : 'Yerleşik sınıflandırıcı ile kategorilere ayrıldı.');
    await listeyiYenile();
  } catch { /* */ }
};
$('#btn-metin-temizle').onclick = async () => {
  if (!$('#metin').value.trim()) return;
  if (await sor('Ürün listesi silinsin mi?', [{ deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'evet', yazi: 'Sil', birincil: true }]) !== 'evet') return;
  $('#metin').value = ''; D.kirpmalar = {};
  listeyiYenile();
};
$('#btn-txt-kaydet').onclick = async () => {
  const y = await api.dosya.kaydetSec({ baslik: 'Listeyi kaydet', yol: await api.yol.birlestir(await firmaKlasoru(), 'liste.txt'), filtre: [{ name: 'Metin', extensions: ['txt'] }] });
  if (!y) return;
  try { await api.dosya.metinYaz(y, $('#metin').value); log('Liste kaydedildi: ' + y); } catch (e) { log('HATA: Liste kaydedilemedi: ' + e.message); }
};
$('#btn-excel-yaz').onclick = async () => {
  if (!D.kategoriler.length) return;
  const firma = await firmaKlasoru();
  const y = await api.dosya.kaydetSec({ baslik: 'Menüyü Excel olarak kaydet', yol: await api.yol.birlestir(firma, 'menu.xlsx'), filtre: [{ name: 'Excel', extensions: ['xlsx'] }] });
  if (!y) return;
  try { await motor('excel_yaz', { metin: $('#metin').value, resimKok: D.ayar.cikti, hedef: y, firma: firmaAdi() }, { ad: 'Excel yazılıyor' }); } catch { /* */ }
};
$('#btn-resime-gec').onclick = () => adimaGit('resim');

// ------------------------------------------------------------------ 3) resimler
function kartAnahtar(yol, ad) { return yol + '/' + ad; }
const durumYazi = { arsiv: 'ürün arşivinden', vt: 'veritabanından', yerel: 'kendi arşivinden', var: 'hazır', indi: 'internetten', yedek: 'bulunamadı, adı yazılı kart', yok: 'bulunamadı', brosur: 'broşürden kesildi', bekliyor: 'sırada', elle: 'elle seçildi' };

const resimIniyor = () => [...D.isler.values()].some((a) => a.startsWith('Resim'));

async function galeriYukle() {
  if (!D.ayar.cikti) return;
  try {
    const r = await motor('galeri', { metin: $('#metin').value, cikti: D.ayar.cikti }, { sessiz: true });
    for (const k of r.kategoriler)
      for (const u of k.urunler) {
        const a = kartAnahtar(k.yol, u.ad);
        const eski = D.galeri.get(a);
        // İndirme sürerken resim, motor kütüphaneye baktıktan hemen sonra konmuş olabilir: bilinen resim silinmez
        const resim = u.resim || (resimIniyor() && eski?.resim) || null;
        D.galeri.set(a, { durum: resim ? (eski?.durum && eski.durum !== 'bekliyor' ? eski.durum : 'var') : (eski?.durum || 'bekliyor'), resim });
      }
    galeriCiz(r.kategoriler);
  } catch { galeriCiz([]); }
  durumlariGuncelle();
}

// Kategorisiz liste indirme başlarken kategorilere ayrılır; kartlar da yeni kategorilerle çizilmezse konan resimler iş bitene kadar görünmez
function kartlariEsitle() {
  const cizili = new Set($$('.urun-kart').map((k) => k.dataset.anahtar));
  if (D.adim === 'resim' && D.kategoriler.some((k) => k.urunler.some((u) => !cizili.has(kartAnahtar(k.yol, u.ad))))) galeriYukle();
}

function galeriCiz(kategoriler) {
  const g = $('#galeri');
  if (!kategoriler.length) {
    g.innerHTML = '<p class="ipucu">Önce ürün listesini hazırla.</p>';
    return;
  }
  g.innerHTML = '';
  for (const k of kategoriler) {
    const b = document.createElement('section');
    b.className = 'galeri-kat';
    const resimli = k.urunler.filter((u) => D.galeri.get(kartAnahtar(k.yol, u.ad))?.resim).length;
    b.innerHTML = `<h3>${kacis(k.yol.split('/').join(' / '))} <small>${resimli}/${k.urunler.length}</small></h3><div class="izgara"></div>`;
    const iz = $('.izgara', b);
    for (const u of k.urunler) iz.appendChild(kartYap(k.yol, u));
    g.appendChild(b);
  }
}

function kartYap(yol, u) {
  const a = kartAnahtar(yol, u.ad);
  const d = D.galeri.get(a) || { durum: 'bekliyor' };
  const kart = document.createElement('article');
  kart.className = 'urun-kart';
  kart.dataset.anahtar = a;
  kart.dataset.durum = d.durum;
  kart.innerHTML = `<div class="gorsel">${d.resim ? `<img alt="" src="${resimUrl(d.resim)}">` : '<span class="yok">resim yok</span>'}</div>
    <div class="ad">${kacis(u.ad)}</div><div class="durum">${durumYazi[d.durum] || ''}</div>
    <div class="eylem"><button data-e="yenile">Farklı resim</button><button data-e="sec">Dosya seç</button></div>`;
  $('[data-e="yenile"]', kart).onclick = () => resimYenile(yol, u, kart);
  $('[data-e="sec"]', kart).onclick = async () => {
    const [f] = await api.dosya.ac({ baslik: u.ad + ' için resim', yol: D.ayar.yerelArsiv || undefined, filtre: [{ name: 'Resim', extensions: ['jpg', 'jpeg', 'png', 'webp', 'bmp', 'gif'] }] });
    if (f) resimAyarla(yol, u, kart, f);
  };
  kart.addEventListener('dragover', (e) => { e.preventDefault(); kart.classList.add('uzerinde'); });
  kart.addEventListener('dragleave', () => kart.classList.remove('uzerinde'));
  kart.addEventListener('drop', (e) => {
    e.preventDefault(); e.stopPropagation();
    kart.classList.remove('uzerinde');
    const f = e.dataTransfer.files[0];
    if (f) resimAyarla(yol, u, kart, api.dosya.yolu(f));
  });
  return kart;
}

function kartGuncelle(a, durum, resim) {
  D.galeri.set(a, { durum, resim });
  const kart = $$('.urun-kart').find((k) => k.dataset.anahtar === a);
  if (!kart) return;
  kart.classList.remove('calisiyor');
  kart.dataset.durum = durum;
  $('.gorsel', kart).innerHTML = resim ? `<img alt="" src="${resimUrl(resim)}">` : '<span class="yok">resim yok</span>';
  $('.durum', kart).textContent = durumYazi[durum] || '';
  const kat = kart.closest('.galeri-kat');
  if (kat) {
    const kartlar = $$('.urun-kart', kat);
    $('h3 small', kat).textContent = `${kartlar.filter((k) => D.galeri.get(k.dataset.anahtar)?.resim).length}/${kartlar.length}`;
  }
  durumlariGuncelle();
}

async function resimYenile(yol, u, kart) {
  kart.classList.add('calisiyor');
  try {
    const r = await motor('resim_yenile', { cikti: D.ayar.cikti, yol, ad: u.ad, arama: u.arama, metin: $('#metin').value, ek: $('#ek').value, klasorArama: $('#klasorArama').checked, yerelArsiv: D.ayar.yerelArsiv || '', resimKontrol: $('#resimKontrol').checked, saglayici: saglayici(), vtDosyalar: vtDosyalari() });
    if (!['yok', 'yedek'].includes(r.durum)) D.elle.add(kartAnahtar(yol, u.ad));
    kartGuncelle(kartAnahtar(yol, u.ad), r.durum === 'yok' ? D.galeri.get(kartAnahtar(yol, u.ad))?.durum || 'yok' : r.durum, r.resim);
  } catch { kart.classList.remove('calisiyor'); }
}
async function resimAyarla(yol, u, kart, dosya) {
  kart.classList.add('calisiyor');
  try {
    const r = await motor('resim_ayarla', { cikti: D.ayar.cikti, yol, ad: u.ad, dosya });
    D.elle.add(kartAnahtar(yol, u.ad));
    kartGuncelle(kartAnahtar(yol, u.ad), 'elle', r.resim);
  } catch { kart.classList.remove('calisiyor'); }
}

function urunOlayi(o) {
  const a = kartAnahtar(o.yol, o.ad);
  kartGuncelle(a, o.durum, o.resim);
  $('#ilerleme').hidden = false;
  $('#ilerleme-cubuk').style.width = `${Math.round((o.sira / o.toplam) * 100)}%`;
  $('#ilerleme-yazi').textContent = `${o.sira} / ${o.toplam}`;
  const sonraki = $$('.urun-kart').find((k) => k.dataset.durum === 'bekliyor');
  sonraki?.classList.add('calisiyor');
}

for (const id of ['adet', 'ek', 'klasorArama', 'otomatikCikti', 'resimKontrol', 'arsivResim', 'vtResim']) {
  $('#' + id).addEventListener('change', () => {
    const e = $('#' + id);
    ayarKaydet({ [id]: e.type === 'checkbox' ? e.checked : e.type === 'number' ? Math.max(1, Math.min(10, +e.value || 1)) : e.value });
  });
}

// Ürün arşivi (resim kütüphanesi) her indirmede büyür: kaç resim olduğu seçeneğin yanında görünür
async function arsivGoster() {
  try {
    const { sayi } = await motor('arsiv_say', { cikti: D.ayar.cikti }, { sessiz: true });
    $('#arsiv-durum').textContent = sayi ? `(${sayi.toLocaleString('tr-TR')} resim)` : '(henüz boş)';
  } catch { $('#arsiv-durum').textContent = ''; }
}

// ------------------------------------------------------------------ veritabanındaki resimler
// Müşterinin SQL yedeği, Satış yedeği ya da Pro veritabanında ürünün resmi varsa internette aramadan o kullanılır.
// Öncelik: bu firma için elle eklenen dosyalar, sonra seçili çıktı türünün kaynak dosyası. Seçenek kapalıysa null.
function vtDosyalari() {
  if (!$('#vtResim').checked) return null;
  const a = D.ayar;
  const kaynak = a.ciktiModu === 'pro' ? a.proDb : a.ciktiModu === 'satis' ? a.satisSql : a.sql;
  return [...new Set([...D.vtEk.map((x) => x.yol), kaynak].filter(Boolean))];
}
const elleKonanlar = () => [...D.elle];
function vtOku(vtDosyalar) {
  return motor('db_resimleri', { vtDosyalar, metin: $('#metin').value, cikti: D.ayar.cikti || '', elle: elleKonanlar() }, { ad: 'Veritabanındaki resimler okunuyor' });
}
function vtEkGoster(mesaj) {
  const n = D.vtEk.reduce((t, x) => t + x.adet, 0);
  $('#vt-resim-durum').textContent = mesaj || (n ? `${D.vtEk.map((x) => x.yol.split(/[\\/]/).pop()).join(', ')}: ${n} ürün resmi` : '');
  $('#btn-vt-kaldir').hidden = !D.vtEk.length;
}
$('#vtResim').addEventListener('change', () => { D.vtKarar = null; });
$('#btn-vt-kaldir').onclick = () => { D.vtEk = []; D.vtKarar = null; vtEkGoster(); };
$('#btn-vt-resim').onclick = async () => {
  const secilen = await api.dosya.ac({
    baslik: 'Resimleri alınacak SQL yedeği ya da Pro veritabanı', ozellik: ['openFile', 'multiSelections'],
    filtre: [{ name: 'SQL yedeği / Pro veritabanı', extensions: ['sql', 'db'] }, { name: 'Hepsi', extensions: ['*'] }],
  });
  if (!secilen?.length) return;
  try {
    const r = await vtOku(secilen);
    const dolu = r.dosyalar.filter((x) => x.adet > 0);
    const eksik = r.dosyalar.reduce((t, x) => t + x.dosyasiYok, 0);
    if (!dolu.length) {
      vtEkGoster(eksik ? 'Resim dosyaları bulunamadı: product-images klasörünü .db dosyasının yanına kopyala.' : 'Seçilen dosyada ürün resmi bulunamadı.');
      return;
    }
    const yeni = new Set(dolu.map((x) => x.yol));
    D.vtEk = [...dolu.map((x) => ({ yol: x.yol, adet: x.adet })), ...D.vtEk.filter((x) => !yeni.has(x.yol))];
    D.vtKarar = null;
    if (!$('#vtResim').checked) { $('#vtResim').checked = true; ayarKaydet({ vtResim: true }); }
    vtEkGoster();
    log(`Veritabanından ${dolu.reduce((t, x) => t + x.adet, 0)} ürün resmi okundu` + (D.kategoriler.length ? `, listendeki ${r.eslesen} ürünle eşleşiyor.` : '.') + ' "Resimleri indir" deyince kullanılacak.');
  } catch { /* hata günlüğe yazıldı */ }
};
// İndirmeden önce: veritabanında resmi olup kütüphanede de başka resmi olan ürünlerde hangisi kullanılacak? (Bir kez sorulur.)
// Dönen: motora gidecek alanlar; null → kullanıcı vazgeçti.
async function vtHazirla() {
  const vtDosyalar = vtDosyalari();
  if (!vtDosyalar?.length) return { vtDosyalar };
  let r;
  try { r = await vtOku(vtDosyalar); } catch (e) { if (e.kod === 'iptal') return null; return {}; }
  if (!r.cakisan || $('#yenile').checked) return { vtDosyalar };
  if (D.vtKarar?.kimlik !== r.kimlik) {
    const c = await sor(`Seçili veritabanında, listendeki ${r.eslesen} ürünün kendi resmi var.\n\n`
      + (r.cakisan > 0 ? `Bunların ${r.cakisan} tanesinin kütüphanede de başka bir resmi var (${r.ornek.join(', ')}${r.cakisan > r.ornek.length ? '…' : ''}). Bu ürünlerde hangisi kullanılsın?`
        : 'Kütüphanede zaten resmi olan ürünlerde hangisi kullanılsın?'),
    [{ deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'kutuphane', yazi: 'Kütüphanedekiler kalsın' }, { deger: 'vt', yazi: 'Veritabanındakiler', birincil: true }]);
    if (c !== 'vt' && c !== 'kutuphane') return null;
    D.vtKarar = { kimlik: r.kimlik, ustune: c === 'vt' };
  }
  return { vtDosyalar, vtUstune: D.vtKarar.ustune, elle: elleKonanlar() };
}

$('#btn-indir').onclick = async () => {
  if (!D.kategoriler.length) { log('Önce ürün listesini hazırla.'); adimaGit('liste'); return; }
  const vt = await vtHazirla();
  if (!vt) return;
  if (D.basliksiz) log('Liste kategorisiz; önce kategorilere ayrılacak.');
  $('#ilerleme').hidden = false;
  $('#ilerleme-cubuk').style.width = '0%';
  $('#ilerleme-yazi').textContent = 'başlıyor';
  if ($('#yenile').checked) for (const [a, d] of D.galeri) D.galeri.set(a, { ...d, durum: 'bekliyor' });
  await galeriYukle();
  $$('.urun-kart').find((k) => k.dataset.durum === 'bekliyor')?.classList.add('calisiyor');
  try {
    const r = await motor('indir', {
      metin: $('#metin').value, cikti: D.ayar.cikti, adet: +$('#adet').value || 1, ek: $('#ek').value,
      klasorArama: $('#klasorArama').checked, yenile: $('#yenile').checked, kirpmalar: D.kirpmalar, saglayici: saglayici(), yerelArsiv: D.ayar.yerelArsiv || '', resimKontrol: $('#resimKontrol').checked,
      arsivden: $('#arsivResim').checked, elle: elleKonanlar(), ...vt,
    }, { ad: 'Resimler indiriliyor' });
    $('#metin').value = r.metin;
    if ($('#yenile').checked) D.elle.clear();          // hepsi yeniden indirildi: elle seçilenler de değişti
    $('#yenile').checked = false;
    await listeyiYenile();
    await galeriYukle();
    $('#ilerleme-yazi').textContent = ['bitti', r.arsivden && `${r.arsivden} resim ürün arşivinden`,
      r.basarisiz.length && `${r.basarisiz.length} ürünün resmi bulunamadı`].filter(Boolean).join(', ');
    if ($('#otomatikCikti').checked && ({ pro: D.ayar.proDb, satis: D.ayar.satisSql }[D.ayar.ciktiModu] ?? D.ayar.sql)) {
      log('');
      await ciktiOlustur();
    }
  } catch {
    $$('.urun-kart.calisiyor').forEach((k) => k.classList.remove('calisiyor'));
    $('#ilerleme-yazi').textContent = 'durdu';
  }
  arsivGoster();
};
$('#btn-kutuphane').onclick = () => api.dosya.goster(D.ayar.cikti);

// ------------------------------------------------------------------ 4) çıktı
function firmaAdi() { return guvenliAd($('#firma').value); }
// İki klasör: firma ARŞİVİ (Firmalar\<firma>, uygulamanın kendi kopyası, şifreli) ve TESLİM klasörü
// (Teslim\<firma>, müşteriye götürülecek düz çıktı).
async function firmaKlasoru() { return api.yol.birlestir(D.ayar.firmalar, await firmaAdiBul()); }
async function teslimKlasoru() { return api.yol.birlestir(D.ayar.teslim || D.ayar.firmalar, await firmaAdiBul()); }
// Canlı Pro veritabanı hiçbir zaman; seçili müşteri SQL yedekleri temizlikte hiçbir zaman listelenmez.
function korunanYollar() {
  return { canli: [D.ayar.proDb].filter(Boolean), kaynak: [D.ayar.sql, D.ayar.satisSql].filter(Boolean) };
}
async function firmaAdiBul() {
  let ad = firmaAdi();
  if (!ad) {
    try {
      const r = await motor('firma_adi', D.ayar.ciktiModu === 'pro' ? { pro: D.ayar.proDb } : { sql: D.ayar.ciktiModu === 'satis' ? D.ayar.satisSql : D.ayar.sql }, { sessiz: true });
      ad = guvenliAd(r.ad);
      if (ad) { $('#firma').value = ad; oturumKaydetG(); }
    } catch { /* */ }
  }
  return ad || 'Firmasiz';
}

function modGoster() {
  const mod = ['pro', 'satis'].includes(D.ayar.ciktiModu) ? D.ayar.ciktiModu : 'sql';
  for (const b of $$('[data-mod]')) b.setAttribute('aria-checked', String(b.dataset.mod === mod));
  for (const e of $$('[data-mod-alan]')) e.hidden = e.dataset.modAlan !== mod;
  $('#btn-olustur').textContent = mod === 'pro' ? 'Pro veritabanını oluştur' : mod === 'satis' ? 'Satış SQL\'ini oluştur' : 'SQL oluştur';
  $('#b-cikti').textContent = D.ciktiOk ? 'oluşturuldu' : mod === 'pro' ? 'SiparişMatik Pro' : mod === 'satis' ? 'SiparişMatik Satış' : 'SiparişMatik .sql';
  $('#kdv').closest('label').hidden = mod === 'satis';
}
for (const b of $$('[data-mod]')) b.onclick = () => { ayarKaydet({ ciktiModu: b.dataset.mod }); modGoster(); };

const ciktiAlanlari = ['sql', 'satisSql', 'proDb', 'proKullanici', 'proOpsiyonlar', 'proIcecekOpsiyon', 'proDemoTemizle', 'fiyat', 'kdv', 'seviye'];
for (const id of ciktiAlanlari) {
  $('#' + id).addEventListener('change', () => {
    const e = $('#' + id);
    ayarKaydet({ [id]: e.type === 'checkbox' ? e.checked : id === 'seviye' ? +e.value : e.value });
  });
}
$('#btn-sql-sec').onclick = async () => {
  const [y] = await api.dosya.ac({ baslik: 'SQL yedeği', yol: D.ayar.sql || undefined, filtre: [{ name: 'SQL', extensions: ['sql'] }, { name: 'Hepsi', extensions: ['*'] }] });
  if (y) { $('#sql').value = y; ayarKaydet({ sql: y }); }
};
$('#btn-satis-sec').onclick = async () => {
  const [y] = await api.dosya.ac({ baslik: 'Satış programının SQL yedeği', yol: D.ayar.satisSql || undefined, filtre: [{ name: 'SQL', extensions: ['sql'] }, { name: 'Hepsi', extensions: ['*'] }] });
  if (y) { $('#satisSql').value = y; ayarKaydet({ satisSql: y }); }
};
$('#btn-pro-sec').onclick = async () => {
  const [y] = await api.dosya.ac({ baslik: "Pro'nun siparismatik.db dosyası (AppData\\Roaming\\siparismatik-pro)", filtre: [{ name: 'Pro veritabanı', extensions: ['db'] }, { name: 'Hepsi', extensions: ['*'] }] });
  if (y) { $('#proDb').value = y; ayarKaydet({ proDb: y }); }
};
function kaynakDegisti() { $('#klasor-alan').hidden = $('input[name="kaynak"]:checked').value !== 'klasor'; }
$$('input[name="kaynak"]').forEach((r) => r.addEventListener('change', kaynakDegisti));
$('#btn-klasor-sec').onclick = async () => { const [y] = await api.dosya.ac({ baslik: 'Hazır resim klasörü', ozellik: ['openDirectory'] }); if (y) $('#hazirKlasor').value = y; };
$('#btn-zip-sec').onclick = async () => { const [y] = await api.dosya.ac({ baslik: 'Resim zip dosyası', filtre: [{ name: 'Zip', extensions: ['zip'] }] }); if (y) $('#hazirKlasor').value = y; };

async function ciktiOlustur() {
  const pro = D.ayar.ciktiModu === 'pro', satis = D.ayar.ciktiModu === 'satis';
  const kaynak = pro ? $('#proDb').value.trim() : satis ? $('#satisSql').value.trim() : $('#sql').value.trim();
  // Kaynak, önceki sürümden kalıp şifrelenmişse (.enc) motor onu geçici olarak çözer
  if (!kaynak || !((await api.dosya.var(kaynak)) || (await api.dosya.var(kaynak + '.enc')))) {
    log(pro ? "Önce Pro'nun siparismatik.db dosyasını seç (yeni kurulumun AppData\\Roaming\\siparismatik-pro klasöründen)." : satis ? 'Önce satış programının SQL yedeğini seç.' : 'Önce müşterinin SQL yedeğini seç.');
    adimaGit('cikti');
    sonucGoster({ hata: pro ? 'Pro veritabanı seçilmedi.' : 'SQL yedeği seçilmedi.' });
    return;
  }
  const klasorModu = $('input[name="kaynak"]:checked').value === 'klasor';
  const hazir = $('#hazirKlasor').value.trim();
  if (klasorModu && !hazir) { sonucGoster({ hata: 'Hazır resim klasörü ya da zip seçilmedi.' }); return; }
  if (!klasorModu && !D.kategoriler.length) { sonucGoster({ hata: 'Ürün listesi boş.' }); return; }
  const firma = await firmaKlasoru();
  const teslim = await teslimKlasoru();
  const kaynakAd = (await api.yol.ad(kaynak)).replace(/\.enc$/i, '');
  const ortak = {
    metin: $('#metin').value, resimKok: D.ayar.cikti, klasor: klasorModu ? hazir : '',
    fiyat: $('#fiyat').value, kdv: $('#kdv').value, seviye: +$('#seviye').value, firma: firma.split(/[\\/]/).pop(),
    arsiv: firma, firmalar: D.ayar.firmalar,
  };
  try {
    let r;
    if (pro) {
      r = await motor('pro', { ...ortak, db: kaynak, hedef: teslim, kullanici: $('#proKullanici').value, opsiyonlar: $('#proOpsiyonlar').value,
        icecekOpsiyon: $('#proIcecekOpsiyon').checked, demoTemizle: $('#proDemoTemizle').checked }, { ad: 'Pro veritabanı yazılıyor' });
    } else if (satis) {
      r = await motor('satis', { ...ortak, dump: kaynak, hedef: await api.yol.birlestir(teslim, kaynakAd) }, { ad: 'Satış SQL\'i yazılıyor' });
    } else {
      r = await motor('sql', { ...ortak, dump: kaynak, hedef: await api.yol.birlestir(teslim, kaynakAd), sutunlar: D.ayar.sutunlar }, { ad: 'SQL yazılıyor' });
    }
    D.ciktiOk = true;
    sonucGoster({ ...r, pro, firma });
  } catch (e) { sonucGoster({ hata: e.message }); }
  modGoster();
  durumlariGuncelle();
}
$('#btn-olustur').onclick = ciktiOlustur;

function sonucGoster(r) {
  const s = $('#sonuc');
  s.className = 'sonuc ' + (r.hata ? 'hatali' : 'basarili');
  if (r.hata) { s.innerHTML = `<h2>Oluşturulamadı</h2><p>${kacis(r.hata)}</p>`; return; }
  s.innerHTML = `<h2>${r.pro ? 'Pro veritabanı hazır' : 'SQL hazır'}</h2>
    <dl><dt>Kategori</dt><dd>${r.kategori}</dd><dt>Ürün</dt><dd>${r.urun}</dd><dt>Dosya</dt><dd>${kacis(r.hedef)}</dd></dl>
    <p class="ipucu">Teslim kopyası düz; uygulamanın firma arşivindeki kopyası şifreli ve ${kacis(String(D.ayar.kvkkGun || 15))} gün sonra kişisel verileri imha edilir (KVKK).</p>
    ${r.eksik.length ? `<p class="eksik">Resmi olmayan ${r.eksik.length} ürün: ${kacis(r.eksik.join(', '))}</p>` : '<p class="eksik">Tüm ürünlerin resmi var.</p>'}
    ${r.pro ? `<p class="ipucu">Kurulum: Pro'yu kapat, AppData\\Roaming\\siparismatik-pro içindeki siparismatik.db, -wal ve -shm dosyalarını yedeğe al, bu siparismatik.db'yi ve product-images klasörünü oraya kopyala, Pro'yu aç.</p>` : ''}
    <div class="sira"><button class="birincil" id="btn-sonuc-ac">Klasörü aç</button></div>`;
  $('#btn-sonuc-ac').onclick = () => api.dosya.goster(r.pro ? r.hedef : r.hedef);
}

$('#btn-demo-temizle').onclick = async () => {
  const [y] = await api.dosya.ac({ baslik: 'Temizlenecek siparismatik.db (Pro KAPALI olmalı)', filtre: [{ name: 'Pro veritabanı', extensions: ['db'] }] });
  if (!y) return;
  const c = await sor('SiparişMatik Pro kapalı mı?\n\nÖrnek siparişler, müşteriler, e-fatura firmaları, kullanıcılar ve yazıcılar silinecek. Yönetici hesabına dokunulmaz. Önce yedek alınır.',
    [{ deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'evet', yazi: 'Demo verilerini sil', birincil: true }]);
  if (c !== 'evet') return;
  try { await motor('pro_demo_temizle', { db: y }, { ad: 'Demo veriler siliniyor' }); } catch { /* */ }
};

// ------------------------------------------------------------------ ayarlar
async function ayarKaydet(yeni) { D.ayar = await api.ayar.kaydet(yeni); }

function ayarlariFormaYaz() {
  const a = D.ayar;
  for (const id of ['geminiAnahtar', 'groqAnahtar', 'nvidiaAnahtar', 'mistralAnahtar', 'model', 'ollamaModel', 'cikti', 'firmalar', 'teslim', 'yerelArsiv']) $('#' + id).value = a[id] || '';
  for (const b of $$('[data-saglayici]')) b.setAttribute('aria-checked', String(b.dataset.saglayici === (a.saglayici || 'gemini')));
  for (const b of $$('[data-tema]')) b.setAttribute('aria-checked', String(b.dataset.tema === (a.tema || 'sistem')));
  $('#veritabani').checked = a.veritabani !== false;
}
function ayarlariAc(uyari) {
  ayarlariFormaYaz();
  logGunleriniDoldur();
  motor('vt_durum', {}, { sessiz: true }).then(vtGoster).catch(() => {});
  $('#ayar-uyari').hidden = !uyari;
  $('#ayar-uyari').textContent = uyari || '';
  $('#ayarlar').showModal();
  if (uyari) $('#geminiAnahtar').focus();
}
$('#btn-ayarlar').onclick = () => ayarlariAc();
for (const b of $$('[data-saglayici]')) b.onclick = () => $$('[data-saglayici]').forEach((x) => x.setAttribute('aria-checked', String(x === b)));
for (const b of $$('[data-tema]')) b.onclick = () => {
  $$('[data-tema]').forEach((x) => x.setAttribute('aria-checked', String(x === b)));
  temaUygula(b.dataset.tema);
};
for (const b of $$('[data-klasor-sec]')) b.onclick = async () => {
  const [y] = await api.dosya.ac({ baslik: 'Klasör seç', ozellik: ['openDirectory', 'createDirectory'] });
  if (y) $('#' + b.dataset.klasorSec).value = y;
};
$('#ayarlar').addEventListener('close', async () => {
  if ($('#ayarlar').returnValue !== 'kaydet') { temaUygula(D.ayar.tema); return; }
  const yeni = {};
  for (const id of ['geminiAnahtar', 'groqAnahtar', 'nvidiaAnahtar', 'mistralAnahtar', 'model', 'ollamaModel', 'cikti', 'firmalar', 'teslim', 'yerelArsiv']) yeni[id] = $('#' + id).value.trim();
  yeni.saglayici = $('[data-saglayici][aria-checked="true"]')?.dataset.saglayici || 'gemini';
  yeni.tema = $('[data-tema][aria-checked="true"]')?.dataset.tema || 'sistem';
  yeni.veritabani = $('#veritabani').checked;
  const vtDegisti = yeni.veritabani !== (D.ayar.veritabani !== false);
  await ayarKaydet(yeni);
  log('Ayarlar kaydedildi.');
  if (vtDegisti) motor('vt_baslat', { kullan: yeni.veritabani, indir: true }, { sessiz: true }).then(vtGoster).catch((e) => log('Uyarı: veritabanı: ' + e.message));
  galeriYukle();
});
$('#btn-eski-aktar').onclick = async () => {
  const r = await api.ayar.eskiAktar();
  if (!r) return;
  D.ayar = r.ayar;
  ayarlariFormaYaz();
  formuDoldur();
  log(`Eski sürümden ${r.sayi} ayar aktarıldı.`);
};
function temaUygula(t) {
  if (t === 'koyu') document.documentElement.dataset.tema = 'koyu';
  else if (t === 'acik') document.documentElement.dataset.tema = 'acik';
  else delete document.documentElement.dataset.tema;
  api.tema(t || 'sistem');
}

function formuDoldur() {
  const a = D.ayar;
  $('#adet').value = a.adet || 1;
  $('#ek').value = a.ek || '';
  $('#klasorArama').checked = !!a.klasorArama;
  $('#otomatikCikti').checked = a.otomatikCikti !== false;
  $('#resimKontrol').checked = a.resimKontrol !== false;
  $('#arsivResim').checked = a.arsivResim !== false;
  $('#vtResim').checked = a.vtResim !== false;
  for (const id of ['sql', 'satisSql', 'proDb', 'proKullanici', 'proOpsiyonlar']) $('#' + id).value = a[id] || '';
  $('#proIcecekOpsiyon').checked = !!a.proIcecekOpsiyon;
  $('#proDemoTemizle').checked = a.proDemoTemizle !== false;
  $('#fiyat').value = a.fiyat ?? 1;
  $('#kdv').value = a.kdv ?? 10;
  $('#seviye').value = String(a.seviye || 1);
  temaUygula(a.tema);
  modGoster();
}

// ------------------------------------------------------------------ güncelleme
api.guncelleme.olay((g) => {
  const k = $('#guncelleme');
  if (g.durum === 'kuruluyor') { oturumKaydet(); k.hidden = false; k.textContent = 'Kuruluyor… program kapanıp yeniden açılacak.'; return; }
  if (g.durum === 'iniyor') { k.hidden = false; k.innerHTML = `Yeni sürüm iniyor… %${g.yuzde}`; }
  else if (g.durum === 'var') { k.hidden = false; k.textContent = `v${g.surum} indiriliyor…`; log(`Yeni sürüm bulundu: v${g.surum}`); }
  else if (g.durum === 'hazir') {
    k.hidden = false;
    k.innerHTML = `<span>v${kacis(g.surum)} hazır</span><button class="birincil" id="btn-kur">Yeniden başlat ve kur</button>`;
    $('#btn-kur').onclick = async () => {
      if (D.isler.size && await sor('Süren bir işlem var. Yine de kapatılıp güncellensin mi?', [{ deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'evet', yazi: 'Güncelle', birincil: true }]) !== 'evet') return;
      oturumKaydet();
      api.guncelleme.kur();
    };
    if (g.notlar) log('Yenilikler:\n' + g.notlar);
  } else if (g.durum === 'guncel') $('#ayar-surum').textContent = 'Program güncel.';
  else if (g.durum === 'hata') $('#ayar-surum').textContent = 'Güncelleme denetlenemedi.';
});
$('#btn-guncelleme').onclick = async () => {
  $('#ayar-surum').textContent = 'Denetleniyor…';
  const r = await api.guncelleme.kontrol();
  if (r.durum === 'gelistirme') $('#ayar-surum').textContent = 'Geliştirme sürümünde güncelleme yok.';
  else if (r.durum === 'hata') $('#ayar-surum').textContent = 'Denetlenemedi: ' + r.mesaj;
};

// ------------------------------------------------------------------ müzik indirici
const M = { mod: 'parca', sira: [], calisiyor: false, gonderilen: [] };
const muzikModYazi = {
  parca: ['Şarkı adı ya da YouTube bağlantısı', 'Örn: Tarkan Kuzu Kuzu   (virgülle birden fazla yazılabilir)'],
  sanatci: ['Sanatçı', 'Örn: Tarkan   (virgülle birden fazla sanatçı)'],
  youtube: ['YouTube liste bağlantısı', 'https://www.youtube.com/playlist?list=…'],
  spotify: ['Spotify bağlantısı ya da şarkı listesi', 'https://open.spotify.com/playlist/…   ya da Spotify\'den kopyalanan şarkı adları (her satıra bir şarkı)'],
  top: ['', ''],
};
const muzikEtiket = { parca: 'parça', sanatci: 'sanatçı', youtube: 'YouTube', spotify: 'Spotify', top: 'Top 50' };
const muzikDurumYazi = { bekliyor: 'sırada', araniyor: 'aranıyor…', iniyor: 'iniyor', donusturuluyor: 'MP3 yapılıyor…', bitti: 'indi', atlandi: 'zaten var', hata: 'hata', iptal: 'durduruldu' };

function muzikFormu() {
  const a = D.ayar;
  $('#muzikKalite').value = String(a.muzikKalite || '320');
  $('#muzikAdet').value = a.muzikAdet || 100;
  $('#muzikUlke').value = a.muzikUlke || 'TR';
  $('#muzikSanatciKlasoru').checked = a.muzikSanatciKlasoru !== false;
  $('#muzikKlasor').value = a.muzikKlasor || '';
  muzikModGoster();
}
function muzikModGoster() {
  for (const b of $$('[data-muzik-mod]')) b.setAttribute('aria-checked', String(b.dataset.muzikMod === M.mod));
  for (const e of $$('[data-muzik-alan]')) e.hidden = e.dataset.muzikAlan !== M.mod;
  const [baslik, ipucu] = muzikModYazi[M.mod];
  $('#muzik-sorgu').closest('label').hidden = M.mod === 'top';
  $('#muzik-sorgu-baslik').textContent = baslik;
  $('#muzik-sorgu').placeholder = ipucu;
  $('#muzik-sorgu').rows = M.mod === 'spotify' ? 5 : 2;
  $('#muzik-not').textContent = M.mod === 'top' ? 'Seçili ülkenin bu haftaki en popüler 50 şarkısı sıraya eklenir.' : '';
}
for (const b of $$('[data-muzik-mod]')) b.onclick = () => { M.mod = b.dataset.muzikMod; muzikModGoster(); };
$('#muzikKalite').addEventListener('change', () => ayarKaydet({ muzikKalite: $('#muzikKalite').value }));
$('#muzikAdet').addEventListener('change', () => {
  const n = Math.max(10, Math.min(200, Math.round((+$('#muzikAdet').value || 100) / 10) * 10));
  $('#muzikAdet').value = n;
  ayarKaydet({ muzikAdet: n });
});
$('#muzikUlke').addEventListener('change', () => ayarKaydet({ muzikUlke: $('#muzikUlke').value }));
$('#muzikSanatciKlasoru').addEventListener('change', () => ayarKaydet({ muzikSanatciKlasoru: $('#muzikSanatciKlasoru').checked }));
$('#muzikKlasor').addEventListener('change', () => ayarKaydet({ muzikKlasor: $('#muzikKlasor').value.trim() }));
$('#btn-muzik-klasor-sec').onclick = async () => {
  const [y] = await api.dosya.ac({ baslik: 'Müziklerin indirileceği klasör', ozellik: ['openDirectory', 'createDirectory'] });
  if (y) { $('#muzikKlasor').value = y; ayarKaydet({ muzikKlasor: y }); }
};
$('#btn-muzik-klasor').onclick = () => api.dosya.goster($('#muzikKlasor').value.trim() || D.ayar.muzikKlasor);

function muzikSiraCiz() {
  const ol = $('#muzik-sira');
  if (!M.sira.length) {
    ol.innerHTML = '<li class="bos">Sıra boş. Yukarıdan mod seçip "Sıraya ekle"ye bas.</li>';
  } else {
    ol.innerHTML = M.sira.map((p, i) => `<li data-i="${i}" data-durum="${p.durum}">
      <span class="no">${i + 1}</span>
      <span class="ad" title="${kacis(p.mesaj || p.baslik || p.sorgu || p.url)}">${kacis(p.goster || (p.sanatci && p.baslik ? p.sanatci + ' - ' + p.baslik : p.baslik || p.sorgu || p.url))}<small>${kacis(muzikEtiket[p.mod] || '')}</small></span>
      <span class="durum">${kacis(muzikDurumYazi[p.durum] || p.durum)}${p.durum === 'iniyor' && p.yuzde != null ? ' %' + Math.round(p.yuzde) : ''}${p.durum === 'hata' && p.mesaj ? ': ' + kacis(p.mesaj.slice(0, 60)) : ''}</span>
      <span class="cubuk"><i style="width:${p.yuzde || 0}%"></i></span>
      <button title="Sıradan çıkar" aria-label="Sıradan çıkar" data-cikar="${i}" ${M.calisiyor ? 'disabled' : ''}>×</button></li>`).join('');
  }
  const bitti = M.sira.filter((p) => ['bitti', 'atlandi'].includes(p.durum)).length;
  $('#muzik-sira-ozet').textContent = M.sira.length ? `${M.sira.length} parça, ${bitti} tamam` : 'boş';
  $('#b-muzik').textContent = M.calisiyor ? `iniyor ${bitti}/${M.sira.length}` : M.sira.length ? `${M.sira.length} parça sırada` : "YouTube'dan MP3";
  $('#btn-muzik-baslat').disabled = M.calisiyor || !M.sira.some((p) => !['bitti', 'atlandi'].includes(p.durum));
  $('#btn-muzik-durdur').hidden = !M.calisiyor;
  $('#btn-muzik-sira-temizle').disabled = M.calisiyor;
}
$('#muzik-sira').addEventListener('click', (e) => {
  const i = e.target.closest('[data-cikar]')?.dataset.cikar;
  if (i == null || M.calisiyor) return;
  M.sira.splice(+i, 1);
  muzikSiraCiz();
});
// Tek satırın güncellenmesi (yüzlerce parçada tüm listeyi yeniden çizmemek için)
function muzikSatirGuncelle(i) {
  const li = $(`#muzik-sira li[data-i="${i}"]`);
  const p = M.sira[i];
  if (!li || !p) return muzikSiraCiz();
  li.dataset.durum = p.durum;
  if (p.goster) $('.ad', li).firstChild.textContent = p.goster;
  $('.durum', li).textContent = (muzikDurumYazi[p.durum] || p.durum) + (p.durum === 'iniyor' && p.yuzde != null ? ' %' + Math.round(p.yuzde) : '') + (p.durum === 'hata' && p.mesaj ? ': ' + p.mesaj.slice(0, 60) : '');
  $('.cubuk i', li).style.width = (p.yuzde || 0) + '%';
}

$('#btn-muzik-ekle').onclick = async () => {
  const sorgu = $('#muzik-sorgu').value.trim();
  if (!sorgu && M.mod !== 'top') { $('#muzik-sorgu').focus(); return; }
  try {
    const r = await motor('muzik_ara', { mod: M.mod, sorgu, adet: +$('#muzikAdet').value || 100, ulke: $('#muzikUlke').value },
      { ad: M.mod === 'parca' ? '' : 'Müzik aranıyor' });
    const yeni = r.parcalar.map((p) => ({ ...p, durum: 'bekliyor', yuzde: 0 }));
    M.sira.push(...yeni);
    $('#muzik-sorgu').value = '';
    if (M.mod !== 'parca') log(`${yeni.length} parça sıraya eklendi${r.baslik ? ` (${r.baslik})` : ''}.`);
    muzikSiraCiz();
  } catch { /* log'a yazıldı */ }
};
$('#muzik-sorgu').addEventListener('keydown', (e) => {
  if (e.key === 'Enter' && !e.shiftKey && M.mod !== 'spotify') { e.preventDefault(); $('#btn-muzik-ekle').click(); }
});
$('#btn-muzik-sira-temizle').onclick = () => { if (!M.calisiyor) { M.sira = []; muzikSiraCiz(); } };

$('#btn-muzik-baslat').onclick = async () => {
  if (M.calisiyor) return;
  if ($('#muzik-sorgu').value.trim() && M.mod !== 'top') await $('#btn-muzik-ekle').onclick();
  M.gonderilen = M.sira.map((p, i) => i).filter((i) => !['bitti', 'atlandi'].includes(M.sira[i].durum));
  if (!M.gonderilen.length) { log('Önce sıraya en az bir şey ekle.'); return; }
  for (const i of M.gonderilen) Object.assign(M.sira[i], { durum: 'bekliyor', yuzde: 0, mesaj: '' });
  M.calisiyor = true;
  $('#muzik-ilerleme').hidden = false;
  $('#muzik-cubuk').style.width = '0%';
  $('#muzik-ilerleme-yazi').textContent = 'başlıyor';
  muzikSiraCiz();
  try {
    // Arka plan işi: genel "meşgul" göstergesini kullanmaz, resim / SQL işleri bu sırada yapılabilir
    const r = await motor('muzik_indir', {
      parcalar: M.gonderilen.map((i) => { const { sorgu, url, baslik, sanatci, klasor, mod } = M.sira[i]; return { sorgu, url, baslik, sanatci, klasor, mod }; }),
      kalite: $('#muzikKalite').value, kok: $('#muzikKlasor').value.trim() || D.ayar.muzikKlasor, sanatciKlasoru: $('#muzikSanatciKlasoru').checked,
    });
    $('#muzik-ilerleme-yazi').textContent = r.iptal ? 'durduruldu' : `bitti: ${r.indi} indi, ${r.atlandi} zaten vardı${r.hatali ? `, ${r.hatali} hata` : ''}`;
    if (!r.iptal) $('#muzik-cubuk').style.width = '100%';
  } catch (e) {
    $('#muzik-ilerleme-yazi').textContent = 'durdu: ' + (e.message || '');
  } finally {
    for (const i of M.gonderilen) if (['bekliyor', 'araniyor', 'iniyor', 'donusturuluyor'].includes(M.sira[i]?.durum)) M.sira[i].durum = 'iptal';
    M.calisiyor = false;
    muzikSiraCiz();
  }
};
$('#btn-muzik-durdur').onclick = () => motor('muzik_iptal', {}, { sessiz: true }).catch(() => {});

api.motor.olay((o) => {
  if (o.olay !== 'muzik') return;
  if (o.tur === 'arac') {
    $('#muzik-ilerleme').hidden = false;
    $('#muzik-ilerleme-yazi').textContent = o.mesaj || '';
    if (o.yuzde != null) $('#muzik-cubuk').style.width = o.yuzde + '%';
    return;
  }
  const i = M.gonderilen[o.sira];
  const p = M.sira[i];
  if (!p) return;
  p.durum = o.durum;
  if (o.yuzde != null) p.yuzde = o.yuzde;
  if (o.mesaj) p.mesaj = o.mesaj;
  if (o.baslik) p.goster = o.baslik;
  muzikSatirGuncelle(i);
  const tamam = M.gonderilen.filter((j) => ['bitti', 'atlandi', 'hata'].includes(M.sira[j]?.durum)).length;
  $('#muzik-cubuk').style.width = `${Math.round(((tamam + (['iniyor', 'donusturuluyor'].includes(o.durum) ? (o.yuzde || 0) / 100 : 0)) / M.gonderilen.length) * 100)}%`;
  $('#muzik-ilerleme-yazi').textContent = `${tamam} / ${M.gonderilen.length}`;
  $('#b-muzik').textContent = `iniyor ${tamam}/${M.gonderilen.length}`;
});

// ------------------------------------------------------------------ temizlik
const T = { ogeler: [] };
const temizlikTur = { sql: 'SQL çıktısı', pro_db: 'Pro veritabanı kopyası', pro_resimler: 'Pro resim klasörü', excel: 'Excel', liste: 'Liste (.txt)', zip: 'Zip', dosya: 'Dosya', gecici_pdf: 'Geçici PDF sayfaları', gecici_zip: 'Açılmış zip (geçici)', gecici_db: 'Geçici veritabanı kopyası' };
const boyutYazi = (b) => b >= 1 << 30 ? (b / (1 << 30)).toLocaleString('tr-TR', { maximumFractionDigits: 1 }) + ' GB'
  : b >= 1 << 20 ? (b / (1 << 20)).toLocaleString('tr-TR', { maximumFractionDigits: 1 }) + ' MB'
  : b >= 1024 ? Math.round(b / 1024) + ' KB' : b + ' B';

async function temizlikTara() {
  try {
    const r = await motor('temizlik_tara', { firmalar: D.ayar.firmalar, cikti: D.ayar.cikti, ...korunanYollar() }, { sessiz: true });
    T.ogeler = r.ogeler.map((o) => ({ ...o, secili: false }));
  } catch (e) { T.ogeler = []; log('Temizlik taranamadı: ' + e.message); }
  temizlikCiz();
  kvkkTara();
}
function temizlikCiz() {
  const tb = $('#temizlik-liste');
  tb.innerHTML = T.ogeler.length ? T.ogeler.map((o, i) => `<tr>
      <td><input type="checkbox" data-t="${i}" ${o.secili ? 'checked' : ''} aria-label="Seç"></td>
      <td class="yol" title="${kacis(o.path)}">${kacis(o.path.split(/[\\/]/).pop())}</td>
      <td>${kacis(temizlikTur[o.tur] || o.tur)}</td><td>${kacis(o.firma || '—')}</td>
      <td class="sag">${boyutYazi(o.boyut)}</td><td>${kacis(o.tarih)}</td></tr>`).join('')
    : '<tr><td colspan="6" class="bos">Temizlenecek bir şey yok.</td></tr>';
  temizlikOzet();
}
function temizlikOzet() {
  const s = T.ogeler.filter((o) => o.secili);
  const toplam = T.ogeler.reduce((t, o) => t + o.boyut, 0);
  $('#temizlik-ozet').textContent = T.ogeler.length
    ? `${T.ogeler.length} öğe, ${boyutYazi(toplam)}` + (s.length ? ` · seçili ${s.length} öğe, ${boyutYazi(s.reduce((t, o) => t + o.boyut, 0))}` : '') : '';
  $('#temizlik-hepsi').checked = T.ogeler.length > 0 && s.length === T.ogeler.length;
  $('#temizlik-hepsi').indeterminate = s.length > 0 && s.length < T.ogeler.length;
  $('#btn-temizle').dataset.secim = s.length ? '1' : '0';
  $('#btn-temizle').disabled = !s.length || D.isler.size > 0;
  $('#b-temizlik').textContent = T.ogeler.length ? `${T.ogeler.length} öğe, ${boyutYazi(toplam)}` : 'önceki firmadan kalanlar';
}
$('#temizlik-liste').addEventListener('change', (e) => {
  const i = e.target.dataset.t;
  if (i == null) return;
  T.ogeler[+i].secili = e.target.checked;
  temizlikOzet();
});
$('#temizlik-hepsi').addEventListener('change', () => {
  for (const o of T.ogeler) o.secili = $('#temizlik-hepsi').checked;
  temizlikCiz();
});
$('#btn-temizlik-tara').onclick = temizlikTara;
$('#btn-yeni-firma').onclick = () => yeniFirma(null);
$('#btn-temizle').onclick = async () => {
  const s = T.ogeler.filter((o) => o.secili);
  if (!s.length) return;
  const firmalar = [...new Set(s.map((o) => o.firma).filter(Boolean))];
  const c = await sor(`${s.length} öğe (${boyutYazi(s.reduce((t, o) => t + o.boyut, 0))}) silinsin mi?` +
    (firmalar.length ? `\nFirmalar: ${firmalar.join(', ')}` : '') + '\nWindows\'ta Geri Dönüşüm Kutusu\'na gönderilir.',
  [{ deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'evet', yazi: 'Seçilenleri temizle', birincil: true }]);
  if (c !== 'evet') return;
  try {
    const r = await motor('temizlik_yap', { yollar: s.map((o) => o.path), firmalar: D.ayar.firmalar, cikti: D.ayar.cikti, ...korunanYollar() }, { ad: 'Temizleniyor' });
    log(`Temizlik bitti: ${r.silinen.length} öğe, ${boyutYazi(r.bosalan)}${r.hatali.length ? `; ${r.hatali.length} öğe silinemedi` : ''}.`);
  } catch { /* log'a yazıldı */ }
  temizlikTara();
};

// ------------------------------------------------------------------ KVKK: firma arşivleri
const K = { firmalar: [] };
const kvkkOrtak = () => ({ firmalar: D.ayar.firmalar, cikti: D.ayar.cikti, gun: kvkkGun(), ...korunanYollar() });
function kvkkGun() { return Math.max(1, Math.min(180, Math.round(+D.ayar.kvkkGun || 15))); }

async function kvkkTara() {
  try { K.firmalar = (await motor('kvkk_durum', kvkkOrtak(), { sessiz: true })).firmalar; } catch { K.firmalar = []; }
  kvkkCiz();
}
function kvkkCiz() {
  $('#kvkkGun').value = kvkkGun();
  $('#kvkk-liste').innerHTML = K.firmalar.length ? K.firmalar.map((f, i) => `<tr>
      <td class="yol" title="${kacis(f.klasor)}">${kacis(f.ad)}</td><td>${kacis(f.sonIs)}</td>
      <td>${f.imha ? 'imha edildi' : f.otomatik === false ? '<span title="Bu klasörü uygulama oluşturmadı: süresi dolsa da kendiliğinden şifrelenmez ve imha edilmez.">elle</span>' : f.kalanGun + ' gün'}</td>
      <td>${f.imha ? '—' : `${f.sifreli} şifreli${f.duz ? `, ${f.duz} düz` : ''}`}</td>
      <td class="sag">${f.imha ? '' : `<button class="hafif" data-kvkk="coz" data-i="${i}">Çözüp kaydet</button>
        <button class="hafif" data-kvkk="anonim" data-i="${i}">Anonim kopya oluştur</button>
        <button class="tehlike" data-kvkk="imha" data-i="${i}">Kişisel verileri hemen imha et</button>`}</td></tr>`).join('')
    : '<tr><td colspan="5" class="bos">Firma arşivi yok.</td></tr>';
  const dolan = K.firmalar.filter((f) => !f.imha && f.kalanGun <= 0).length;
  $('#btn-kvkk-suresi-dolan').textContent = dolan ? `Süresi dolanları şimdi imha et (${dolan})` : 'Süresi dolanları şimdi imha et';
  durumlariGuncelle();
}
$('#kvkkGun').addEventListener('change', async () => {
  const n = Math.max(1, Math.min(180, Math.round(+$('#kvkkGun').value || 15)));
  $('#kvkkGun').value = n;
  await ayarKaydet({ kvkkGun: n });
  kvkkTara();
});
// Geri dönüşsüz işlem: önce açık bir onay penceresi, sonra motor yalnızca onay kelimesiyle çalışır
async function imhaOnayi(ne) {
  return await sor(`${ne}\n\nMüşteri kayıtları, sipariş geçmişi, personel ve dükkân bilgileri (ad, adres, telefon, vergi no, kullanıcılar) ` +
    'GERİ DÖNÜŞSÜZ silinir; şifreli asılların anahtarı yok edilir. Kategoriler, ürünler, fiyatlar, porsiyonlar, opsiyonlar ve resimler kalır. ' +
    'Firma klasörünün adı tarafsız bir koda (firma-xxxxxxxx) çevrilir. Bu işlem geri alınamaz.',
  [{ deger: 'iptal', yazi: 'Vazgeç', birincil: true }, { deger: 'evet', yazi: 'Geri dönüşsüz imha et' }]) === 'evet';
}
$('#kvkk-liste').addEventListener('click', async (e) => {
  const b = e.target.closest('[data-kvkk]');
  if (!b || D.isler.size) return;
  const f = K.firmalar[+b.dataset.i];
  if (!f) return;
  try {
    if (b.dataset.kvkk === 'imha') {
      if (!(await imhaOnayi(`"${f.ad}" firmasının kişisel verileri şimdi imha edilsin mi?`))) return;
      const r = await motor('kvkk_imha', { ...kvkkOrtak(), klasor: f.klasor, onay: 'IMHA' }, { ad: 'Kişisel veriler imha ediliyor' });
      log(`KVKK: ${r.kod} imha edildi (kayıt: Temizlik → İmha kaydı).`);
    } else if (b.dataset.kvkk === 'anonim') {
      const r = await motor('anonim_kopya', { ...kvkkOrtak(), klasor: f.klasor }, { ad: 'Anonim kopya yazılıyor' });
      log(`Anonim kopya: ${r.dosyalar.length} dosya → ${r.klasor}`);
      api.dosya.goster(r.klasor);
    } else if (b.dataset.kvkk === 'coz') {
      const [hedef] = await api.dosya.ac({ baslik: 'Çözülen (düz) kopyaların kaydedileceği klasör', ozellik: ['openDirectory', 'createDirectory'] });
      if (!hedef) return;
      const r = await motor('arsiv_coz', { ...kvkkOrtak(), klasor: f.klasor, hedef }, { ad: 'Arşiv çözülüyor' });
      log(`${r.dosyalar.length} dosya düz olarak kaydedildi: ${hedef}`);
    }
  } catch { /* log'a yazıldı */ }
  temizlikTara();
});
$('#btn-kvkk-suresi-dolan').onclick = async () => {
  if (D.isler.size) return;
  const dolan = K.firmalar.filter((f) => !f.imha && f.kalanGun <= 0);
  if (!dolan.length) { log(`Saklama süresi (${kvkkGun()} gün) dolan firma arşivi yok.`); return; }
  const adlar = (l) => l.slice(0, 8).map((f) => f.ad).join(', ') + (l.length > 8 ? ` ve ${l.length - 8} klasör daha` : '');
  const yabanci = dolan.filter((f) => f.otomatik === false);
  if (!(await imhaOnayi(`Saklama süresi (${kvkkGun()} gün) dolan ${dolan.length} firmanın kişisel verileri şimdi imha edilsin mi?\n${adlar(dolan)}` +
    (yabanci.length ? `\n\nDikkat: şu klasörleri bu program oluşturmadı, içindeki SQL ve veritabanı yedekleri de imha edilir: ${adlar(yabanci)}` : '')))) return;
  try { await motor('kvkk_suresi_dolanlar', { ...kvkkOrtak(), onay: 'IMHA' }, { ad: 'Süresi dolanlar imha ediliyor' }); } catch { /* */ }
  temizlikTara();
};
$('#btn-kvkk-kayit').onclick = async () => {
  const pre = $('#kvkk-kayit');
  if (!pre.hidden) { pre.hidden = true; return; }
  try {
    const r = await motor('kvkk_kayit', {}, { sessiz: true });
    pre.textContent = r.satirlar.length ? r.satirlar.slice().reverse().map((x) => `${x.tarih}  ${x.firma}  (${x.yontem})\n` +
      `   dosyalar: ${(x.dosyalar || []).join('; ') || '—'}\n` +
      `   tablolar: ${(x.tablolar || []).map((t) => `${t.tablo} ${t.satir}`).join(', ') || '—'}`).join('\n\n') + `\n\nKayıt yeri: ${r.yol}`
      : `Henüz imha kaydı yok.\nKayıt yeri: ${r.yol}`;
    pre.hidden = false;
  } catch (e) { log('İmha kaydı okunamadı: ' + e.message); }
};
// Açılışta: yalnızca saklama süresi dolmuş arşivler imha edilir; önceki sürümün düz dosyaları şifrelenir
async function kvkkOtomatik() {
  try {
    const r = await motor('kvkk_otomatik', kvkkOrtak(), { sessiz: true });
    if (r.imha.length) log(`KVKK: saklama süresi (${kvkkGun()} gün) dolan ${r.imha.length} firmanın kişisel verileri imha edildi: ${r.imha.join(', ')}`);
  } catch (e) { log('KVKK denetimi yapılamadı: ' + e.message); }
}

// ------------------------------------------------------------------ yerel veritabanı (Ayarlar → Veritabanı)
const VT_YAZI = { calisiyor: 'çalışıyor', kapali: 'kapalı', dosya: 'dosya modunda', indiriliyor: 'indiriliyor', kuruluyor: 'kuruluyor', baslatiliyor: 'başlatılıyor' };
function vtGoster(d) {
  if (!d || !d.durum) return;
  D.vt = d;
  $('#vt-durum').textContent = (VT_YAZI[d.durum] || d.durum) + (d.durum === 'indiriliyor' && d.yuzde != null ? ` %${d.yuzde}` : '') +
    (d.durum === 'calisiyor' && d.port ? ` (127.0.0.1:${d.port})` : '');
  $('#vt-mesaj').textContent = d.mesaj || '';
  $('#btn-vt-yedek').disabled = d.durum !== 'calisiyor';
  $('#btn-vt-bilgi').disabled = d.durum !== 'calisiyor';
  $('#btn-vt-yonetici').disabled = d.durum !== 'calisiyor';
  $('#btn-vt-yeniden').disabled = ['indiriliyor', 'kuruluyor', 'baslatiliyor'].includes(d.durum);
}
$('#btn-vt-yeniden').onclick = async () => {
  try { vtGoster(await motor('vt_yeniden', {}, { ad: 'Veritabanı yeniden başlatılıyor' })); } catch { /* log'da */ }
};
$('#btn-vt-yedek').onclick = async () => {
  const c = await sor('Yedek dosyası şifreli API anahtarlarını ve şifreli günlükleri (dükkân adları geçebilir) içerir. Güvenli bir yerde sakla, işin bitince sil.',
    [{ deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'evet', yazi: 'Yedek al', birincil: true }]);
  if (c !== 'evet') return;
  const t = new Date();
  const ad = `urun_veritabani_${t.getFullYear()}-${String(t.getMonth() + 1).padStart(2, '0')}-${String(t.getDate()).padStart(2, '0')}.sql`;
  const hedef = await api.dosya.kaydetSec({ baslik: 'Veritabanı yedeği (pg_dump)', yol: ad, filtre: [{ name: 'SQL', extensions: ['sql'] }] });
  if (!hedef) return;
  try {
    await motor('vt_yedek', { hedef }, { ad: 'Veritabanı yedekleniyor' });
    $('#vt-mesaj').textContent = 'Yedek alındı: ' + hedef;
  } catch (e) { $('#vt-mesaj').textContent = 'Yedek alınamadı: ' + e.message; }
};

$('#btn-vt-yonetici').onclick = async () => {
  const kullanici = $('#vt-yon-ad').value.trim() || 'root';
  const parola = $('#vt-yon-parola').value;
  try {
    await motor('vt_yonetici', { kullanici, parola }, { sessiz: true });
    $('#vt-yon-parola').value = '';
    $('#vt-mesaj').textContent = `Yönetici kaydedildi: ${kullanici} → 127.0.0.1:${D.vt?.port ?? ''}, veritabanı "urun".`;
  } catch (e) { $('#vt-mesaj').textContent = 'Yönetici kaydedilemedi: ' + e.message; }
};
$('#btn-vt-bilgi').onclick = async () => {
  const c = await sor('Veritabanının parolası gösterilecek. HeidiSQL, DBeaver ya da pgAdmin ile bağlanmak için kullan; kimseyle paylaşma. ' +
    'API anahtarları ve günlük mesajları veritabanında şifreli durur, dış araçta okunamaz görünmeleri normaldir (günlükleri "Günlükler" bölümünden, imha kaydını Temizlik panelinden okuyabilirsin).',
    [{ deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'evet', yazi: 'Göster', birincil: true }]);
  if (c !== 'evet') return;
  try {
    const b = await motor('vt_bilgi', {}, { sessiz: true });
    const metin = `Sunucu: ${b.sunucu}\nPort: ${b.port}\nKullanıcı: ${b.kullanici}\nVeritabanı: ${b.veritabani}\nParola: ${b.parola}\n` +
      `psql: "${b.psql}" -h ${b.sunucu} -p ${b.port} -U ${b.kullanici} ${b.veritabani}`;
    const k = await sor(metin, [{ deger: 'kopyala', yazi: 'Kopyala' }, { deger: 'tamam', yazi: 'Kapat', birincil: true }]);
    if (k === 'kopyala') await navigator.clipboard.writeText(metin);
  } catch (e) { $('#vt-mesaj').textContent = 'Bağlantı bilgisi alınamadı: ' + e.message; }
};

// ------------------------------------------------------------------ şifreli günlükler (Ayarlar)
async function logGunleriniDoldur() {
  try {
    const r = await motor('log_gunler', {}, { sessiz: true });
    $('#log-gun').innerHTML = r.gunler.length ? r.gunler.map((g) => `<option>${kacis(g)}</option>`).join('') : '<option value="">günlük yok</option>';
    $('#log-klasor').textContent = 'Kayıt yeri: ' + r.klasor;
  } catch { $('#log-gun').innerHTML = '<option value="">günlük yok</option>'; }
}
async function logCoz(farkliKaydet, gun = $('#log-gun').value) {
  if (!gun) return;
  const hedef = farkliKaydet
    ? await api.dosya.kaydetSec({ baslik: 'Çözülmüş günlüğü kaydet', yol: `urun_log_${gun}.txt`, filtre: [{ name: 'Metin', extensions: ['txt'] }] })
    : await api.yol.gecici(`urun_log_${gun}.txt`);
  if (!hedef) return;
  try {
    await motor('log_coz', { gun, hedef }, { sessiz: true });
    if (farkliKaydet) $('#log-klasor').textContent = 'Kaydedildi: ' + hedef;
    else await api.dosya.uygulamaylaAc(hedef);
  } catch (e) { $('#log-klasor').textContent = 'Çözülemedi: ' + e.message; }
}
$('#btn-log-coz').onclick = () => logCoz(false);
$('#btn-log-kaydet').onclick = () => logCoz(true);

// ------------------------------------------------------------------ genel düğmeler
$('#btn-durdur').onclick = () => { const s = sonIs(); if (s) api.motor.iptal(s.id); };
$('#btn-firma-klasor').onclick = async () => api.dosya.goster(await teslimKlasoru());
$('#firma').addEventListener('input', oturumKaydetG);
$('#btn-yeni').onclick = () => yeniFirma();
// Oturumu sıfırlar: firma adı, yazılı liste, ürün listesi, menü dosyaları, broşür kesimleri, galeri ve çıktı durumu.
async function yeniFirma(git = 'kaynak') {
  if (await sor('Yeni müşteriye başlansın mı? Firma adı, liste ve menü dosyaları temizlenir (resim kütüphanesi ve ayarlar kalır).',
    [{ deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'evet', yazi: 'Temizle', birincil: true }]) !== 'evet') return false;
  $('#firma').value = ''; $('#liste').value = ''; $('#metin').value = '';
  D.dosyalar = []; D.kirpmalar = {}; D.galeri.clear(); D.elle.clear(); D.ciktiOk = false;
  D.vtEk = []; D.vtKarar = null; vtEkGoster();
  $('#hazirKlasor').value = '';
  $('#sonuc').className = 'sonuc';
  $('#sonuc').innerHTML = '<p class="bos">Çıktı, teslim klasörüne kaydedilir.</p>';
  $('#ilerleme').hidden = true;
  $$('input[name="kaynak"]').forEach((r) => { r.checked = r.value === 'liste'; });
  kaynakDegisti();
  dosyalariGoster();
  await listeyiYenile();
  oturumKaydet();
  log('Yeni firma: oturum sıfırlandı.');
  if (git) adimaGit(git);
  return true;
}
$('#kayit-ac').onclick = () => {
  const g = $('#kayit-govde');
  g.hidden = !g.hidden;
  $('#kayit-ac').setAttribute('aria-expanded', String(!g.hidden));
  if (!g.hidden) $('#kayit-metin').scrollTop = 1e9;
};
$('#btn-kayit-kopyala').onclick = () => navigator.clipboard.writeText(kayitSatirlari.join('\n'));
// Kayıt dosyası: bugünün şifreli günlüğü çözülüp açılır (düz son_log.txt artık yok)
$('#btn-kayit-dosya').onclick = () => {
  const t = new Date();
  logCoz(false, `${t.getFullYear()}-${String(t.getMonth() + 1).padStart(2, '0')}-${String(t.getDate()).padStart(2, '0')}`);
};
$('#btn-kayit-temizle').onclick = () => { kayitSatirlari.length = 0; $('#kayit-metin').innerHTML = ''; };

document.addEventListener('keydown', (e) => {
  if (e.key === 'Escape' && D.isler.size && !$('dialog[open]')) api.motor.iptal(sonIs().id);
});

// ------------------------------------------------------------------ açılış
(async function ac() {
  try {
  D.ayar = await api.ayar.al();
  $('#surum').textContent = 'v' + (await api.surum());
  $('#ayar-surum').textContent = 'Sürüm ' + (await api.surum());
  let o = {};
  try { o = JSON.parse(localStorage.getItem('oturum') || '{}'); } catch { /* */ }
  $('#firma').value = o.firma || '';
  $('#liste').value = o.liste || '';
  $('#metin').value = o.metin || '';
  D.dosyalar = o.dosyalar || [];
  D.kirpmalar = o.kirpmalar || {};
  formuDoldur();
  muzikFormu();
  muzikSiraCiz();
  dosyalariGoster();
  await listeyiYenile();
  adimaGit(o.adim || 'kaynak');
  log('Hazır.');
  const eski = await api.ayar.eskiOtomatik();
  if (eski) {
    D.ayar = await api.ayar.al();
    formuDoldur();
    log(`Eski sürümün ayarları aktarıldı (${eski.sayi} ayar): ${eski.klasor}`);
  }
  kvkkOtomatik();
  if ((D.ayar.saglayici || 'gemini') === 'gemini' && !D.ayar.geminiAnahtar && !D.ayar.groqAnahtar && !D.ayar.nvidiaAnahtar && !D.ayar.mistralAnahtar)
    log('Menü resmi okumak için Ayarlar\'dan ücretsiz Gemini anahtarını gir. Yazılı liste ve Excel anahtarsız da çalışır.');
  console.warn('arayüz hazır');
  } catch (e) { console.error('açılış hatası: ' + (e && e.stack || e)); log('HATA: ' + (e && e.message || e)); }
})();
window.addEventListener('error', (e) => console.error('hata: ' + e.message));
window.addEventListener('unhandledrejection', (e) => console.error('söz hatası: ' + (e.reason && e.reason.message || e.reason)));
