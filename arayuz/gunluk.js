// Şifreli günlük (log): motor/Gunluk.cs ile aynı biçim. Her satır: base64(nonce[12] | etiket[16] | şifreli metin), AES-256-GCM.
// Anahtar programın içindeki sabitten türetilir: gerçek gizlilik değil, dosyanın düz okunmasını engelleyen karartma.
// Klasör: <kurulum klasörü>\log, yazılamıyorsa %LOCALAPPDATA%\UrunResimIndirici\log. Dosya: yyyy-MM-dd.log.enc
// Yalnızca motor çalışmıyorken kullanılır (main.js logDosya): motor açıkken satırlar ona gider (yerel PostgreSQL'de şifreli);
// buraya yazılanlar veritabanı açılınca motor tarafından oraya taşınıp silinir. Saklama süresi 15 gün (KVKK).
'use strict';
const crypto = require('crypto');
const fs = require('fs');
const os = require('os');
const path = require('path');

const SABIT = 'UrunResimIndirici/gunluk/v1:7d1f0c9a-2b84-4e5c-9a31-6f0e8b2d4c17';
const ANAHTAR = crypto.createHash('sha256').update(SABIT, 'utf8').digest();
const gizliler = new Set();
const DESENLER = [
  [/AIza[0-9A-Za-z_-]{20,}/g, '***'],
  [/gsk_[0-9A-Za-z]{16,}/g, '***'],
  [/nvapi-[0-9A-Za-z_-]{16,}/g, '***'],
  [/sk-[0-9A-Za-z_-]{16,}/g, '***'],
  [/(bearer\s+)[0-9A-Za-z._-]{12,}/gi, '$1***'],
  [/((?:api[_-]?key|key|token|secret|anahtar)["']?\s*[=:]\s*["']?)[0-9A-Za-z._-]{12,}/gi, '$1***'],
  [/\b[0-9A-Za-z]{32,}\b/g, '***'],
];

let klasor = null;

function yazilabilir(k) {
  try {
    fs.mkdirSync(k, { recursive: true });
    const d = path.join(k, `.yaz_${process.pid}_${Date.now()}`);
    fs.writeFileSync(d, '');
    fs.unlinkSync(d);
    return true;
  } catch { return false; }
}
function yedekKlasor() {
  const yerel = process.env.LOCALAPPDATA || path.join(os.homedir(), 'AppData', 'Local');
  return path.join(yerel, 'UrunResimIndirici', 'log');
}
/** Klasörü seçer: aday (kurulum klasörü\log) yazılabiliyorsa o, değilse %LOCALAPPDATA%. */
function kur(aday) {
  klasor = [aday, yedekKlasor()].find((k) => k && yazilabilir(k)) || yedekKlasor();
  eskileriSil();
  return klasor;
}

function gizliEkle(s) { if (s && String(s).trim().length >= 8) gizliler.add(String(s).trim()); }
function maskele(m) {
  let s = String(m ?? '');
  for (const g of gizliler) s = s.split(g).join('***');
  for (const [d, y] of DESENLER) s = s.replace(d, y);
  return s;
}

function sifrele(duz) {
  const nonce = crypto.randomBytes(12);
  const c = crypto.createCipheriv('aes-256-gcm', ANAHTAR, nonce);
  const sifreli = Buffer.concat([c.update(Buffer.from(String(duz), 'utf8')), c.final()]);
  return Buffer.concat([nonce, c.getAuthTag(), sifreli]).toString('base64');
}

const gun = (t) => `${t.getFullYear()}-${String(t.getMonth() + 1).padStart(2, '0')}-${String(t.getDate()).padStart(2, '0')}`;

function yaz(mesaj, kaynak = 'arayuz') {
  try {
    if (!klasor) kur(null);
    const t = new Date();
    const satir = sifrele(`${t.toTimeString().slice(0, 8)} [${kaynak}] ${maskele(mesaj)}`);
    fs.appendFileSync(path.join(klasor, gun(t) + '.log.enc'), satir + '\n', 'utf8');
  } catch { /* günlük yazılamaması programı durdurmamalı */ }
}

function eskileriSil(gunSayisi = 15) {
  try {
    const simdi = Date.now();
    for (const f of fs.readdirSync(klasor)) {
      const m = /^(\d{4})-(\d{2})-(\d{2})\.log\.enc$/.exec(f);
      if (!m) continue;
      const t = new Date(+m[1], +m[2] - 1, +m[3]).getTime();
      if ((simdi - t) / 86400000 > gunSayisi + 1) try { fs.unlinkSync(path.join(klasor, f)); } catch { /* */ }
    }
  } catch { /* */ }
}

module.exports = { kur, yaz, gizliEkle, maskele, sifrele, klasor: () => klasor };
