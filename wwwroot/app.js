/* Family Search — results & history workspace.
 * Plain JS, no framework. API contract:
 *   GET  /api/identity   -> {userId,email,role,display_name?}
 *   GET  /api/models     -> {top10, all, updatedAt, source}
 *   POST /api/search     -> {mode, providers, results[], ...}
 *   GET  /api/history    -> {events:[{eventId, query, createdAt, topics[], resultCount, modelId, results[]?, ...}]}
 *   PATCH /api/history/{eventId}  (note/rating/topics)
 *   DELETE /api/history/{eventId}
 *   GET  /api/admin/aggregates  (admin only) -> {byUser?, byTopic?, byProvider?} counts
 *   GET  /api/preferences / POST /api/preferences / DELETE /api/preferences/{domain}
 */
'use strict';

const $ = id => document.getElementById(id);
const esc = s => String(s ?? '').replace(/[&<>"']/g, c => ({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const fmtUsdPer1M = v => (typeof v === 'number' && isFinite(v)) ? '$' + (v < 0.1 ? v.toFixed(4) : v.toFixed(2)) : '—';
const badgeClass = b => {
  const t = String(b || '').toLowerCase();
  if (t.includes('best')) return 'badge-best';
  if (t.includes('cheap')) return 'badge-cheap';
  if (t.includes('new')) return 'badge-new';
  if (t.includes('prem')) return 'badge-prem';
  return '';
};

class ApiError extends Error {
  constructor(msg, status) { super(msg); this.status = status; }
}

let lastSearch = null; // last successful search payload
let currentIdentity = null;
let allModels = [];
let top10Ids = new Set();
let historyCache = [];

async function api(path, opts) {
  const res = await fetch(path, Object.assign({ headers: { 'Accept': 'application/json' } }, opts));
  const text = await res.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch (e) { data = null; }
  if (!res.ok) {
    const msg = data && (data.error || data.message) ? (data.error || data.message) : 'HTTP ' + res.status;
    throw new ApiError(msg, res.status);
  }
  return data;
}

function friendlyError(e) {
  if (e instanceof ApiError || (e && e.status)) {
    const status = e.status;
    if (status === 403) return 'Access denied (403): you do not have permission to do that.';
    if (status === 429) return 'Rate limited (429): too many requests — please wait and retry.';
    if (status === 404) return 'Not found (404): the requested resource does not exist.';
    if (status === 401) return 'Unauthorized (401): authentication required.';
  }
  const raw = e && e.message ? e.message : 'Unknown error';
  return raw.replace(/^HTTP\s*/, '');
}

function setMode(mode) {
  const banner = $('modeBanner');
  const footer = $('footerMode');
  const isDemo = String(mode || '').toLowerCase() === 'demo';
  footer.textContent = 'Mode: ' + (isDemo ? 'DEMO FIXTURES' : 'LIVE');
  if (isDemo) {
    banner.hidden = false;
    banner.classList.remove('live');
    banner.textContent = 'DEMO FIXTURES — data is synthetic, no live providers. Do not trust it as real web search results.';
  } else {
    banner.hidden = false;
    banner.classList.add('live');
    banner.textContent = 'LIVE APIs — results come from configured providers.';
  }
  return isDemo;
}

function showError(msg) { $('error').textContent = msg || ''; }

async function loadIdentity() {
  try {
    const id = await api('/api/identity');
    currentIdentity = id;
    const role = id.role || 'member';
    const name = id.display_name || id.displayName || id.email || '—';
    $('identity').className = 'identity-banner';
    $('identity').innerHTML =
      '<span class="role">' + esc(role) + '</span>' +
      '<span>' + esc(name) + '</span>' +
      '<span class="badge">' + esc(id.userId || '') + '</span>';
    return id;
  } catch (e) {
    currentIdentity = null;
    $('identity').className = 'identity-banner empty';
    $('identity').textContent = 'Identity unavailable (' + friendlyError(e) + ')';
    return null;
  }
}

async function loadHealth() {
  try {
    const h = await api('/api/health');
    setMode(h.mode || 'demo');
    return h;
  } catch (e) {
    setMode('demo');
    return null;
  }
}

function modelOptionLabel(m, isTop10) {
  const label = (m.label || m.id || '') + (m.provider ? ' — ' + m.provider : '');
  const price = m.costInput || m.costOutput ? ' · in ' + fmtUsdPer1M(m.costInput) + '/1M · out ' + fmtUsdPer1M(m.costOutput) + '/1M' : '';
  const badges = (m.badges || []).map(b => ' ' + b).join(' ').trim();
  const topFlag = isTop10 ? ' ★ top 10' : '';
  const mid = [badges, topFlag].filter(Boolean).join(' · ');
  return label + (mid ? ' — ' + mid : '') + price;
}

async function loadModels() {
  const sel = $('modelPicker');
  try {
    const data = await api('/api/models');
    const all = (data && Array.isArray(data.all) && data.all.length) ? data.all
      : (data && Array.isArray(data.top10)) ? data.top10 : [];
    const top = (data && Array.isArray(data.top10)) ? data.top10 : [];
    top10Ids = new Set(top.map(m => m.id || m.Id));
    allModels = all;
    sel.innerHTML = '';
    if (!all.length) {
      sel.innerHTML = '<option value="">(no models available)</option>';
      return;
    }
    const frag = document.createDocumentFragment();
    for (const m of all) {
      const id = m.id || m.Id || '';
      const opt = document.createElement('option');
      opt.value = id;
      opt.textContent = modelOptionLabel(m, top10Ids.has(id)) + (m.available === false ? ' (retired)' : '');
      opt.disabled = m.available === false;
      opt.dataset.modelId = id;
      opt.dataset.label = (m.label || m.id || '').toLowerCase();
      opt.dataset.provider = (m.provider || '').toLowerCase();
      opt.dataset.badges = ((m.badges || []).join(' ')).toLowerCase();
      frag.appendChild(opt);
    }
    sel.appendChild(frag);
    applyModelFilter();
    return all;
  } catch (e) {
    sel.innerHTML = '<option value="">(models unavailable: ' + esc(friendlyError(e)) + ')</option>';
    return [];
  }
}

function applyModelFilter() {
  const sel = $('modelPicker');
  const q = ($('modelFilter').value || '').trim().toLowerCase();
  let visible = 0;
  for (const opt of sel.options) {
    if (!opt.value) { opt.hidden = true; continue; }
    const hay = (opt.dataset.label || '') + ' ' + (opt.dataset.provider || '') + ' ' + (opt.dataset.badges || '') + ' ' + (opt.value || '').toLowerCase();
    const show = !q || hay.includes(q);
    opt.hidden = !show;
    if (show) visible++;
  }
  // Keep selection valid: if current option is hidden, clear it
  if (sel.selectedIndex >= 0 && sel.options[sel.selectedIndex] && sel.options[sel.selectedIndex].hidden) {
    sel.value = '';
  }
  if (!visible && q) { /* no matches — leave empty selection; note in filter placeholder */
  }
}

function currentProviderIds() {
  const ids = [];
  if ($('prov-serper').checked) ids.push('serper');
  if ($('prov-perplexity-fast').checked) ids.push('perplexity-fast');
  if ($('prov-perplexity-standard').checked) ids.push('perplexity-standard');
  return ids;
}

async function search(opts) {
  opts = opts || {};
  const q = opts.query !== undefined ? opts.query : $('q').value.trim();
  if (!q) { showError('Enter a query.'); return; }
  showError('');
  $('results').innerHTML = '<div class="empty">Searching…</div>';
  $('status').innerHTML = '';
  const body = { query: q, modelId: $('modelPicker').value || '', providerIds: currentProviderIds() };
  if (!body.providerIds.length) { showError('Select at least one provider.'); return; }
  try {
    const data = await api('/api/search', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    lastSearch = data;
    const isDemo = String(data.mode || '').toLowerCase() === 'demo';
    setMode(data.mode || (isDemo ? 'demo' : 'live'));
    renderSearch(data);
    await Promise.all([loadHistory(), loadAdmin()]);
  } catch (e) {
    $('results').innerHTML = '';
    showError('Search failed: ' + friendlyError(e));
  }
}

function renderSearch(data) {
  const demo = String(data.mode || '').toLowerCase() === 'demo';
  const providers = (data.providers || []).map(p => {
    const name = typeof p === 'string' ? p : (p.name || p.id || 'provider');
    const count = typeof p === 'object' ? (p.count !== undefined ? p.count : (Array.isArray(p.hits) ? p.hits.length : '—')) : '—';
    const ms = typeof p === 'object' && p.ms !== undefined ? ' / ' + p.ms + 'ms' : '';
    return '<span class="badge">' + esc(name) + ' ' + esc(count) + ' hits' + esc(ms) + (typeof p === 'object' && p.error ? ' ERROR' : '') + '</span>';
  }).join('');
  $('status').innerHTML =
    (demo ? '<span class="badge demo">DEMO FIXTURES</span>' : '<span class="badge live">LIVE</span>') +
    providers +
    (data.elapsedMs != null ? '<span class="badge">' + esc(data.elapsedMs) + 'ms</span>' : '') +
    (data.eventId ? '<span class="badge">event ' + esc(data.eventId) + '</span>' : '');

  const results = data.results || [];
  if (!results.length) { $('results').innerHTML = '<div class="empty">No results.</div>'; return; }
  $('results').innerHTML = results.map(r => {
    const p = r.parts || {};
    const badges = (r.seenIn || []).map(s => '<span class="badge">' + esc(s) + '</span>').join('');
    const src = fmt(p.source ?? p.sourceScore); const text = fmt(p.text ?? p.textScore);
    const rec = fmt(p.recency ?? p.dateScore); const pref = fmt(p.preference ?? p.prefScore);
    return '<article class="result" data-domain="' + esc(r.domain || '') + '">' +
      '<h2><a href="' + esc(r.url || '#') + '" target="_blank" rel="noopener noreferrer">' + esc(r.title || r.url || '(untitled)') + '</a></h2>' +
      '<div class="url">' + esc(r.url || '') + (r.date ? ' · ' + esc(r.date) : '') + (r.domain ? ' · ' + esc(r.domain) : '') + '</div>' +
      '<p class="snippet">' + esc(r.snippet || '') + '</p>' +
      '<div class="meta">' + badges +
        '<span class="score">score ' + fmt(r.score) + ' = src ' + src + ' + text ' + text + ' + date ' + rec + ' + pref ' + pref + '</span>' +
        '<span class="actions">' +
          '<button data-action="boost">Boost</button>' +
          '<button data-action="demote">Demote</button>' +
          '<button data-action="pin">Pin</button>' +
          '<button data-action="block">Block</button>' +
        '</span></div></article>';
  }).join('');

  document.querySelectorAll('.actions button').forEach(btn => {
    btn.addEventListener('click', async () => {
      const domain = btn.closest('.result').dataset.domain;
      if (!domain) { showError('Result has no domain.'); return; }
      try {
        await api('/api/preferences', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ domain, action: btn.dataset.action, weight: 1 }) });
        showError('');
        await loadPrefs();
        await search({ query: data.query });
      } catch (e) { showError('Rule failed: ' + friendlyError(e)); }
    });
  });

  function fmt(v) { return (typeof v === 'number' && isFinite(v)) ? v.toFixed(3) : (v ?? '—'); }
}

