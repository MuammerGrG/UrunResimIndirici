// Ürün Resim İndirici — Tek Resim modu (bağımsız)
// Ürün listesi, firma ve POS çıktısı kullanılmaz: bir ad/kelime yazılır, tek bir resim bulunup kaydedilir.
// app.js'ten yalnızca ortak yardımcılar kullanılır: $, $$, D.ayar, motor(), log(), kacis(), resimUrl(), guvenliAd(), sor(), ayarKaydet().
// Motor komutları (motor/TekResim.cs): tek_ara, tek_onizle, tek_kaydet, tek_atif, tek_kategoriler.
'use strict';
(function tekResim() {
  const T = {
    kaynak: 'web', sorgu: '', sayfa: 1, sonuclar: [], bitti: false,
    secili: null,      // arama sonucu ya da {yerelDosya, kaynak}
    onizleme: null,    // {yol, genislik, yukseklik, uzanti, bicim}
    arama: 0,          // eski cevapları atmak için sayaç
    secim: 0,
    mesgul: false,
    toplu: null,       // hepsini indir sürerken {dur: false}
  };
  const STOK_ANAHTAR = ['pexelsAnahtar', 'pixabayAnahtar'];
  const WEB_NOT = 'Web resimlerinin lisansı bilinmez; ticari kullanmadan önce sahibinden izin al.';
  const STOK_NOT = 'Openverse ve Wikimedia Commons anahtarsız aranır; lisans ve yazar her resmin altında yazar. Kaydederken atıf metni de yazılır.';

  // ---------------------------------------------------------------- durum / ayar
  try { Object.assign(T, { kaynak: JSON.parse(localStorage.getItem('tek') || '{}').kaynak || 'web' }); } catch { /* */ }
  function durumKaydet() {
    try { localStorage.setItem('tek', JSON.stringify({ kaynak: T.kaynak, stok: $('#tek-stok-kaynak').value })); } catch { /* */ }
  }
  try { const o = JSON.parse(localStorage.getItem('tek') || '{}'); if (o.stok) $('#tek-stok-kaynak').value = o.stok; } catch { /* */ }

  function kaynakGoster() {
    for (const b of $$('[data-tek-kaynak]')) b.setAttribute('aria-checked', String(b.dataset.tekKaynak === T.kaynak));
    for (const e of $$('[data-tek-stok]')) e.hidden = T.kaynak !== 'stok';
    $('#tek-kaynak-not').textContent = T.kaynak === 'web' ? WEB_NOT : STOK_NOT;
  }
  for (const b of $$('[data-tek-kaynak]')) b.onclick = () => {
    if (T.kaynak === b.dataset.tekKaynak) return;
    T.kaynak = b.dataset.tekKaynak;
    kaynakGoster();
    durumKaydet();
    if ($('#tek-sorgu').value.trim()) ara();
  };
  $('#tek-stok-kaynak').addEventListener('change', () => { durumKaydet(); if ($('#tek-sorgu').value.trim()) ara(); });
  $('#tek-ticari').addEventListener('change', () => { if (T.kaynak === 'stok' && $('#tek-sorgu').value.trim()) ara(); });
  $('#tek-boyutlandir').addEventListener('change', () => { $('#tek-boyut-alt').hidden = !$('#tek-boyutlandir').checked; });

  // Ayarlar penceresi: Pexels / Pixabay anahtarları (app.js'teki listeye dokunmadan)
  const ayarPenceresi = $('#ayarlar');
  new MutationObserver(() => {
    if (ayarPenceresi.open) for (const k of STOK_ANAHTAR) $('#' + k).value = D.ayar[k] || '';
  }).observe(ayarPenceresi, { attributes: true, attributeFilter: ['open'] });
  ayarPenceresi.addEventListener('close', () => {
    if (ayarPenceresi.returnValue !== 'kaydet') return;
    const yeni = {};
    for (const k of STOK_ANAHTAR) yeni[k] = $('#' + k).value.trim();
    ayarKaydet(yeni).catch(() => {});
  });

  function durum(m, hata = false) {
    const e = $('#tek-durum');
    e.textContent = m || '';
    e.classList.toggle('hata', !!hata);
  }
  function mesgul(m) {
    T.mesgul = !!m;
    $('#tek-ara').disabled = !!m && (m === 'ara' || m === 'hepsi');
    $('#tek-daha').disabled = m === 'hepsi';
    dugmeler();
  }
  function dugmeler() {
    const var_ = !!T.onizleme && !T.mesgul;
    $('#tek-kaydet').disabled = !var_;
    $('#tek-pano').disabled = !var_;
    $('#tek-kutuphaneye').disabled = !var_;
    $('#tek-atif-kopyala').disabled = !T.onizleme || !stokMu(T.secili);
    hepsiDugmesi();
  }
  function hepsiDugmesi() {
    const b = $('#tek-hepsi');
    const n = T.sonuclar.length;
    b.hidden = !n && !T.toplu;
    if (T.toplu) { b.textContent = 'Durdur'; b.disabled = false; b.classList.remove('birincil'); }
    else { b.textContent = `Hepsini indir (${n})`; b.disabled = T.mesgul || !n; }
  }
  const stokMu = (s) => !!s && !!s.saglayici && s.saglayici !== 'web';
  // Dosya adı: uzun aramalar (ör. 300+ karakter) Windows'un 255 karakter sınırını aşıyordu → 80 karaktere, kelime sınırında kısalt
  function tekAd(x) {
    let a = guvenliAd(x);
    if (a.length > 80) { a = a.slice(0, 80); const b = a.lastIndexOf(' '); if (b > 40) a = a.slice(0, b); }
    return a.trim().replace(/[.\s]+$/, '');
  }
  const hataYazi = (e) => String(e?.message || e || 'Bilinmeyen hata');

  // ---------------------------------------------------------------- arama
  function kaynakDegeri() { return T.kaynak === 'web' ? 'web' : $('#tek-stok-kaynak').value || 'stok'; }

  async function ara(dahaFazla = false) {
    const sorgu = $('#tek-sorgu').value.trim();
    if (!sorgu) { durum('Aranacak ürün adını ya da kelimeyi yaz.', true); $('#tek-sorgu').focus(); return; }
    const no = ++T.arama;
    if (!dahaFazla) {
      Object.assign(T, { sorgu, sayfa: 1, sonuclar: [], bitti: false });
      $('#tek-adaylar').innerHTML = '';
      $('#tek-ad').value = tekAd(sorgu);
    } else T.sayfa++;
    $('#tek-daha').hidden = true;
    durum(dahaFazla ? 'Sonraki sayfa aranıyor…' : 'Aranıyor…');
    $('#tek-adaylar').classList.add('yukleniyor');
    mesgul('ara');
    try {
      const l = await motor('tek_ara', {
        sorgu, kaynak: kaynakDegeri(), sayfa: T.sayfa, ticari: $('#tek-ticari').checked,
        pexelsAnahtar: D.ayar.pexelsAnahtar || '', pixabayAnahtar: D.ayar.pixabayAnahtar || '',
      }, { sessiz: true });
      if (no !== T.arama) return;
      const yeni = (l || []).filter((x) => !T.sonuclar.some((y) => y.url === x.url));
      T.sonuclar.push(...yeni);
      adaylariCiz(yeni);
      T.bitti = !yeni.length;
      $('#tek-daha').hidden = T.bitti;
      hepsiDugmesi();
      durum(T.sonuclar.length ? `${T.sonuclar.length} resim${T.bitti ? ', başka sonuç yok' : ''}.` : 'Sonuç bulunamadı. Başka bir kelime ya da kaynak dene.');
      $('#b-tek').textContent = sorgu.length > 26 ? sorgu.slice(0, 25) + '…' : sorgu;
    } catch (e) {
      if (no !== T.arama) return;
      if (dahaFazla) T.sayfa--;
      $('#tek-daha').hidden = !T.sonuclar.length;
      durum(hataYazi(e), true);
      log('Tek Resim: ' + hataYazi(e));
    } finally {
      if (no === T.arama) { $('#tek-adaylar').classList.remove('yukleniyor'); mesgul(false); }
    }
  }
  $('#tek-form').addEventListener('submit', (e) => { e.preventDefault(); ara(); });
  $('#tek-daha').onclick = () => ara(true);

  function adaylariCiz(liste) {
    const iz = $('#tek-adaylar');
    for (const s of liste) {
      const k = document.createElement('button');
      k.type = 'button';
      k.className = 'tek-aday';
      k.title = [s.baslik, s.yazar && 'Yazar: ' + s.yazar, 'Lisans: ' + s.lisans, s.genislik ? `${s.genislik}×${s.yukseklik}` : ''].filter(Boolean).join('\n');
      k.innerHTML = `<span class="tek-aday-resim"><img alt="" loading="lazy" referrerpolicy="no-referrer"></span>
        <span class="tek-aday-kaynak">${kacis(s.kaynak)}</span>
        <span class="tek-aday-lisans${s.saglayici === 'web' ? ' bilinmiyor' : ''}">${kacis(s.lisans)}${s.yazar ? ' · ' + kacis(s.yazar) : ''}</span>`;
      const img = $('img', k);
      img.onerror = () => {
        if (img.dataset.yedek !== '1' && s.url && s.url !== s.kucuk) { img.dataset.yedek = '1'; img.src = s.url; }
        else k.classList.add('acilmadi');
      };
      img.src = s.kucuk || s.url;
      k.onclick = () => sec(s, k);
      iz.appendChild(k);
    }
  }

  // ---------------------------------------------------------------- önizleme
  function bilgiYaz(s, o) {
    const dl = $('#tek-bilgi');
    const satir = (dt, dd, link) => dd ? `<dt>${dt}</dt><dd>${link ? `<a href="${kacis(link)}" target="_blank">${kacis(dd)}</a>` : kacis(dd)}</dd>` : '';
    dl.innerHTML = [
      satir('Kaynak', s.kaynak, /^https:\/\//.test(s.sayfaUrl || '') ? s.sayfaUrl : ''),
      satir('Başlık', s.baslik),
      satir('Yazar', s.yazar),
      satir('Lisans', s.lisans, /^https:\/\//.test(s.lisansUrl || '') ? s.lisansUrl : ''),
      satir('Boyut', o ? `${o.genislik}×${o.yukseklik} px, ${String(o.bicim || '').toUpperCase()}${o.boyut ? `, ${Math.max(1, Math.round(o.boyut / 1024))} KB` : ''}` : ''),
    ].join('');
    dl.hidden = false;
  }

  function kaynakArg(s) {
    return s.yerelDosya ? { yerelDosya: s.yerelDosya } : { url: s.url, yedekUrl: s.kucuk && s.kucuk !== s.url ? s.kucuk : '', sayfaUrl: s.sayfaUrl || '' };
  }

  async function sec(s, kart) {
    const no = ++T.secim;
    T.secili = s; T.onizleme = null;
    for (const k of $$('.tek-aday.secili')) k.classList.remove('secili');
    kart?.classList.add('secili');
    $('#tek-buyuk').innerHTML = '<span class="tek-don" aria-label="Yükleniyor"></span>';
    bilgiYaz(s, null);
    dugmeler();
    try {
      const o = await motor('tek_onizle', kaynakArg(s), { sessiz: true });
      if (no !== T.secim) return;
      T.onizleme = o;
      $('#tek-buyuk').innerHTML = `<img alt="${kacis(s.baslik || T.sorgu)}" src="${resimUrl(o.yol)}">`;
      bilgiYaz(s, o);
      if (!$('#tek-ad').value) $('#tek-ad').value = tekAd(T.sorgu || s.baslik || '');
    } catch (e) {
      if (no !== T.secim) return;
      $('#tek-buyuk').innerHTML = `<span class="ipucu hata">${kacis(hataYazi(e))}</span>`;
      kart?.classList.add('acilmadi');
    } finally {
      if (no === T.secim) dugmeler();
    }
  }

  // ---------------------------------------------------------------- kaydet / pano / kütüphane
  function ciktiArg(s = T.secili) {
    const a = {
      ...kaynakArg(s), bicim: $('#tek-bicim').value, boyutlandir: $('#tek-boyutlandir').checked, dolgu: $('#tek-dolgu').checked,
      atifDosyasi: $('#tek-atif-dosya').checked,
    };
    if (stokMu(s)) a.atif = { baslik: s.baslik || '', yazar: s.yazar || '', lisans: s.lisans || '', lisansUrl: s.lisansUrl || '', kaynak: s.kaynak || '', sayfaUrl: s.sayfaUrl || '' };
    return a;
  }
  function uzanti() {
    const b = $('#tek-bicim').value;
    return b === 'jpg' || b === 'png' ? b : T.onizleme?.uzanti || 'png';
  }

  $('#tek-kaydet').onclick = async () => {
    if (!T.onizleme) return;
    const u = uzanti();
    const ad = tekAd($('#tek-ad').value || T.sorgu || 'resim') || 'resim';
    const hedef = await api.dosya.kaydetSec({
      baslik: 'Resmi kaydet', yol: ad + '.' + u,
      filtre: [{ name: u.toUpperCase(), extensions: u === 'jpg' ? ['jpg', 'jpeg'] : [u] }],
    });
    if (!hedef) return;
    mesgul('kaydet');
    durum('Kaydediliyor…');
    try {
      const r = await motor('tek_kaydet', { ...ciktiArg(), hedef }, { sessiz: true });
      log(`  ✓ Tek Resim kaydedildi: ${r.yol} (${r.genislik}×${r.yukseklik})` + (r.atifDosyasi ? `, atıf: ${r.atifDosyasi}` : ''));
      sonucGoster(`Kaydedildi (${r.genislik}×${r.yukseklik}).`, r.yol);
    } catch (e) { durum(hataYazi(e), true); log('Tek Resim: ' + hataYazi(e)); }
    finally { mesgul(false); }
  };

  // ---------------------------------------------------------------- hepsini indir
  // Ekranda listelenen bütün sonuçlar sırayla seçilen klasöre indirilir: <klasör>/<ad>_01.jpg, _02 …
  // Biçim / boyutlandırma / atıf seçenekleri tek kayıttakiyle aynıdır. Var olan dosyaların üzerine yazılmaz.
  $('#tek-hepsi').onclick = async () => {
    if (T.toplu) { T.toplu.dur = true; $('#tek-hepsi').disabled = true; durum('Durduruluyor… (süren indirme bitince)'); return; }
    const liste = T.sonuclar.slice();
    if (!liste.length) return;
    const [klasor] = await api.dosya.ac({ baslik: `${liste.length} resmin indirileceği klasör`, yol: D.ayar.cikti || undefined, ozellik: ['openDirectory', 'createDirectory'] });
    if (!klasor) return;
    const ad = tekAd($('#tek-ad').value || T.sorgu || 'resim') || 'resim';
    const hane = Math.max(2, String(liste.length).length);
    T.toplu = { dur: false };
    mesgul('hepsi');
    let tamam = 0, hata = 0, sira = 0, sonYol = '', sonHata = '', tekrar = 0;
    try {
      for (let i = 0; i < liste.length; i++) {
        if (T.toplu.dur) break;
        // Boş bir sıra numarası bul (önceki indirmelerin üzerine yazma)
        let yol;
        do {
          sira++;
          const temel = await api.yol.birlestir(klasor, `${ad}_${String(sira).padStart(hane, '0')}`);
          const varMi = (await Promise.all(['jpg', 'png'].map((u) => api.dosya.var(`${temel}.${u}`)))).some(Boolean);
          yol = varMi ? null : temel + '.jpg';
        } while (!yol);
        durum(`İndiriliyor ${i + 1}/${liste.length}… (${tamam} tamam${hata ? `, ${hata} olmadı` : ''})`);
        try {
          const r = await motor('tek_kaydet', { ...ciktiArg(liste[i]), hedef: yol }, { sessiz: true });
          tamam++; sonYol = r.yol;
        } catch (e) {
          hata++; sira--;   // numara boşta kalmasın
          const h = hataYazi(e);
          log(`  ✗ Tek Resim (${i + 1}/${liste.length}) indirilemedi: ${h}`);
          // Aynı klasör/ad hatası her resimde tekrarlanır: 3 kez üst üste aynı hata → dur, boşuna 20 deneme yapma
          const ozet = h.replace(/\d+/g, '#');
          tekrar = ozet === sonHata ? tekrar + 1 : 1; sonHata = ozet;
          if (tekrar >= 3 && !/HTTP|zaman aşımı|bağlan|indirilemedi|açılamadı|resim değil/i.test(h)) {
            durum('Durdu: aynı hata 3 kez üst üste — ' + h, true);
            log('  Toplu indirme durdu: klasör ya da dosya adıyla ilgili aynı hata üst üste tekrarlandı.');
            T.toplu.dur = true;
          }
        }
      }
      const durdu = T.toplu.dur;
      log(`  ✓ Tek Resim: ${tamam}/${liste.length} resim indirildi → ${klasor}` + (hata ? ` (${hata} resim açılmadı/indirilemedi)` : '') + (durdu ? ' — durduruldu' : ''));
      const m = `${tamam} resim indirildi${hata ? `, ${hata} tanesi olmadı` : ''}${durdu ? ' (durduruldu)' : ''}.`;
      if (tamam) sonucGoster(m, sonYol || klasor); else durum(m, true);
    } finally {
      T.toplu = null;
      mesgul(false);
    }
  };

  $('#tek-pano').onclick = async () => {
    if (!T.onizleme) return;
    mesgul('pano');
    try {
      const r = await motor('tek_kaydet', { ...ciktiArg(), bicim: 'png', atifDosyasi: false }, { sessiz: true });
      if (!(await api.tek.panoyaResim(r.yol))) throw new Error('Resim panoya kopyalanamadı.');
      durum(`Panoya kopyalandı (${r.genislik}×${r.yukseklik}).`);
    } catch (e) { durum(hataYazi(e), true); }
    finally { mesgul(false); }
  };

  $('#tek-atif-kopyala').onclick = async () => {
    const a = ciktiArg().atif;
    if (!a) return;
    try {
      const r = await motor('tek_atif', a, { sessiz: true });
      await navigator.clipboard.writeText(r.metin);
      durum('Atıf metni panoya kopyalandı.');
    } catch (e) { durum(hataYazi(e), true); }
  };

  async function kategorileriYukle() {
    const dl = $('#tek-kategoriler');
    dl.innerHTML = '';
    if (!D.ayar.cikti) return;
    try {
      const l = await motor('tek_kategoriler', { kok: D.ayar.cikti }, { sessiz: true });
      dl.innerHTML = (l || []).map((k) => `<option value="${kacis(k)}">`).join('');
    } catch { /* liste olmadan da yazılabilir */ }
  }
  $('#tek-kutuphane').addEventListener('toggle', () => { if ($('#tek-kutuphane').open) kategorileriYukle(); });

  $('#tek-kutuphaneye').onclick = async () => {
    if (!T.onizleme) return;
    const kategori = $('#tek-kategori').value.trim().replace(/\\/g, '/').replace(/^\/+|\/+$/g, '');
    const ad = tekAd($('#tek-ad').value);
    if (!D.ayar.cikti) { durum('Önce Ayarlar → Klasörler\'den resim kütüphanesini seç.', true); return; }
    if (!kategori) { durum('Kategori seç ya da yaz.', true); $('#tek-kategori').focus(); return; }
    if (!ad) { durum('Ürün adını yaz.', true); $('#tek-ad').focus(); return; }
    const yol = await api.yol.birlestir(D.ayar.cikti, ...kategori.split('/').map(guvenliAd).filter(Boolean), ad + '.jpg');
    if (await api.dosya.var(yol)) {
      const c = await sor(`"${kategori} / ${ad}" için kütüphanede zaten bir resim var. Yenisiyle değiştirilsin mi?`,
        [{ deger: 'iptal', yazi: 'Vazgeç' }, { deger: 'evet', yazi: 'Değiştir', birincil: true }]);
      if (c !== 'evet') return;
    }
    mesgul('kutuphane');
    durum('Kütüphaneye ekleniyor…');
    try {
      const r = await motor('tek_kaydet', { ...ciktiArg(), kutuphane: { kok: D.ayar.cikti, kategori, ad } }, { sessiz: true });
      log(`  ✓ Tek Resim kütüphaneye eklendi: ${kategori} / ${ad} (${r.genislik}×${r.yukseklik})`);
      sonucGoster('Kütüphaneye eklendi.', r.yol);
    } catch (e) { durum(hataYazi(e), true); log('Tek Resim: ' + hataYazi(e)); }
    finally { mesgul(false); }
  };

  function sonucGoster(m, yol) {
    const e = $('#tek-durum');
    e.classList.remove('hata');
    e.innerHTML = `${kacis(m)} <button type="button" class="hafif tek-goster">Klasörde göster</button>`;
    $('.tek-goster', e).onclick = () => api.dosya.goster(yol);
  }

  // ---------------------------------------------------------------- kendi resmin: sürükle / yapıştır
  function yerelSec(yol, ad) {
    if (!yol) return;
    const s = { yerelDosya: yol, kaynak: 'Kendi resmin', baslik: ad || yol.split(/[\\/]/).pop(), lisans: '', saglayici: '' };
    if (!$('#tek-ad').value) $('#tek-ad').value = tekAd((ad || s.baslik).replace(/\.[a-z0-9]+$/i, ''));
    sec(s, null);
  }
  for (const alan of [$('#tek-birak'), $('#tek-onizleme')]) {
    alan.addEventListener('dragover', (e) => { e.preventDefault(); alan.classList.add('uzerinde'); });
    alan.addEventListener('dragleave', () => alan.classList.remove('uzerinde'));
    alan.addEventListener('drop', (e) => {
      e.preventDefault(); e.stopPropagation();
      alan.classList.remove('uzerinde');
      const f = e.dataTransfer.files[0];
      if (f) yerelSec(api.dosya.yolu(f), f.name);
    });
  }
  document.addEventListener('paste', async (e) => {
    if (D.adim !== 'tek' || $('dialog[open]')) return;
    const dosya = [...(e.clipboardData?.files || [])].find((f) => /^image\//.test(f.type) || /\.(jpe?g|png|webp|gif|bmp)$/i.test(f.name));
    const metinVar = (e.clipboardData?.getData('text/plain') || '').length > 0;
    if (!dosya && metinVar) return;                 // normal metin yapıştırma (arama kutusu)
    const tur = [...(e.clipboardData?.items || [])].some((i) => i.kind === 'file' && /^image\//.test(i.type));
    if (!dosya && !tur) return;
    e.preventDefault();
    const yol = dosya ? api.dosya.yolu(dosya) : '';
    if (yol) return yerelSec(yol, dosya.name);
    const gecici = await api.tek.panodanResim();
    if (gecici) yerelSec(gecici, 'Yapıştırılan resim');
    else durum('Panoda resim yok.', true);
  });

  // ---------------------------------------------------------------- açılış
  $('.adim[data-adim="tek"]').addEventListener('click', () => setTimeout(() => $('#tek-sorgu').focus(), 0));
  kaynakGoster();
  dugmeler();
})();
