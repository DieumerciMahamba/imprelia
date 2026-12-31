'use strict';
const $ = s => document.querySelector(s), main = $('#main');
const el = (t, a = {}, ...k) => { const e = document.createElement(t); for (const [n, v] of Object.entries(a)) { if (v == null || v === false) continue; if (n.startsWith('on')) e.addEventListener(n.slice(2), v); else if (n === 'class') e.className = v; else if (n in e && n !== 'list') e[n] = v; else e.setAttribute(n, v); } e.append(...k.flat().filter(x => x != null && x !== false)); return e; };
const svg = d => { const s = document.createElementNS('http://www.w3.org/2000/svg', 'svg'); s.setAttribute('viewBox', '0 0 24 24'); s.setAttribute('fill', 'none'); s.setAttribute('stroke', 'currentColor'); s.setAttribute('stroke-width', '1.7'); s.setAttribute('stroke-linecap', 'round'); s.setAttribute('stroke-linejoin', 'round'); s.setAttribute('aria-hidden', 'true'); const p = document.createElementNS('http://www.w3.org/2000/svg', 'path'); p.setAttribute('d', d); s.append(p); return s; };
const I = { up: 'M7 3h7l5 5v13H5V3h2M14 3v5h5M12 18v-7M9 14l3-3 3 3', dir: 'M3 6h6l2 2h10v11H3z', doc: 'M6 3h8l4 4v14H6zM14 3v4h4' };
let st = null, tab = 'print', files = [], opt = load(), path = '', folder = null, sending = null, sig = '', more = false;
function load() { try { return JSON.parse(localStorage.imp || '{}'); } catch { return {}; } }
const save = () => { try { localStorage.imp = JSON.stringify(opt); } catch { } };
const toast = m => { const t = $('#toast'); t.textContent = m; t.classList.add('on'); clearTimeout(toast.t); toast.t = setTimeout(() => t.classList.remove('on'), 4200); };
async function api(p, body, raw, method) {
  const r = await fetch('/api/' + p, body === undefined && !method ? {} : { method: method || 'POST', headers: { 'X-Imprelia': '1' }, body: raw ? body : JSON.stringify(body ?? {}) });
  const j = await r.json().catch(() => ({ ok: false, message: 'Réponse illisible du serveur.' }));
  if (!r.ok) throw new Error(j.message || 'Demande refusée.'); return j;
}
const act = async (f, ok) => { try { await f(); if (ok) toast(ok); await refresh(true); } catch (e) { toast(e.message === 'Failed to fetch' ? 'Le serveur ne répond pas.' : e.message); } };

async function refresh(force) {
  try {
    const s = await api('state'); st = s; document.title = $('#srv').textContent = s.server || 'Imprelia';
    $('#sub').textContent = s.needCode ? 'Accès protégé' : s.paused ? 'En pause : les documents attendront' : s.waiting ? `${s.waiting} document${s.waiting > 1 ? 's' : ''} en cours` : 'Prêt à imprimer';
    $('#nav').hidden = !!s.needCode; if (!s.needCode) {
      const n = s.mine.filter(j => j.canCancel).length; $('#n').hidden = !n; $('#n').textContent = n; $('#tf').hidden = !(s.folders.length || s.people); $('#tg').hidden = !(s.role || s.httpsPort && !s.secure || s.secure && s.people);
      const w = $('#who'); w.hidden = !s.people; w.textContent = s.me ? 'Quitter ' + s.me : 'Se connecter'; w.onclick = () => s.me ? act(() => api('logout', {})) : (tab = 'login', draw());
    }
    const x = JSON.stringify([s.needCode, tab === 'mine' ? s.mine : 0, s.me, s.folders, s.printers?.length, s.groups?.length]); if (force || x !== sig) { sig = x; if (force || !main.contains(document.activeElement) || tab === 'mine') { if (tab !== 'manage' || force) draw(); } }
  } catch { $('#sub').textContent = 'Le serveur ne répond pas'; }
}
document.querySelectorAll('nav button').forEach(b => b.onclick = () => { tab = b.dataset.t; draw(); refresh(); });
function draw() { if (!st) return; document.querySelectorAll('nav button').forEach(b => b.classList.toggle('on', b.dataset.t === tab)); main.replaceChildren(...(st.needCode ? code() : { print, mine, files: browse, help, login, manage: () => window.manage() }[tab]())); }