async function loadPrefs() {
  try {
    const data = await api('/api/preferences');
    const rules = (Array.isArray(data) ? data : (data.rules || data.preferences || data.items || []));
    const el = $('prefs');
    if (!rules.length) { el.className = 'empty'; el.innerHTML = 'None yet. Use Boost / Demote / Pin / Block on any result.'; return; }
    el.className = '';
    el.innerHTML = rules.map(r => '<div class="rule"><code>' + esc(r.domain) + '</code><span class="action-pill">' + esc(r.action) + '</span><button class="remove-rule" data-remove="' + esc(r.domain) + '">remove</button></div>').join('');
    document.querySelectorAll('[data-remove]').forEach(btn => {
      btn.addEventListener('click', async () => {
        try {
          await api('/api/preferences/' + encodeURIComponent(btn.dataset.remove), { method: 'DELETE' });
          await loadPrefs();
          if (lastSearch && lastSearch.query) await search({ query: lastSearch.query });
        } catch (e) { showError('Remove failed: ' + friendlyError(e)); }
      });
    });
  } catch (e) { $('prefs').className = 'empty'; $('prefs').textContent = 'Preferences unavailable: ' + friendlyError(e); }
}

async function loadHistory() {
  const params = new URLSearchParams();
  const from = $('histFrom').value, to = $('histTo').value, q = $('histQ').value.trim(), topic = $('histTopic').value.trim();
  if (from) params.set('from', from);
  if (to) params.set('to', to);
  if (topic) params.set('topic', topic);
  if (q) params.set('q', q);
  params.set('limit', '50');
  try {
    const data = await api('/api/history?' + params.toString());
    const events = (data && data.events) || [];
    historyCache = events;
    renderHistory(events);
  } catch (e) { $('history').className = 'empty'; $('history').textContent = 'History unavailable: ' + friendlyError(e); }
}

