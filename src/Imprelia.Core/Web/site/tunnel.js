'use strict';
// Liaison chiffree de bout en bout entre cet appareil et le serveur d'impression. Le relais ne transporte que des octets illisibles.
(() => {
  const te = new TextEncoder(), td = new TextDecoder(), CHUNK = 48 * 1024, WINDOW = 16;
  const b64 = b => btoa(String.fromCharCode(...new Uint8Array(b))).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
  const un64 = s => Uint8Array.from(atob(s.replace(/-/g, '+').replace(/_/g, '/')), c => c.charCodeAt(0));
  const cat = (...a) => { const o = new Uint8Array(a.reduce((n, x) => n + x.byteLength, 0)); let i = 0; for (const x of a) { o.set(new Uint8Array(x.buffer || x, x.byteOffset || 0, x.byteLength), i); i += x.byteLength; } return o; };
  const lost = 'La liaison a été coupée.', S = crypto.subtle, sha = b => S.digest('SHA-256', b), nonce = n => { const b = new Uint8Array(12); new DataView(b.buffer).setBigUint64(4, n); return b; };

  /** Une liaison. psk : secret de l'appareil (cle non exportable) ou du lien d'autorisation. */
  function open(url, server, id, psk, pair, label) {
    return new Promise((ok, no) => {
      const ws = new WebSocket(`${url}/appareil?s=${encodeURIComponent(server)}`); ws.binaryType = 'arraybuffer'; let step = 0, rx, tx, ni = 0n, no2 = 0n, chain = Promise.resolve(), out = Promise.resolve(), eph, nc, info, secret, next = 1; const calls = new Map();
      const fail = (m, code) => { const e = Object.assign(new Error(m), { code }); no(e); for (const c of calls.values()) c.no(new Error(lost)); calls.clear(); line.dead = true; try { ws.close(); } catch { } line.onclose?.(); };
      const timer = setTimeout(() => { if (step < 9) fail('Le serveur ne répond pas.', 'lent'); }, 20000);
      const send = (t, r, d) => (out = out.then(async () => { const m = new Uint8Array(5 + (d ? d.byteLength : 0)); m[0] = t; new DataView(m.buffer).setUint32(1, r); if (d) m.set(new Uint8Array(d.buffer || d, d.byteOffset || 0, d.byteLength), 5); await seal(m); }));
      const seal = async m => { const c = await S.encrypt({ name: 'AES-GCM', iv: nonce(no2++) }, tx, m); if (ws.readyState !== 1) throw new Error(lost); ws.send(c); };
      const line = {
        dead: false, close: () => ws.close(),
        req(method, path, body, progress) {
          return new Promise((k, n) => {
            if (line.dead) return n(new Error(lost)); const r = next++, blob = body == null ? null : body instanceof Blob ? body : new Blob([body]), c = { ok: k, no: n, parts: [], credit: WINDOW, wake: null, sent: 0, got: 0, size: blob ? blob.size : 0, progress }; calls.set(r, c);
            (async () => {
              await send(1, r, te.encode(JSON.stringify({ m: method, p: path, l: c.size }))); if (method === 'GET') return;
              for (let i = 0; i < c.size; i += CHUNK) { while (c.credit < 1) await new Promise(w => c.wake = w); if (!calls.has(r)) return; c.credit--; await send(2, r, await blob.slice(i, i + CHUNK).arrayBuffer()); } await send(3, r);
            })().catch(e => { if (calls.delete(r)) n(e); });
          });
        }
      };
      ws.onerror = () => { }; // Les derniers messages recus passent avant la fermeture : ils en disent la raison.
      ws.onclose = e => { clearTimeout(timer); chain = chain.then(() => { if (!line.dead) fail(e.code === 4004 ? 'Le serveur d’impression est éteint ou n’a plus Internet.' : step < 9 ? 'La liaison n’a pas pu être établie.' : lost, e.code === 4004 ? 'absent' : 'coupe'); }); };
      ws.onopen = () => (async () => { eph = await S.generateKey({ name: 'ECDH', namedCurve: 'P-256' }, false, ['deriveBits']); nc = crypto.getRandomValues(new Uint8Array(32)); line.pub = new Uint8Array(await S.exportKey('raw', eph.publicKey)); ws.send(te.encode(JSON.stringify({ id, pair, e: b64(line.pub), n: b64(nc) }))); })().catch(() => fail('Cet appareil ne permet pas la liaison chiffrée.'));
      ws.onmessage = e => { chain = chain.then(() => take(e.data)).catch(() => fail('La liaison n’est pas sûre : elle a été fermée.', 'faux')); };
      async function take(data) {
        if (line.dead) return;
        if (step === 0) {
          const h = JSON.parse(td.decode(data)); if (h.no) return fail('Cet appareil n’est pas autorisé, ou son lien a déjà servi. Demandez un nouveau lien.', 'refus'); const se = un64(h.e), sn = un64(h.n), z = await S.deriveBits({ name: 'ECDH', public: await S.importKey('raw', se, { name: 'ECDH', namedCurve: 'P-256' }, false, []) }, eph.privateKey, 256);
          const t = await sha(cat(te.encode(`imprelia-1|${server}|${id}|`), line.pub, nc, se, sn)), k = await S.deriveBits({ name: 'HKDF', hash: 'SHA-256', salt: await sha(cat(z, t)), info: te.encode('imprelia canal 1') }, psk, 768), key = (a, u) => S.importKey('raw', k.slice(a, a + 32), 'AES-GCM', false, [u]);
          tx = await key(0, 'encrypt'); rx = await key(32, 'decrypt'); secret = await S.importKey('raw', k.slice(64, 96), 'HKDF', false, ['deriveBits']); step = 1; return;
        }
        const m = new Uint8Array(await S.decrypt({ name: 'AES-GCM', iv: nonce(ni++) }, rx, data));
        if (step === 1) { info = JSON.parse(td.decode(m)); await seal(te.encode(JSON.stringify({ name: label }))); if (pair) { step = 2; return; } return ready(); }
        if (step === 2) { info.device = JSON.parse(td.decode(m)).device; info.key = secret; info.confirm = () => send(0, 0); return ready(); }
        const r = new DataView(m.buffer, m.byteOffset).getUint32(1), d = m.subarray(5), c = calls.get(r); if (!c) return;
        if (m[0] === 17) c.head = JSON.parse(td.decode(d)); else if (m[0] === 18) { c.parts.push(d); await send(4, r); } else if (m[0] === 19) { calls.delete(r); c.wake?.(); c.ok({ status: c.head.s, blob: new Blob(c.parts, { type: c.head.t }) }); }
        else if (m[0] === 20) { c.credit++; c.got++; c.progress?.(Math.min(1, c.got * CHUNK / Math.max(1, c.size))); c.wake?.(); c.wake = null; } else if (m[0] === 21) { calls.delete(r); c.wake?.(); c.no(new Error(lost)); }
      }
      function ready() { step = 9; clearTimeout(timer); line.info = info; ok(line); }
    });
  }
  const linkKey = s => S.importKey('raw', un64(s), 'HKDF', false, ['deriveBits']);
  if (typeof window === 'undefined' || !window.document) { globalThis.Tunnel = { open, linkKey }; return; }

  // ---------------------------------------------------------------- dans le navigateur
  const db = f => new Promise((ok, no) => { const q = indexedDB.open('imprelia', 1); q.onupgradeneeded = () => q.result.createObjectStore('serveurs', { keyPath: 'server' }); q.onerror = () => no(q.error); q.onsuccess = () => { const t = q.result.transaction('serveurs', 'readwrite'), r = f(t.objectStore('serveurs')); t.oncomplete = () => { q.result.close(); ok(r.result); }; t.onerror = () => no(t.error); }; });
  const base = location.origin.replace(/^http/, 'ws'), label = (() => { const u = navigator.userAgent, m = /iPhone/.test(u) ? 'iPhone' : /iPad/.test(u) ? 'iPad' : /Android/.test(u) ? 'Téléphone Android' : /Mac/.test(u) ? 'Mac' : /Windows/.test(u) ? 'PC Windows' : 'Appareil'; return m; })();
  let me = null, line = null, joining = null;
  function join() { return line && !line.dead ? Promise.resolve(line) : joining ||= open(base, me.server, me.id, me.key, false, label).then(l => { line = l; seal('ok'); if (l.info.server !== me.name) { me.name = l.info.server; db(s => s.put(me)); } l.onclose = () => seal('off'); return l; }).finally(() => joining = null); }
  const seal = s => { document.body.dataset.link = s; };
  net.remote = true;
  net.req = async (m, p, b, pr) => (await join()).req(m, '/api/' + p, b, pr);
  const urls = new Map(), keep = (p, u) => { urls.set(p, u); if (urls.size > 60) { const [k, v] = urls.entries().next().value; URL.revokeObjectURL(v); urls.delete(k); } return u; };
  net.image = (img, p) => { if (urls.has(p)) { img.src = urls.get(p); return; } net.req('GET', p).then(r => { if (r.status === 200) img.src = keep(p, URL.createObjectURL(r.blob)); else img.dispatchEvent(new Event('error')); }, () => img.dispatchEvent(new Event('error'))); };
  net.save = async (p, name) => { toast('Réception chiffrée du fichier.'); const r = await net.req('GET', p); if (r.status !== 200) throw new Error('Ce fichier n’a pas pu être reçu.'); const a = el('a', { href: URL.createObjectURL(r.blob), download: name }); a.click(); setTimeout(() => URL.revokeObjectURL(a.href), 60000); };
  net.forget = async () => { await db(s => s.delete(me.server)); line?.close(); location.replace('/'); };

  const show = (title, text, ...more) => { document.body.classList.add('gate'); document.body.dataset.tab = 'login'; $('#nav').hidden = true; $('#main').replaceChildren(...gatePage(title, text, el('div', {}, more))); };
  const busy = t => show(t, 'Tout ce que vous envoyez est chiffré sur cet appareil.', el('div', { class: 'linkbar' }, el('i')));
  const oops = e => { show(e.code === 'refus' ? 'Accès refusé' : 'Serveur injoignable', e.message, el('button', { class: 'btn big', onclick: begin }, 'Réessayer'), e.code === 'refus' && me && el('button', { class: 'quiet', onclick: net.forget }, 'Oublier ce serveur')); };
  async function begin() {
    try {
      const a = /^#a=([\w-]{16,40})\.([\w-]{8,40})\.([\w-]{40,60})$/.exec(location.hash);
      if (a) {
        // Le secret du lien disparait de l'adresse et de l'historique avant toute chose.
        history.replaceState(null, '', '/'); const ask = await new Promise(ok => show('Autoriser cet appareil', 'Il pourra imprimer sur votre serveur depuis n’importe où, avec votre mot de passe. N’acceptez que sur un appareil à vous.', el('button', { class: 'btn big', onclick: () => ok(true) }, 'Autoriser cet appareil'), el('button', { class: 'quiet', onclick: () => ok(false) }, 'Non'))); if (!ask) return show('Rien n’a été changé', 'Vous pouvez fermer cette page.');
        busy('Échange des clés'); const l = await open(base, a[1], a[2], await linkKey(a[3]), true, label); me = { server: a[1], id: l.info.device, key: l.info.key, name: l.info.server, person: l.info.person, used: Date.now() }; await db(s => s.put(me)); await l.info.confirm(); line = l; l.onclose = () => seal('off'); seal('ok'); navigator.storage?.persist?.();
      } else {
        const all = (await db(s => s.getAll())).sort((x, y) => y.used - x.used); if (!all.length) return show('Imprimez de partout', 'Demandez un lien d’accès à la personne qui gère les imprimantes, puis ouvrez-le sur cet appareil.');
        me = all.length === 1 ? all[0] : await new Promise(ok => show('Où imprimer ?', 'Choisissez un serveur.', all.map(x => el('button', { class: 'btn sec big', onclick: () => ok(x) }, x.name)))); busy('Liaison sécurisée avec ' + me.name); await join(); me.used = Date.now(); db(s => s.put(me));
      }
      opt.name = me.person; save(); start();
    } catch (e) { oops(e); }
  }
  if (!crypto?.subtle || !window.indexedDB) addEventListener('DOMContentLoaded', () => show('Navigateur trop ancien', 'Mettez à jour votre navigateur pour utiliser la liaison chiffrée.')); else addEventListener('DOMContentLoaded', begin);
})();