function code() { const i = el('input', { type: 'password', autocomplete: 'current-password', required: true }); return [el('form', { class: 'card', onsubmit: e => { e.preventDefault(); act(() => api('code', { password: i.value })); } }, el('h2', {}, 'Code d’accès'), el('p', { class: 'mut' }, 'Demandez-le à la personne qui gère les imprimantes.'), el('label', {}, 'Code', i), el('p'), el('button', { class: 'btn big' }, 'Entrer'))]; }
function login() { const n = el('input', { autocomplete: 'username', required: true }), p = el('input', { type: 'password', autocomplete: 'current-password', required: true }); return [el('form', { class: 'card', onsubmit: e => { e.preventDefault(); act(async () => { await api('login', { name: n.value, password: p.value }); tab = st.secure ? 'manage' : 'print'; }); } }, el('h2', {}, 'Se connecter'), el('div', { class: 'grid' }, el('label', {}, 'Nom', n), el('label', {}, 'Mot de passe', p)), el('p'), el('button', { class: 'btn big' }, 'Se connecter'))]; }

function add(l) { for (const f of l) { if (f.size > st.maxMb * 1048576) toast(`${f.name} dépasse ${st.maxMb} Mo.`); else files.push(f); } draw(); }
function print() {
  const inp = el('input', { type: 'file', multiple: true, accept: '.pdf,.txt,image/*,application/pdf,text/plain', onchange: e => add(e.target.files) });
  const drop = el('label', { class: 'drop', ondragover: e => { e.preventDefault(); drop.classList.add('over'); }, ondragleave: () => drop.classList.remove('over'), ondrop: e => { e.preventDefault(); add(e.dataTransfer.files); } }, svg(I.up), el('strong', {}, files.length ? 'Ajouter un autre document' : 'Choisir un document'), el('span', { class: 'mut' }, 'PDF, photo ou texte'), inp);
  if (!files.length) return [drop, el('p', { class: 'mut' }, 'Vous pouvez aussi imprimer directement depuis vos applications : voyez « Connecter ».')];
  const sel = (k, l, d) => el('select', { onchange: e => { opt[k] = e.target.value; save(); if (k === 'target') draw(); } }, l.map(([v, t]) => el('option', { value: v, selected: (opt[k] ?? d) === v }, t)));
  const p = st.printers.find(x => x.id === opt.target), g = st.groups.find(x => x.id === opt.target); if (!p && !g) opt.target = '';
  const color = p ? p.color : st.color, duplex = p ? p.duplex : st.duplex; const cop = el('input', { type: 'number', min: 1, max: 99, value: opt.copies || 1, inputMode: 'numeric', onchange: e => { opt.copies = Math.max(1, Math.min(99, +e.target.value || 1)); } });
  const pages = el('input', { placeholder: 'Toutes', value: opt.pages || '', onchange: e => opt.pages = e.target.value }), user = st.me ? null : el('input', { value: opt.user || '', placeholder: 'Pour reconnaître vos documents', maxLength: 60, onchange: e => { opt.user = e.target.value; save(); } }), pin = el('input', { inputMode: 'numeric', autocomplete: 'off', placeholder: 'Aucun', value: opt.pin || '', maxLength: 20, onchange: e => opt.pin = e.target.value });
  return [el('div', { class: 'card' }, files.map((f, i) => el('div', { class: 'file' }, el('span', {}, f.name), el('span', { class: 'mut', style: 'flex:none' }, size(f.size)), el('button', { class: 'quiet', onclick: () => { files.splice(i, 1); draw(); } }, 'Retirer')))), drop,
    el('div', { class: 'card' }, el('div', { class: 'grid' },
      el('label', {}, 'Imprimante', sel('target', [['', 'Choix automatique'], ...st.groups.map(x => [x.id, x.name]), ...st.printers.map(x => [x.id, x.name + (['ready', 'printing', 'warning', 'unknown'].includes(x.status) ? '' : ` (${x.message.toLowerCase()})`)])], '')), el('label', {}, 'Copies', cop),
      color && el('label', {}, 'Couleur', sel('color', [['auto', 'Comme le document'], ['mono', 'Noir et blanc']], 'auto')), duplex && el('label', {}, 'Recto verso', sel('sides', [['oneSided', 'Recto seul'], ['longEdge', 'Recto verso'], ['shortEdge', 'Recto verso, bord court']], 'oneSided')),
      ), el('details', { class: 'more', open: more, ontoggle: e => more = e.target.open }, el('summary', {}, 'Plus d’options'), el('div', { class: 'grid' },
      el('label', {}, 'Papier', sel('media', [['', 'Comme le document'], ...st.media.map(m => [m.id, m.label])], '')), el('label', {}, 'Qualité', sel('quality', [['draft', 'Brouillon'], ['normal', 'Normale'], ['high', 'Haute']], 'normal')), el('label', {}, 'Pages', pages), user && el('label', {}, 'Votre nom', user), el('label', {}, 'Code de retrait', pin), el('label', {}, 'Imprimer plus tard', el('input', { type: 'datetime-local', value: opt.at || '', onchange: e => opt.at = e.target.value }))))),
    sending ? el('div', { class: 'card' }, el('p', {}, sending.text), el('div', { class: 'bar' }, el('i', { style: `transform:scaleX(${sending.p})` }))) : el('button', { class: 'btn big stick', onclick: send }, files.length > 1 ? `Imprimer ${files.length} documents` : 'Imprimer')];
}
const size = n => n > 1048576 ? (n / 1048576).toFixed(1).replace('.', ',') + ' Mo' : Math.max(1, Math.round(n / 1024)) + ' Ko';
function upload(url, f, on) { return new Promise((ok, no) => { const x = new XMLHttpRequest(); x.open('POST', url); x.setRequestHeader('X-Imprelia', '1'); x.upload.onprogress = e => on(e.loaded / Math.max(1, e.total)); x.onload = () => { let j = {}; try { j = JSON.parse(x.responseText); } catch { } x.status < 300 ? ok(j) : no(new Error(j.message || 'Envoi refusé.')); }; x.onerror = () => no(new Error('L’envoi a été coupé. Le document n’a pas été imprimé.')); x.send(f); }); }
async function send() {
  const pin = opt.pin || ''; if (pin && pin.length < 4) return toast('Le code de retrait doit avoir au moins 4 chiffres.');
  const o = JSON.stringify({ copies: opt.copies || 1, color: opt.color || 'auto', sides: opt.sides || 'oneSided', quality: opt.quality || 'normal', media: opt.media || '', pageRanges: opt.pages || '' }); let done = 0; const total = files.length;
  try { while (files.length) { const f = files[0]; const u = new URLSearchParams({ name: f.name.replace(/\.[^.]+$/, ''), target: opt.target || '', options: o, user: opt.user || '' }); if (pin) u.set('pin', pin); if (opt.at) u.set('at', new Date(opt.at).toISOString()); await upload('/api/print?' + u, f, p => { sending = { p, text: `Envoi de ${f.name}` }; const b = main.querySelector('.bar i'); if (b) b.style.transform = `scaleX(${p})`; else draw(); }); files.shift(); done++; } sending = null; opt.pages = opt.pin = opt.at = ''; opt.copies = 1; tab = 'mine'; toast(pin ? 'Reçu. Entrez votre code devant l’imprimante.' : done > 1 ? `${done} documents reçus.` : 'Document reçu.'); }
  catch (e) { sending = null; toast(e.message); }
  refresh(true);
}
function mine() {
  if (!st.mine.length) return [el('div', { class: 'card' }, el('h2', {}, 'Aucun document pour l’instant'), el('p', { class: 'mut' }, 'Ceux que vous envoyez depuis cet appareil apparaîtront ici.'))];
  return st.mine.map(j => {
    const run = ['processing', 'printing', 'analyzing'].includes(j.state);
    return el('div', { class: 'card job ' + j.state }, j.preview ? el('img', { src: `/api/jobs/${j.id}/preview`, alt: '' }) : el('div', { class: 'ph' }), el('div', {}, el('strong', {}, j.name), el('div', { class: 'st' }, j.stateText + (j.state === 'completed' && j.printerName ? ` sur ${j.printerName}` : '')), el('div', { class: 'mut' }, j.pages ? `${j.impressions} face${j.impressions > 1 ? 's' : ''}` : ''), run && el('div', { class: 'bar' + (j.pagesPrinted ? '' : ' go') }, el('i', { style: j.pagesPrinted ? `transform:scaleX(${j.pagesPrinted / Math.max(1, j.impressions)})` : '' }))),
      el('div', {}, j.canRelease && el('button', { class: 'btn', onclick: () => { const p = j.needsPin ? prompt('Code de retrait') : ''; if (p !== null) act(() => api(`jobs/${j.id}/release`, { password: p }), 'L’impression commence.'); } }, 'Retirer'), j.scheduled && el('button', { class: 'quiet', onclick: () => act(() => api(`jobs/${j.id}/now`, {})) }, 'Maintenant'), j.canCancel && el('button', { class: 'quiet', onclick: () => confirm(`Annuler « ${j.name} » ?`) && act(() => api(`jobs/${j.id}/cancel`, {})) }, 'Annuler')));
  });
}
function browse() {
  if (!folder || !st.folders.some(f => f.id === folder.id)) { folder = null; path = ''; return [el('div', { class: 'card' }, el('h2', {}, 'Dossiers partagés'), st.folders.length ? st.folders.map(f => el('div', { class: 'it' }, svg(I.dir), el('button', { class: 'nm', onclick: () => { folder = f; path = ''; draw(); } }, f.name), el('span', { class: 'mut' }, { read: 'Lecture', deposit: 'Dépôt', write: 'Modification' }[f.right]))) : el('p', { class: 'mut' }, st.me ? 'Aucun dossier ne vous est ouvert.' : 'Connectez-vous pour voir vos dossiers.'))]; }
  const box = el('div', { class: 'card' }, el('p', { class: 'mut' }, 'Chargement')); const q = p => new URLSearchParams({ path: p }); const w = folder.right !== 'read', r = folder.right !== 'deposit';
  const up = el('input', { type: 'file', multiple: true, hidden: true, onchange: async e => { for (const f of e.target.files) try { await upload(`/api/folders/${folder.id}/upload?` + new URLSearchParams({ path, name: f.name }), f, p => $('#toast').textContent = `${f.name} ${Math.round(p * 100)} %`); toast(`${f.name} déposé.`); } catch (x) { toast(x.message); } draw(); } });
  if (r) api(`folders/${folder.id}/list?` + q(path)).then(l => box.replaceChildren(...(l.length ? l.map(i => { const p = path ? path + '/' + i.name : i.name; return el('div', { class: 'it' }, svg(i.folder ? I.dir : I.doc), i.folder ? el('button', { class: 'nm', onclick: () => { path = p; draw(); } }, i.name) : el('a', { href: `/api/folders/${folder.id}/file?` + q(p), download: i.name }, i.name), !i.folder && el('span', { class: 'mut' }, size(i.size)), i.printable && el('button', { class: 'quiet', onclick: () => act(() => api(`folders/${folder.id}/print?` + q(p), {}), 'Document envoyé à l’impression.') }, 'Imprimer'), folder.right === 'write' && el('button', { class: 'quiet', onclick: () => confirm(`Supprimer « ${i.name} » du serveur ? Cette action est définitive.`) && act(() => api(`folders/${folder.id}/delete?` + q(p), {})) }, 'Supprimer')); }) : [el('p', { class: 'mut' }, 'Ce dossier est vide.')]))).catch(e => box.replaceChildren(el('p', {}, e.message))); else box.replaceChildren(el('p', { class: 'mut' }, 'Vous pouvez déposer des fichiers ici, sans voir ceux des autres.'));
  return [el('div', { class: 'row' }, el('button', { class: 'btn sec', onclick: () => { if (path) path = path.split('/').slice(0, -1).join('/'); else folder = null; draw(); } }, 'Retour'), el('span', { class: 'crumb' }, [folder.name, ...path.split('/').filter(Boolean)].join(' / ')), up, w && el('button', { class: 'btn', onclick: () => up.click() }, 'Déposer'), folder.right === 'write' && el('button', { class: 'btn sec', onclick: () => { const n = prompt('Nom du nouveau dossier'); if (n) act(() => api(`folders/${folder.id}/mkdir?` + q(path ? path + '/' + n : n), {})); } }, 'Nouveau dossier')), box];
}
function help() {
  const d = (t, ...s) => el('details', {}, el('summary', {}, t), el('ol', {}, s.map(x => el('li', {}, x))));
  return [el('div', { class: 'card' }, el('h2', {}, 'Imprimer depuis vos applications'), el('p', { class: 'mut' }, 'Aucun pilote à installer. Restez sur le même réseau que le serveur.'),
    d('iPhone et iPad', 'Dans l’application, touchez Partager, puis Imprimer.', `Choisissez l’imprimante « ${st.smart} » dans la liste.`), d('Android', 'Dans l’application, ouvrez le menu, puis Imprimer.', 'Touchez la liste des imprimantes et choisissez l’imprimante du serveur. Si elle n’apparaît pas, activez le « Service d’impression par défaut » dans les paramètres d’Android.'), d('Windows 10 et 11', 'Ouvrez Paramètres, Bluetooth et appareils, Imprimantes et scanners.', 'Cliquez sur Ajouter un appareil et choisissez Imprelia.', el('span', {}, 'Si elle n’apparaît pas : Ajouter manuellement, par adresse, puis ', el('code', {}, st.ippUrl)), el('span', {}, 'Ou collez cette ligne dans PowerShell : ', el('code', {}, `Add-Printer -IppURL "${st.ippUrl}"`))), d('Mac', 'Réglages Système, Imprimantes et scanners, Ajouter une imprimante.', 'Choisissez Imprelia, avec « AirPrint » comme pilote.'))];
}
refresh(true); setInterval(() => document.hidden || refresh(), 2500); document.addEventListener('visibilitychange', () => document.hidden || refresh());