async function getIdentityUserId() {
  try { const id = await api('/api/identity'); return id.userId || ''; } catch (e) { return ''; }
}

function snapshotBlock(ev) {
  const results = Array.isArray(ev.results) ? ev.results : [];
  if (!results.length) {
    return '<div class="snapshot"><div class="snapshot-empty">No snapshot stored for this event.</div></div>';
  }
  const rows = results.map(r => {
    const title = (r && (r.title || r.url)) || '(untitled)';
    const url = (r && r.url) || '';
    const snippet = (r && (r.snippet ?? r.text)) || '';
    const domain = (r && r.domain) || '';
    const source = (r && (r.source ?? r.origin)) || '';
    return '<article class="snap-result"><h3>' + (url ? '<a href="' + esc(url) + '" target="_blank" rel="noopener noreferrer">' + esc(title) + '</a>' : esc(title)) + '</h3>' +
      '<div class="url">' + esc(url) + (domain ? ' · ' + esc(domain) : '') + (source ? ' · ' + esc(source) : '') + '</div>' +
      (snippet ? '<p class="snippet">' + esc(snippet) + '</p>' : '') +
      '</article>';
  }).join('');
  return '<div class="snapshot">' + rows + '</div>';
}

function renderHistory(events) {
  const el = $('history');
  if (!events.length) { el.className = 'empty'; el.textContent = 'No events match the filters.'; return; }
  el.className = '';
  el.innerHTML = events.map(ev => {
    const date = ev.createdAt ? new Date(ev.createdAt).toLocaleString() : '—';
    const topics = (ev.topics || []).map(t => '<span class="badge">' + esc(t) + '</span>').join('');
    const rating = typeof ev.rating === 'number' && ev.rating > 0 ? ev.rating : '';
    const hasSnapshot = Array.isArray(ev.results) && ev.results.length > 0;
    return '<div class="history-item" data-event-id="' + esc(ev.eventId) + '">' +
      '<div class="h-query">' + esc(ev.query || '(untitled)') + '</div>' +
      '<div class="h-meta"><span>' + esc(date) + '</span><span>' + esc(ev.resultCount ?? 0) + ' results</span><span>model ' + esc(ev.modelId || '—') + '</span>' + (ev.clickedUrl ? '<span>clicked ' + esc(ev.clickedUrl) + '</span>' : '') + '</div>' +
      '<div class="h-meta">' + topics + '</div>' +
      '<div class="h-notes">' +
        '<input type="text" class="note-input" placeholder="Add a note…" value="' + esc(ev.notes || '') + '" aria-label="Note">' +
        '<select class="rating-select" aria-label="Rating">' +
          [0,1,2,3,4,5].map(n => '<option value="' + n + '"' + (n === rating ? ' selected' : '') + '>' + (n ? n + ' / 5' : 'rate…') + '</option>').join('') +
        '</select>' +
        '<button class="save-note">Save</button>' +
      '</div>' +
      '<div class="h-actions">' +
        '<button class="view" data-event-id="' + esc(ev.eventId) + '">View results</button>' +
        '<button class="replay" data-event-id="' + esc(ev.eventId) + '">Replay</button>' +
        '<button class="delete" data-event-id="' + esc(ev.eventId) + '">Delete</button>' +
      '</div>' +
      '<div class="snapshot-slot" data-event-id="' + esc(ev.eventId) + '" hidden></div>' +
      '</div>';
  }).join('');

  document.querySelectorAll('.history-item .save-note').forEach(btn => {
    btn.addEventListener('click', async () => {
      const item = btn.closest('.history-item');
      const eventId = item.dataset.eventId;
      const note = item.querySelector('.note-input').value;
      const rating = parseInt(item.querySelector('.rating-select').value, 10) || 0;
      try {
        await api('/api/history/' + encodeURIComponent(eventId), { method: 'PATCH', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ note, rating }) });
        btn.textContent = 'Saved ✓';
        setTimeout(() => { btn.textContent = 'Save'; }, 1500);
        await loadHistory();
      } catch (e) { showError('Save failed: ' + friendlyError(e)); }
    });
  });
  document.querySelectorAll('.history-item .replay').forEach(btn => {
    btn.addEventListener('click', async () => {
      const item = btn.closest('.history-item');
      const q = item.querySelector('.h-query').textContent;
      $('q').value = q;
      await search({ query: q });
      $('results').scrollIntoView({ behavior: 'smooth', block: 'start' });
    });
  });
  document.querySelectorAll('.history-item .view').forEach(btn => {
    btn.addEventListener('click', () => {
      const item = btn.closest('.history-item');
      const eventId = item.dataset.eventId;
      const slot = item.querySelector('.snapshot-slot');
      const ev = historyCache.find(e => String(e.eventId) === String(eventId));
      if (!ev) { slot.hidden = false; slot.innerHTML = '<div class="snapshot-empty">Snapshot unavailable.</div>'; return; }
      if (slot.hidden) {
        slot.innerHTML = snapshotBlock(ev);
        slot.hidden = false;
        btn.textContent = 'Hide results';
      } else {
        slot.hidden = true;
        slot.innerHTML = '';
        btn.textContent = 'View results';
      }
    });
  });
  document.querySelectorAll('.history-item .delete').forEach(btn => {
    btn.addEventListener('click', async () => {
      const item = btn.closest('.history-item');
      const eventId = item.dataset.eventId;
      const q = item.querySelector('.h-query').textContent;
      if (!window.confirm('Delete this history event? "' + q + '"')) return;
      try {
        await api('/api/history/' + encodeURIComponent(eventId), { method: 'DELETE' });
        await loadHistory();
      } catch (e) { showError('Delete failed: ' + friendlyError(e)); }
    });
  });
}

