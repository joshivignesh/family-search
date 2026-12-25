/* Family Search — results & history workspace.
 * Plain JS, no framework. API contract from project_memory.json.
 * Provider ids sent to /api/search: "serper", "perplexity-fast", "perplexity-standard".
 * (Perplexity fast/standard is a sub-toggle; the backend maps them to its single
 * "perplexity" provider with the search type. If the backend only accepts "serper"
 * and "perplexity", see open blockers in artifacts/phase_3/frontend_ui_v1.json.)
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

let lastSearch = null; // last successful search payload

async function api(path, opts) {
  const res = await fetch(path, Object.assign({ headers: { 'Accept': 'application/json' } }, opts));
  const text = await res.text();
  let data = null;
  try { data = text ? JSON.parse(text) : null; } catch (e) { data = null; }
  if (!res.ok) {
    const msg = data && (data.error || data.message) ? (data.error || data.message) : 'HTTP ' + res.status;
    throw new Error(msg);
  }
  return data;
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

async function loadIdentity() {
  try {
    const id = await api('/api/identity');
    const role = id.role || 'member';
    $('identity').className = 'identity-banner';
    $('identity').innerHTML =
      '<span class="role">' + esc(role) + '</span>' +
      '<span>' + esc(id.email || id.userId || '—') + '</span>' +
      '<span class="badge">' + esc(id.userId || '') + '</span>';
    return id;
  } catch (e) {
    $('identity').className = 'identity-banner empty';
    $('identity').textContent = 'Identity unavailable (' + e.message + ')';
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

async function loadModels() {
  const sel = $('modelPicker');
  try {
    const data = await api('/api/models');
    const top = (data && data.top10) || [];
    if (!top.length) { sel.innerHTML = '<option value="">(no models available)</option>'; return; }
    sel.innerHTML = top.map(m => {
      const label = esc(m.label || m.id) + (m.provider ? ' — ' + esc(m.provider) : '');
      const price = m.costInput || m.costOutput ? ' · in ' + fmtUsdPer1M(m.costInput) + '/1M in, out ' + fmtUsdPer1M(m.costOutput) + '/1M' : '';
      const badges = (m.badges || []).map(b => ' ' + b).join(' ');
      return '<option value="' + esc(m.id) + '"' + (m.available === false ? ' disabled' : '') + '>' +
        label + (m.available === false ? ' (retired)' : '') + ' — ' + (badges || '—') + price + '</option>';
    }).join('');
    return top;
  } catch (e) {
    sel.innerHTML = '<option value="">(models unavailable: ' + esc(e.message) + ')</option>';
    return [];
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
  if (!q) { $('error').textContent = 'Enter a query.'; return; }
  $('error').textContent = '';
  $('results').innerHTML = '<div class="empty">Searching…</div>';
  $('status').innerHTML = '';
  const body = { query: q, modelId: $('modelPicker').value || '', providerIds: currentProviderIds() };
  if (!body.providerIds.length) { $('error').textContent = 'Select at least one provider.'; return; }
  try {
    const data = await api('/api/search', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    lastSearch = data;
    const isDemo = String(data.mode || '').toLowerCase() === 'demo';
    setMode(data.mode || (isDemo ? 'demo' : 'live'));
    renderSearch(data);
  } catch (e) {
    $('results').innerHTML = '';
    $('error').textContent = 'Search failed: ' + e.message;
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
      if (!domain) { $('error').textContent = 'Result has no domain.'; return; }
      try {
        await api('/api/preferences', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ domain, action: btn.dataset.action, weight: 1 }) });
        $('error').textContent = '';
        await loadPrefs();
        await search({ query: data.query });
      } catch (e) { $('error').textContent = 'Rule failed: ' + e.message; }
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
        } catch (e) { $('error').textContent = 'Remove failed: ' + e.message; }
      });
    });
  } catch (e) { $('prefs').className = 'empty'; $('prefs').textContent = 'Preferences unavailable: ' + e.message; }
}

async function loadHistory() {
  const params = new URLSearchParams();
  const from = $('histFrom').value, to = $('histTo').value, q = $('histQ').value.trim(), topic = $('histTopic').value.trim();
  const id = await getIdentityUserId();
  if (id) params.set('userId', id);
  if (from) params.set('from', from);
  if (to) params.set('to', to);
  if (topic) params.set('topic', topic);
  if (q) params.set('q', q);
  params.set('limit', '50');
  try {
    const data = await api('/api/history?' + params.toString());
    const events = (data && data.events) || [];
    renderHistory(events);
  } catch (e) { $('history').className = 'empty'; $('history').textContent = 'History unavailable: ' + e.message; }
}

async function getIdentityUserId() {
  try { const id = await api('/api/identity'); return id.userId || ''; } catch (e) { return ''; }
}

function renderHistory(events) {
  const el = $('history');
  if (!events.length) { el.className = 'empty'; el.textContent = 'No events match the filters.'; return; }
  el.className = '';
  el.innerHTML = events.map(ev => {
    const date = ev.createdAt ? new Date(ev.createdAt).toLocaleString() : '—';
    const topics = (ev.topics || []).map(t => '<span class="badge">' + esc(t) + '</span>').join('');
    const rating = typeof ev.rating === 'number' && ev.rating > 0 ? ev.rating : '';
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
      '<div class="h-actions"><button class="replay" data-event-id="' + esc(ev.eventId) + '">Replay</button>' +
        '<button class="view" data-event-id="' + esc(ev.eventId) + '">View results</button></div>' +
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
      } catch (e) { $('error').textContent = 'Save failed: ' + e.message; }
    });
  });
  document.querySelectorAll('.history-item .replay').forEach(btn => {
    btn.addEventListener('click', async () => {
      const item = btn.closest('.history-item');
      const eventId = item.dataset.eventId;
      const q = item.querySelector('.h-query').textContent;
      $('q').value = q;
      await search({ query: q });
      $('results').scrollIntoView({ behavior: 'smooth', block: 'start' });
    });
  });
  document.querySelectorAll('.history-item .view').forEach(btn => {
    btn.addEventListener('click', () => {
      const item = btn.closest('.history-item');
      const q = item.querySelector('.h-query').textContent;
      $('q').value = q;
      search({ query: q });
      $('results').scrollIntoView({ behavior: 'smooth', block: 'start' });
    });
  });
}

function init() {
  const initialQ = new URLSearchParams(location.search).get('q');
  if (initialQ) $('q').value = initialQ;

  $('searchForm').addEventListener('submit', e => { e.preventDefault(); search(); });
  $('refreshPrefs').addEventListener('click', loadPrefs);
  $('refreshHistory').addEventListener('click', loadHistory);
  $('historyFilters').addEventListener('submit', e => { e.preventDefault(); loadHistory(); });
  $('history').addEventListener('click', e => {
    // event pips are clickable too: any click on the query text replays
  });

  (async () => {
    await Promise.all([loadIdentity(), loadHealth()]);
    await loadModels();
    await loadPrefs();
    await loadHistory();
    if (initialQ) search({ query: initialQ });
  })();
}

document.readyState === 'loading' ? document.addEventListener('DOMContentLoaded', init) : init();
