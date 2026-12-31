'use strict';
// Transport des demandes. Sur le reseau local : appels directs. Depuis Internet, le meme objet passe par le tunnel chiffre.
window.net = {
  remote: false,
  req(method, path, body, progress) {
    return new Promise((ok, no) => {
      const x = new XMLHttpRequest(); x.open(method, '/api/' + path); x.responseType = 'blob'; if (method !== 'GET') x.setRequestHeader('X-Imprelia', '1');
      if (progress) x.upload.onprogress = e => progress(e.loaded / Math.max(1, e.total)); x.onload = () => ok({ status: x.status, blob: x.response }); x.onerror = () => no(new Error(progress ? 'L’envoi a été coupé. Rien n’a été imprimé.' : 'Le serveur ne répond pas.')); x.send(body ?? null);
    });
  },
  /** Affiche une image du serveur dans un element img. */
  image(img, path) { img.src = '/api/' + path; },
  async save(path, name) { const a = document.createElement('a'); a.href = '/api/' + path; a.download = name; a.click(); }
};
