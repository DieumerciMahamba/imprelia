// Joue l'appareil a la maison avec le vrai code de la page web (tunnel.js), et un relais malveillant.
import { readFileSync, writeFileSync } from 'node:fs';
const [, , script, url, link, mode, keyFile] = process.argv; (0, eval)(readFileSync(script, 'utf8')); const T = globalThis.Tunnel, W = WebSocket, seen = []; let hurt = null, last = null;
globalThis.WebSocket = class extends W { send(d) { const b = Buffer.from(d instanceof ArrayBuffer ? new Uint8Array(d) : d); seen.push(Buffer.from(b)); if (hurt === 'flip') { hurt = null; b[b.length >> 1] ^= 1; } if (hurt === 'replay' && last) { hurt = null; super.send(last); } last = Buffer.from(b); super.send(b); } };
const must = (v, w) => { if (!v) { console.log('ECHEC ' + w); process.exit(1); } }, out = {}, [server, id, secret] = link.split('#a=')[1].split('.'), ws = url.replace('http', 'ws'); const J = async r => JSON.parse(await r.blob.text()), body = o => new Blob([JSON.stringify(o)]);
const refuse = async f => { try { await f(); return ''; } catch (e) { return e.code || e.message; } };
if (mode === 'complet') {
  must(await refuse(async () => T.open(ws, server, id, await T.linkKey(secret.replace(/^./, c => c === 'A' ? 'B' : 'A')), true, 'Pirate')) === 'faux', 'mauvais secret refusé');
  const l = await T.open(ws, server, id, await T.linkKey(secret), true, 'iPhone'); must(l.info.server === 'Lycée Lumière' && l.info.person === 'Awa', 'serveur reconnu'); await l.info.confirm();
  let s = await J(await l.req('GET', '/api/state')); must(s.needLogin && s.secure, 'mot de passe demandé'); must((await l.req('POST', '/api/print?name=a.txt', body({}))).status === 403, 'refus sans mot de passe');
  must((await l.req('POST', '/api/login', body({ name: 'Proviseur', password: 'motdepasse-long' }))).status === 403, 'autre compte refusé'); must((await l.req('POST', '/api/login', body({ name: 'Awa', password: 'motdepasse-long', keep: true }))).status === 200, 'connexion');
  must((await l.req('GET', '/api/admin/live')).status === 403, 'pas de gestion');
  const big = Buffer.alloc(9_000_000, 'x'); let p = 0; const t = Date.now(), up = l.req('POST', '/api/folders/1/upload?name=gros.txt', new Blob([big]), v => p = Math.max(p, v)); must((await l.req('GET', '/api/state')).status === 200, 'la page répond pendant un envoi'); must((await up).status === 200 && p > .9, 'gros fichier déposé'); const back = await l.req('GET', '/api/folders/1/file?path=gros.txt'); must(Buffer.from(await back.blob.arrayBuffer()).equals(big), 'gros fichier relu à l’identique'); out.ms = Date.now() - t;
  const r = await J(await l.req('POST', '/api/print?name=Bulletin.txt&options=' + encodeURIComponent('{}'), new Blob(['Note secrète de Lia : 17']))); must(r.ok && r.id > 0, 'document envoyé'); out.job = r.id;
  must(!seen.some(b => b.includes('motdepasse-long') || b.includes('secrète') || b.includes('Bulletin') || b.includes('xxxxxxxx')), 'rien de lisible pour le relais');
  must(await refuse(async () => T.open(ws, server, id, await T.linkKey(secret), true, 'Second')) === 'refus', 'le lien ne sert qu’une fois');
  const k = l.info.key, d = l.info.device; must(!k.extractable, 'clé non exportable'); l.close(); const l2 = await T.open(ws, server, d, k, false, 'iPhone'); must((await J(await l2.req('GET', '/api/state'))).me === 'Awa', 'reconnu ensuite');
  for (const m of ['flip', 'replay']) { const x = await T.open(ws, server, d, k, false, 'iPhone'); must((await x.req('GET', '/api/state')).status === 200, 'avant attaque'); hurt = m; const e = await refuse(() => x.req('GET', '/api/state')); must(e.length > 0, 'message modifié ou rejoué rejeté : ' + m); }
  console.log(JSON.stringify(out)); console.log('PRET'); await new Promise(r => process.stdin.once('data', r)); must(await refuse(() => l2.req('GET', '/api/state')) !== '', 'ligne coupée au retrait'); must(await refuse(() => T.open(ws, server, d, k, false, 'iPhone')) === 'refus', 'appareil retiré refusé'); console.log('FINI'); process.exit(0);
}