function renderAggregates(data) {
  const el = $('adminBody');
  const groups = [
    ['By user', data && (data.byUser || data.by_user || data.users)],
    ['By topic', data && (data.byTopic || data.by_topic || data.topics)],
    ['By provider', data && (data.byProvider || data.by_provider || data.providers)],
  ];
  const sections = groups.map(([title, arr]) => {
    if (!Array.isArray(arr) || !arr.length) return '';
    const rows = arr.map(r => {
      const key = (r && (r.key ?? r.name ?? r.userId ?? r.topic ?? r.provider ?? r.label)) ?? '—';
      const count = (r && (r.count ?? r.total ?? r.events ?? 0)) ?? 0;
      return '<div class="agg-row"><span class="agg-key">' + esc(key) + '</span><span class="agg-count">' + esc(count) + '</span></div>';
    }).join('');
    return '<h3 class="agg-title">' + esc(title) + '</h3>' + rows;
  }).filter(Boolean).join('');
  if (!sections) { el.className = 'empty'; el.textContent = 'No aggregates reported.'; return; }
  el.className = '';
  el.innerHTML = '<div class="admin-grid">' + sections + '</div>';
}

async function loadAdmin() {
  const panel = $('adminPanel');
  const role = (currentIdentity && currentIdentity.role) || '';
  if (String(role).toLowerCase() !== 'admin') { panel.hidden = true; return; }
  panel.hidden = false;
  try {
    const data = await api('/api/admin/aggregates');
    renderAggregates(data);
  } catch (e) {
    $('adminBody').className = 'empty';
    $('adminBody').textContent = 'Aggregates unavailable: ' + friendlyError(e);
  }
}

function init() {
  const initialQ = new URLSearchParams(location.search).get('q');
  if (initialQ) $('q').value = initialQ;

  $('searchForm').addEventListener('submit', e => { e.preventDefault(); search(); });
  $('refreshPrefs').addEventListener('click', loadPrefs);
  $('refreshHistory').addEventListener('click', loadHistory);
  $('historyFilters').addEventListener('submit', e => { e.preventDefault(); loadHistory(); });
  $('refreshAdmin').addEventListener('click', loadAdmin);
  $('modelFilter').addEventListener('input', applyModelFilter);

  (async () => {
    await Promise.all([loadIdentity(), loadHealth()]);
    await loadModels();
    await loadPrefs();
    await loadHistory();
    await loadAdmin();
    if (initialQ) search({ query: initialQ });
  })();
}

document.readyState === 'loading' ? document.addEventListener('DOMContentLoaded', init) : init();
