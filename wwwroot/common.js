// Appel d'API : renvoie le JSON, redirige vers la connexion si la session a expiré.
async function api(url, opts) {
  const r = await fetch(url, Object.assign({ headers: { 'Content-Type': 'application/json' }, credentials: 'same-origin' }, opts || {}));
  if (r.status === 401) { location.href = '/login.html'; throw new Error('Session expirée'); }
  if (!r.ok) {
    let t = ''; try { const j = await r.json(); t = j.detail || j.title || ''; } catch (e) {}
    throw new Error(t || 'Erreur ' + r.status);
  }
  const t = await r.text();
  return t ? JSON.parse(t) : null;
}
// Protège contre l'injection de code HTML dans les données affichées.
function esc(s) { return String(s == null ? '' : s).replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c])); }
function fmt(d) { return d ? new Date(d).toLocaleString('fr-FR') : '—'; }
function show(msg, type) {
  const el = document.getElementById('msg'); if (!el) return;
  el.textContent = msg || ''; el.className = 'msg' + (msg ? ' show ' + (type || 'err') : '');
}
function renderNav(active) {
  const links = [['index.html', 'Tableau de bord'], ['agents.html', 'Agents'], ['history.html', 'Historique'], ['simulator.html', 'Simulateur']];
  document.getElementById('nav').innerHTML = links.map(l => `<a href="/${l[0]}" class="${l[0] === active ? 'on' : ''}">${l[1]}</a>`).join('') +
    '<button class="ghost" id="logout">Déconnexion</button>';
  document.getElementById('logout').onclick = async () => { await fetch('/api/logout', { method: 'POST' }); location.href = '/login.html'; };
}
