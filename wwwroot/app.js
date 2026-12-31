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
  if (t.includes('free') || t.includes('cheap')) return 'badge-cheap';
  if (t.includes('new')) return 'badge-new';
  if (t.includes('prem') || t.includes('effic')) return 'badge-eff';
  return '';
};

function safeHref(value) {
  try {
    const u = new URL(String(value || ''), location.href);
    return (u.protocol === 'http:' || u.protocol === 'https:') ? u.href : '#';
  } catch (_) { return '#'; }
}

class ApiError extends Error {
  constructor(msg, status, data) { super(msg); this.status = status; this.data = data; }
}

let lastSearch = null; // last successful search payload
let currentIdentity = null;
let currentHealth = null;
let allModels = [];
let top10Ids = new Set();
let historyCache = [];

async function api(path, opts) {
  const method = ((opts && opts.method) || 'GET').toUpperCase();
  const bodyText = String((opts && opts.body) || '');
  const rlStart = performance.now();
  let resStatus = 0;
  const explicit = path === '/api/search' || path === '/api/agent' || path === '/api/rerank'
    || (path === '/api/summarize' && (bodyText.includes('knowledgeOnly') || bodyText.includes('eventId')));
  try {
    const res = await fetch(path, Object.assign({ headers: { 'Accept': 'application/json' } }, opts));
    resStatus = res.status;
    const text = await res.text();
    let data = null;
    try { data = text ? JSON.parse(text) : null; } catch (e) { data = null; }
    if (!res.ok) {
      const msg = data && (data.error || data.message || data.Error || data.Message)
        ? (data.error || data.message || data.Error || data.Message) : 'HTTP ' + res.status;
      throw new ApiError(msg, res.status, data);
    }
    return data;
  } finally {
    // Catch-all for other mutating browser requests (domain rules, history note/delete, click tracking)
    // so no state-changing request goes unlogged, without double-logging the explicit call sites.
    if (method !== 'GET' && !explicit && typeof logRequest === 'function') {
      logRequest({ action: 'request', query: (typeof $ === 'function' && $('q') ? $('q').value.trim() : ''),
        providers: [method], model: '', mode: path, status: resStatus >= 200 && resStatus < 300 ? 'ok' : 'error',
        ms: Math.round(performance.now() - rlStart), results: 0, message: method + ' ' + path + ' → ' + (resStatus || 'network error') });
    }
  }
}

function friendlyError(e) {
  if (e instanceof ApiError || (e && e.status)) {
    const status = e.status;
    if (status === 403) return 'Access denied (403): you do not have permission to do that.';
    if (status === 404) return 'Not found (404): the requested resource does not exist.';
    if (status === 401) return 'Unauthorized (401): authentication required.';
    if (status === 429) {
      const retry = e.data && e.data.retryAfterSeconds ? ' Retry in ' + e.data.retryAfterSeconds + 's.' : '';
      return 'Rate limited (429): too many requests — please wait and retry.' + retry;
    }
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
    banner.textContent = 'DEMO FIXTURES — synthetic sample results from demo-serper + demo-perplexity; no live search providers are connected yet.';
  } else {
    banner.hidden = false;
    banner.classList.add('live');
    banner.textContent = 'LIVE APIs — results come from configured Serper / Perplexity providers.';
  }
  return isDemo;
}

function showError(msg) {
  const el = $('error');
  if (msg && msg.startsWith('Search failed')) {
    el.innerHTML = esc(msg) + ' <button type="button" class="ghost" id="retryBtn">Retry</button>';
    const retry = $('retryBtn');
    if (retry) retry.addEventListener('click', () => search());
  } else {
    el.textContent = msg || '';
  }
}

function showInfo(msg) {
  const error = $('error');
  if (error) error.textContent = '';
  const el = $('status');
  if (el) el.textContent = msg || '';
}

/* Browser request log: local-only, grouped by query + action so repeats collapse. */
const RL_KEY = 'familySearchRequestLog:v1';
const RL_ENABLE_KEY = 'familySearchLogEnabled:v1';
const RL_MAX_GROUPS = 40, RL_MAX_PER_GROUP = 20, RL_MAX_BYTES = 200000;
let rlMemory = [];
function rlIsEnabled() { try { return localStorage.getItem(RL_ENABLE_KEY) !== '0'; } catch (e) { return true; } }
function rlNormalize(q) { return String(q || '').trim().toLowerCase().replace(/\s+/g, ' ').replace(/[.!?]+$/, '').slice(0, 120); }
function rlGroupKey(e) {
  return [rlNormalize(e.query), e.action || 'search', e.mode || '', e.lens || '',
    [...new Set(e.providers || [])].sort().join(',')].join('|');
}
function rlValid(e) {
  return e && typeof e === 'object' && typeof e.id === 'string' && typeof e.ts === 'string'
    && !isNaN(Date.parse(e.ts)) && typeof e.query === 'string'
    && Number.isFinite(Number(e.ms)) && Number(e.ms) >= 0
    && Number.isFinite(Number(e.results)) && Number(e.results) >= 0;
}
function rlClean(e) {
  return {
    id: String(e.id).slice(0, 40), ts: String(e.ts).slice(0, 30),
    action: String(e.action || 'search').slice(0, 24), query: String(e.query || '').slice(0, 500),
    providers: Array.isArray(e.providers) ? e.providers.slice(0, 8).map(String) : [],
    model: String(e.model || '').slice(0, 120), mode: String(e.mode || '').slice(0, 24),
    lens: String(e.lens || '').slice(0, 24), eventId: String(e.eventId || '').slice(0, 40),
    status: String(e.status || 'ok').slice(0, 20), ms: Math.max(0, Math.round(Number(e.ms) || 0)),
    results: Math.max(0, Math.round(Number(e.results) || 0)), message: String(e.message || '').slice(0, 140)
  };
}
function rlPrune(entries) {
  const cutoff = Date.now() - 30 * 86400000;
  const clean = entries.filter(e => rlValid(e) && Date.parse(e.ts) >= cutoff)
    .map(rlClean).sort((a, b) => String(b.ts).localeCompare(String(a.ts)));
  const kept = [];
  const counts = new Map();
  for (const e of clean) {
    const k = rlGroupKey(e);
    if (counts.size >= RL_MAX_GROUPS && !counts.has(k)) continue;
    const n = counts.get(k) || 0;
    if (n >= RL_MAX_PER_GROUP) continue;
    counts.set(k, n + 1);
    kept.push(e);
  }
  while (kept.length > 1 && JSON.stringify(kept).length > RL_MAX_BYTES) kept.pop();
  return kept;
}
function rlLoad() {
  try {
    const raw = localStorage.getItem(RL_KEY);
    if (!raw) return [];
    const arr = JSON.parse(raw);
    return Array.isArray(arr) ? rlPrune(arr) : [];
  } catch (e) { return rlMemory; }
}
function rlSave(entries) {
  rlMemory = entries;
  try { localStorage.setItem(RL_KEY, JSON.stringify(entries)); } catch (e) { /* memory-only fallback */ }
}
function logRequest(partial) {
  if (!rlIsEnabled()) return;
  const entry = Object.assign({
    id: 'rl_' + Date.now().toString(36) + '_' + Math.random().toString(36).slice(2, 6),
    ts: new Date().toISOString(), action: 'search', query: '', providers: [],
    model: '', mode: '', status: 'ok', ms: 0, results: 0, message: ''
  }, partial);
  rlSave(rlPrune([entry].concat(rlLoad())));
  renderRequestLog();
}
function rlTime(iso) {
  const d = new Date(iso);
  return isNaN(d.getTime()) ? '' : d.toLocaleTimeString([], { hour: '2-digit', minute: '2-digit', second: '2-digit' });
}
function renderRequestLog() {
  const body = $('requestLogBody');
  const count = $('rlCount');
  const toggle = $('rlEnabled');
  if (!body) return;
  if (toggle) toggle.checked = rlIsEnabled();
  if (!rlIsEnabled()) {
    body.className = 'empty';
    body.textContent = 'Browser logging is off — no requests are recorded.';
    if (count) count.textContent = 'off';
    return;
  }
  const entries = rlLoad();
  if (!entries.length) {
    body.className = 'empty';
    body.textContent = 'No searches logged yet.';
    if (count) count.textContent = '0 runs';
    return;
  }
  body.className = '';
  const groups = new Map();
  entries.forEach((e, idx) => {
    const key = rlGroupKey(e);
    if (!groups.has(key)) groups.set(key, []);
    groups.get(key).push({ e, idx });
  });
  const rlDot = e => '<span class="rl-dot ' + (/^[a-z-]+$/.test(String(e.status)) ? esc(e.status) : 'off') + '" title="' + esc(e.status) + '"></span>';
  const html = [...groups.entries()].map(([key, items]) => {
    const latest = items[0].e, prior = items.slice(1);
    const chips = (latest.providers || []).map(p => '<span class="rl-chip provider">' + esc(p) + '</span>').join('');
    const modelChip = latest.model ? '<span class="rl-chip">' + esc(latest.model) + '</span>' : '';
    const lensChip = latest.lens ? '<span class="rl-chip lens">' + esc(latest.lens) + '</span>' : '';
    const statusDot = rlDot(latest);
    const okCount = items.filter(x => x.e.status === 'ok').length;
    const errCount = items.length - okCount;
    const summaryChip = items.length > 1
      ? '<span class="rl-chip">' + okCount + '/' + items.length + ' ok' + (errCount ? ' · ' + errCount + ' err' : '') + '</span>' : '';
    const histLink = latest.eventId
      ? '<button type="button" class="rl-history-link" data-rl-history="' + esc(latest.eventId) + '" title="Scroll to this run in server History">History</button>' : '';
    const msg = latest.message ? '<div class="rl-prior-row"><span>' + esc(latest.message) + '</span></div>' : '';
    let priorHtml = '';
    if (prior.length) {
      const rows = prior.map(({ e }) => '<div class="rl-prior-row">' +
        rlDot(e) + '<span>' + esc(rlTime(e.ts)) + '</span><span>' + esc(e.status) + '</span>' +
        '<span>' + esc(e.ms) + 'ms · ' + esc(e.results) + ' results</span>' +
        '<span>' + esc(e.message || e.model || '') + '</span></div>').join('');
      priorHtml = '<details class="rl-prior"><summary>' + prior.length + ' earlier ' + (prior.length === 1 ? 'attempt' : 'attempts') +
        ' · latest ' + esc(rlTime(latest.ts)) + '</summary>' + rows + '</details>';
    }
    return '<div class="rl-group"><div class="rl-group-head">' + statusDot +
      '<span class="rl-query" title="' + esc(latest.query) + '">' + esc(latest.query) + '</span>' +
      '<span class="rl-action">' + esc(latest.action) + '</span>' + chips + modelChip + lensChip + summaryChip + histLink +
      '<span class="rl-meta">' + esc(latest.ms) + 'ms · ' + esc(latest.results) + ' results · ' + esc(rlTime(latest.ts)) + '</span>' +
      '<button type="button" class="rl-clear-group" data-rl-key="' + esc(key) + '" aria-label="Remove this query group" title="Remove this query group">×</button></div>' +
      msg + priorHtml + '</div>';
  }).join('');
  body.innerHTML = html;
  const kb = (JSON.stringify(entries).length / 1024).toFixed(1);
  if (count) count.textContent = groups.size + ' groups · ' + entries.length + ' runs · ' + kb + ' KB (local · 30d max)';
}
function rlClearGroupKey(key) {
  rlSave(rlLoad().filter(e => rlGroupKey(e) !== key));
  renderRequestLog();
}
function rlClearAll() {
  if (!window.confirm('Clear all browser request logs on this device? Server History is not affected.')) return;
  rlSave([]);
  renderRequestLog();
}

async function askModelOnly(query, modelOverride) {
  showError('');
  const rlStart = performance.now();
  $('results').innerHTML = '<div class="empty">Asking model from its own knowledge (no live search)…</div>';
  $('answerPanel').hidden = true;
  try {
    const modelId = modelOverride || $('modelPicker').value || '';
    const r = await api('/api/summarize', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ query, modelId, knowledgeOnly: true })
    });
    logRequest({ action: 'summarize', query, providers: [], model: modelId, mode: 'knowledge',
      status: r.status === 'generated' ? 'ok' : 'unavailable', ms: Math.round(performance.now() - rlStart),
      results: r.status === 'generated' ? 1 : 0, message: r.message || '' });
    if (r.status === 'generated') {
      showInfo('Model knowledge only — no live search, no citations.');
      $('results').innerHTML = '<section class="answer-panel" id="knowledgeAnswer">' +
        '<div class="answer-label">Model knowledge only · ' + esc(r.provider || 'model') + ' · ' + esc(r.modelId || modelId) + '</div>' +
        '<div class="answer-body">' + renderMarkdown(r.text || '', []) + '</div>' +
        '<div class="hint">' + esc(r.message || 'No live web access; verify time-sensitive facts.') + '</div>' +
        '</section>';
    } else {
      showError(r.message || 'Model could not answer.');
      $('results').innerHTML = '';
    }
  } catch (e) {
    logRequest({ action: 'summarize', query, providers: [], model: $('modelPicker').value || '', mode: 'knowledge',
      status: 'error', ms: Math.round(performance.now() - rlStart), results: 0, message: friendlyError(e) });
    showError(friendlyError(e)); showInfo(''); $('results').innerHTML = '';
  }
}

async function runAgent() {
  const query = ($('q').value || '').trim();
  if (!query) { showError('Enter a question first.'); return; }
  showError('');
  const rlStart = performance.now();
  showInfo('Agent running — model is searching and composing an answer (free reasoning models can take up to 55s)…');
  $('results').innerHTML = '<div class="empty">Agent is deciding what to search and answering…</div>';
  $('answerPanel').hidden = true;
  try {
    const r = await api('/api/agent', {
      method: 'POST',
      headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ query, modelId: $('modelPicker').value || '' })
    });
    logRequest({ action: 'agent', query, providers: ['agent'], model: $('modelPicker').value || '', mode: 'agent',
      status: r.status === 'generated' ? 'ok' : 'unavailable', ms: Math.round(performance.now() - rlStart),
      results: (r.sources || []).length, message: r.message || (r.status === 'generated' ? (r.steps || []).length + ' web_search steps' : '') });
    if (r.status !== 'generated') { showError(r.message || 'Agent could not answer.'); $('results').innerHTML = ''; return; }
    showInfo(r.message || '');
    const steps = (r.steps || []).map(s => '<li>' + esc(s.tool) + ': ' + esc(s.query) + ' (' + s.resultCount + ' sources, ' + s.ms + 'ms)</li>').join('');
    const sources = (r.sources || []).map((s, i) =>
      '<li>' + (s.url ? '<a href="' + esc(safeHref(s.url)) + '" target="_blank" rel="noopener noreferrer">' + esc(s.title || s.domain || 'source') + '</a>' : esc(s.title || 'source')) +
      (s.domain ? ' · ' + esc(s.domain) : '') + '</li>').join('');
    $('results').innerHTML = '<section class="answer-panel" id="agentAnswer">' +
      '<div class="answer-label">Agent answer · ' + esc(r.modelId || '') + ' · ' + esc(r.provider || '') + (r.attempts > 1 ? ' · failover (' + esc(r.attempts) + ' models tried)' : '') + '</div>' +
      '<div class="answer-body">' + renderMarkdown(r.text, r.sources) + '</div>' +
      (steps ? '<details class="snippet-more"><summary>' + (r.steps || []).length + ' web_search steps</summary><ul class="related-questions">' + steps + '</ul></details>' : '') +
      (sources ? '<details class="snippet-more" open><summary>' + (r.sources || []).length + ' sources</summary><ul class="related-questions">' + sources + '</ul></details>' : '') +
      '</section>';
  } catch (e) {
    logRequest({ action: 'agent', query, providers: ['agent'], model: $('modelPicker').value || '', mode: 'agent',
      status: 'error', ms: Math.round(performance.now() - rlStart), results: 0, message: friendlyError(e) });
    showError(friendlyError(e)); showInfo(''); $('results').innerHTML = '';
  }
}

function renderMarkdown(text, sources) {
  const src = sources || [];
  let s = esc(text || '');
  s = s.replace(/\[(\d{1,2})\]/g, (m, n) => {
    const item = src[Number(n) - 1];
    if (!item || !item.url) return m;
    return '<a class="cite" href="' + esc(safeHref(item.url)) + '" target="_blank" rel="noopener noreferrer" title="' +
      esc((item.title || item.domain || 'source') + (item.domain ? ' · ' + item.domain : '')) + '">[' + n + ']</a>';
  });
  s = s.replace(/\*\*([^*]+)\*\*/g, '<strong>$1</strong>').replace(/`([^`]+)`/g, '<code>$1</code>');

  const lines = s.split(/\r?\n/);
  const out = [];
  let list = null, table = null, para = [];
  const flushPara = () => { if (para.length) { out.push('<p>' + para.join('<br>') + '</p>'); para = []; } };
  const flushList = () => { if (list) { out.push('<ul>' + list.join('') + '</ul>'); list = null; } };
  const flushTable = () => { if (table) { out.push('<table class="md-table">' + table.join('') + '</table>'); table = null; } };
  const flushAll = () => { flushPara(); flushList(); flushTable(); };

  for (const raw of lines) {
    const line = raw.trim();
    if (!line) { flushAll(); continue; }
    const h = line.match(/^(#{2,4})\s+(.+)$/);
    if (h) { flushAll(); const lvl = Math.min(h[1].length, 4); out.push('<h' + lvl + '>' + h[2] + '</h' + lvl + '>'); continue; }
    if (/^\|.*\|$/.test(line)) {
      flushPara(); flushList();
      if (!table) table = [];
      if (/^\|[\s:|-]+\|$/.test(line)) continue;
      const cells = line.slice(1, -1).split('|').map(c => c.trim());
      const tag = table.length === 0 ? 'th' : 'td';
      table.push('<tr>' + cells.map(c => '<' + tag + '>' + c + '</' + tag + '>').join('') + '</tr>');
      continue;
    }
    flushTable();
    const li = line.match(/^(?:[-*]|\d+\.)\s+(.+)$/);
    if (li) { flushPara(); if (!list) list = []; list.push('<li>' + li[1] + '</li>'); continue; }
    flushList();
    para.push(line);
  }
  flushAll();
  return out.join('');
}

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
    currentHealth = h;
    setMode(h.mode || 'demo');
    const keys = h.subscriptionKeysConfigured || {};
    const sKeys = h.searchKeysConfigured || {};
    const or = keys.openrouter ? 'OpenRouter key configured' : 'OpenRouter key not set';
    const fw = (keys['fireworks-ai'] || keys.fireworks) ? 'Fireworks key configured' : 'Fireworks key not set';
    const keyEl = $('keyStatus');
    if (keyEl) keyEl.textContent = or + ' · ' + fw;
    const skEl = $('searchKeyStatus');
    if (skEl) skEl.textContent = 'Perplexity: ' + (sKeys.perplexity ? 'key configured' : 'key not set') +
      ' · Google/Serper: ' + (sKeys.serper ? 'key configured' : 'key not set') +
      (h.providers ? ' · active: ' + h.providers.join(', ') : '');
    updateModelUseStatus();
    return h;
  } catch (e) {
    setMode('demo');
    return null;
  }
}

function modelOptionLabel(m) {
  const label = (m.label || m.id || '') + (m.provider ? ' — ' + m.provider : '');
  const isFree = !m.costInput && !m.costOutput;
  const price = isFree ? ' · FREE ($0/1M)' : ' · in ' + fmtUsdPer1M(m.costInput) + '/1M · out ' + fmtUsdPer1M(m.costOutput) + '/1M';
  const badges = (m.badges || []).map(b => ' ' + b).join(' ').trim();
  return label + (badges ? ' — ' + badges : '') + price;
}

async function loadModels() {
  const sel = $('modelPicker');
  try {
    const data = await api('/api/models');
    const top = (data && Array.isArray(data.top10)) ? data.top10 : [];
    const allCount = (data && Array.isArray(data.all)) ? data.all.length : top.length;
    top10Ids = new Set(top.map(m => m.id || m.Id));
    allModels = top;
    const metaEl = $('catalogMeta');
    if (metaEl) {
      const updated = data && data.updatedAt ? String(data.updatedAt).slice(0, 19).replace('T', ' ') : 'unknown';
      metaEl.textContent = 'Catalog: ' + top.length + ' shown from ' + allCount + ' scored · updated ' + updated + ' UTC · ' + (data.source || 'offline');
    }
    sel.innerHTML = '';
    if (!top.length) {
      sel.innerHTML = '<option value="">(no models available)</option>';
      return;
    }
    const isFree = m => !m.costInput && !m.costOutput;
    const freeModels = top.filter(isFree);
    const paidModels = top.filter(m => !isFree(m));
    const frag = document.createDocumentFragment();
    for (const [group, items] of [['FREE (' + freeModels.length + ')', freeModels], ['CHEAP PAID (' + paidModels.length + ')', paidModels]]) {
      if (!items.length) continue;
      const og = document.createElement('optgroup');
      og.label = group;
      for (const m of items) {
        const id = m.id || m.Id || '';
        const opt = document.createElement('option');
        opt.value = id;
        opt.textContent = modelOptionLabel(m) + (m.available === false ? ' (retired)' : '');
        opt.disabled = m.available === false;
        opt.dataset.modelId = id;
        og.appendChild(opt);
      }
      frag.appendChild(og);
    }
    sel.appendChild(frag);
    updateModelUseStatus();
    return top;
  } catch (e) {
    sel.innerHTML = '<option value="">(models unavailable: ' + esc(friendlyError(e)) + ')</option>';
    return [];
  }
}

const MODE_HELP = {
  web: 'Web — balanced Google (Serper) + Perplexity Fast, deduplicated and relevance-filtered. Best for everyday lookups.',
  docs: 'Docs / Code — boosts official docs, GitHub and Stack Overflow, requires 2+ query-term matches, shows up to 8 sources.',
  recent: 'Recent — boosts pages dated within the last year (2.4× freshness weight). Best for releases and "what changed".',
  research: 'Research — up to 10 sources; enable Perplexity Standard ($5/1k) for deeper recall, then use Synthesize for a cited answer.'
};

function aiEnabled() {
  const el = $('aiEnabled');
  return el ? el.checked : true;
}

function selectedModel() {
  return allModels.find(m => (m.id || m.Id) === $('modelPicker').value) || null;
}

function updateModelUseStatus() {
  const el = $('modelUseStatus');
  if (!el) return;
  const picker = $('modelPicker');
  if (picker) picker.disabled = !aiEnabled();
  const m = selectedModel();
  const id = m ? (m.id || m.Id) : (picker ? picker.value : '') || '(none)';
  const keys = (currentHealth && currentHealth.subscriptionKeysConfigured) || {};
  const prov = (m && m.provider) || '';
  const needed = prov === 'fireworks-ai' ? 'FIREWORKS_API_KEY' : 'OPENROUTER_API_KEY';
  const ready = prov === 'fireworks-ai'
    ? (keys['fireworks-ai'] || keys.fireworks)
    : keys.openrouter;
  el.textContent = 'Selected model: ' + id + ' — ' +
    (aiEnabled()
      ? (ready ? 'ready for ' : 'needs ' + needed + ' for ') + 'Synthesize / Smart rerank; not used to rank the link list.'
      : 'AI actions OFF; picker disabled; no model call can be made.');
}

function modelCostHint() {
  const m = selectedModel();
  if (!m) return '';
  const isFree = !m.costInput && !m.costOutput;
  return isFree
    ? 'FREE model ($0/1M) — no model charge; provider terms still apply.'
    : 'Paid model: ' + fmtUsdPer1M(m.costInput) + ' input / ' + fmtUsdPer1M(m.costOutput) + ' output per 1M tokens (~$' +
      (m.costInput / 1000).toFixed(6) + ' per 1k input tokens; a 2k-token summary costs ~$' + (m.costInput * 0.002 + m.costOutput * 0.0003).toFixed(6) + ').';
}

function currentIntent() {
  const checked = document.querySelector('input[name="intent"]:checked');
  return checked ? checked.value : 'web';
}

function currentLens() {
  const el = $('lensPicker');
  return el ? el.value : 'general';
}

function updateModeHelp() {
  const mode = currentIntent();
  $('modeHelp').textContent = MODE_HELP[mode] || MODE_HELP.web;
  const std = $('prov-perplexity-standard');
  if (mode === 'research' && !std.checked && !$('prov-perplexity-fast').checked) std.checked = true;
}

function currentProviderIds() {
  const ids = [];
  if ($('prov-serper').checked) ids.push('serper');
  if ($('prov-perplexity-fast').checked) ids.push('perplexity-fast');
  if ($('prov-perplexity-standard').checked) ids.push('perplexity-standard');
  return ids;
}

function highlightTerms(text, terms) {
  const escaped = esc(text || '');
  const list = (terms || []).filter(t => String(t).length >= 2).sort((a, b) => b.length - a.length);
  let out = escaped;
  for (const t of list) {
    const token = esc(t);
    // Only highlight whole-ish tokens so "10" does not mark inside "4100"
    out = out.replace(new RegExp('(?<![\\w])(' + token.replace(/[.*+?^${}()|[\]\\]/g, '\\$&') + ')(?![\\w])', 'gi'), '<mark>$1</mark>');
  }
  return out;
}

async function search(opts) {
  opts = opts || {};
  let q = opts.query !== undefined ? opts.query : $('q').value.trim();
  if (!q) { showError('Enter a query.'); return; }
  if (opts.mode) {
    const radio = document.querySelector('input[name="intent"][value="' + opts.mode + '"]');
    if (radio) radio.checked = true;
  }
  if (opts.lens) $('lensPicker').value = opts.lens;
  if (opts.modelId) $('modelPicker').value = opts.modelId;
  if (Array.isArray(opts.providerIds)) {
    $('prov-serper').checked = opts.providerIds.includes('serper') || opts.providerIds.includes('demo-serper');
    $('prov-perplexity-fast').checked = opts.providerIds.includes('perplexity-fast') || opts.providerIds.includes('demo-perplexity');
    $('prov-perplexity-standard').checked = opts.providerIds.includes('perplexity-standard');
  }
  let providers = currentProviderIds();
  let mode = currentIntent();
  let bangLabel = '';
  const bang = q.match(/^!(serper|perplexity|docs|web|research)\s+([\s\S]+)$/i);
  if (bang) {
    const token = bang[1].toLowerCase();
    q = bang[2].trim();
    if (token === 'serper') { providers = ['serper']; bangLabel = '!serper → Google via Serper only'; }
    else if (token === 'perplexity') { providers = ['perplexity-fast']; bangLabel = '!perplexity → Perplexity Fast only'; }
    else { mode = token; bangLabel = '!' + token + ' → ' + token + ' mode'; }
  }
  $('q').value = q;
  showError('');
  const rlStart = performance.now();
  $('results').innerHTML = '<div class="empty">Searching…</div>';
  $('answerPanel').hidden = true;
  $('status').innerHTML = '';
  const body = { query: q, modelId: $('modelPicker').value || '', providerIds: providers, mode, lens: currentLens() };
  if (!body.providerIds.length) {
    logRequest({ action: 'search', query: q, providers: [], model: body.modelId, mode: mode,
      status: 'off', ms: Math.round(performance.now() - rlStart), results: 0, message: 'No search provider selected' });
    const error = $('error');
    error.innerHTML = 'Select a search provider (Perplexity or Google via Serper) for fresh, cited results. ' +
      'Or <button type="button" class="ghost" id="agentFromGuardBtn">let the model search via web_search</button> ' +
      'or <button type="button" class="ghost" id="modelOnlyBtn">answer from model knowledge only (no citations)</button>.';
    const agentBtn = $('agentFromGuardBtn');
    if (agentBtn) agentBtn.addEventListener('click', runAgent);
    const btn = $('modelOnlyBtn');
    if (btn) btn.addEventListener('click', () => askModelOnly(q));
    return;
  }
  try {
    const data = await api('/api/search', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
    logRequest({ action: 'search', query: q, providers, model: body.modelId, mode: mode, lens: body.lens,
      status: 'ok', ms: Math.round(performance.now() - rlStart), results: (data.results || []).length, eventId: data.eventId || '',
      message: (data.providers || []).map(p => p.name + ':' + (p.count !== undefined ? p.count : (Array.isArray(p.hits) ? p.hits.length : '—')) + ' hits/' + p.ms + 'ms').join(', ') });
    lastSearch = data;
    if (bangLabel) data.bangLabel = bangLabel;
    const isDemo = String(data.mode || '').toLowerCase() === 'demo';
    setMode(data.mode || (isDemo ? 'demo' : 'live'));
    renderSearch(data);
    renderAnswer(data, isDemo);
    await Promise.all([loadHistory(), loadAdmin()]);
  } catch (e) {
    logRequest({ action: 'search', query: q, providers, model: body.modelId, mode: mode, lens: body.lens,
      status: 'error', ms: Math.round(performance.now() - rlStart), results: 0, message: friendlyError(e) });
    $('results').innerHTML = '';
    $('answerPanel').hidden = true;
    showError('Search failed: ' + friendlyError(e));
  }
}

function renderAnswer(data, demo) {
  const panel = $('answerPanel');
  panel.hidden = false;
  const answer = data.instantAnswer;
  const modelId = $('modelPicker').value || '';
  const modelLabel = modelId || 'selected model';
  let html = '';
  if (answer) {
    html += '<div class="direct-answer">' +
      '<div class="answer-label">Direct answer · ' + esc(answer.source || answer.kind || 'Serper') + '</div>' +
      (answer.title ? '<h2>' + esc(answer.title) + '</h2>' : '') +
      '<p>' + esc(answer.snippet || '') + '</p>' +
      (answer.url ? '<div class="url"><a href="' + esc(safeHref(answer.url)) + '" target="_blank" rel="noopener noreferrer">' + esc(answer.url) + '</a></div>' : '') +
      '<div class="hint">Verify time-sensitive or high-stakes answers against the linked source. Direct answers and model summaries can be wrong.</div>' +
      '</div>';
  } else {
    html += '<div class="answer-note">' +
      (demo
        ? 'Demo mode: no live direct answer is available. Serper returns an instant-answer card automatically when Google has one.'
        : 'No direct answer was returned for this query — use the ranked sources below.') +
      '</div>';
  }
  if (!aiEnabled()) {
    html += '<div class="synth-row"><span class="badge">AI features off</span><span class="hint">Synthesize and Smart rerank are hidden; no model API calls are made. Toggle “AI features on” above to enable them.</span></div>';
    panel.innerHTML = html;
    return;
  }
  html += '<div class="synth-row">' +
    '<button type="button" class="ghost" id="synthBtn">Synthesize a cited summary with ' + esc(modelLabel) + '</button>' +
    '<button type="button" class="ghost" id="rerankBtn">Smart rerank (LLM 0–10)</button>' +
    '<span class="hint">Opt-in model call: your query + the result titles, URLs and snippets shown below are sent to your configured OpenRouter/Fireworks model. ' + esc(modelCostHint()) + '</span>' +
    '<span id="synthResult" class="synth-result"></span>' +
    '<span id="rerankStatus" class="rerank-status"></span>' +
    '</div>';
  panel.innerHTML = html;
  $('synthBtn').addEventListener('click', () => synthesize(data.eventId, $('modelPicker').value || '', demo));
  $('rerankBtn').addEventListener('click', () => rerank(data.eventId, $('modelPicker').value || ''));
}

async function rerank(eventId, modelId) {
  const btn = $('rerankBtn');
  const out = $('rerankStatus');
  if (!eventId) { out.textContent = 'Run a search first.'; return; }
  const rlStart = performance.now(), rlQuery = ($('q').value || '').trim();
  btn.disabled = true;
  out.innerHTML = '<span class="hint">Scoring top candidates with ' + esc(modelId || 'selected model') + '…</span>';
  try {
    const res = await api('/api/rerank', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ eventId, modelId })
    });
    logRequest({ action: 'rerank', query: rlQuery, providers: ['model'], model: modelId, mode: 'rerank',
      status: res.status === 'reranked' ? 'ok' : 'unavailable', ms: Math.round(performance.now() - rlStart),
      results: (res.results || []).length, message: res.message || '' });
    if (res.status === 'reranked' && Array.isArray(res.results)) {
      lastSearch = Object.assign({}, lastSearch, { results: res.results });
      renderSearch(lastSearch);
      out.innerHTML = '<div class="answer-note">' + esc(res.message) + '</div>';
    } else {
      out.innerHTML = '<div class="answer-note">' + esc(res.message || 'Smart rerank unavailable.') +
        (res.status === 'unavailable' ? ' Add the key to <code>.env</code> in the family-search folder and restart the app.' : '') + '</div>';
    }
  } catch (e) {
    logRequest({ action: 'rerank', query: rlQuery, providers: ['model'], model: modelId, mode: 'rerank',
      status: 'error', ms: Math.round(performance.now() - rlStart), results: 0, message: friendlyError(e) });
    out.innerHTML = '<div class="answer-note">' + esc(friendlyError(e)) + '</div>';
  } finally {
    btn.disabled = false;
  }
}

async function synthesize(eventId, modelId, demo) {
  const btn = $('synthBtn');
  const out = $('synthResult');
  if (!eventId) { out.textContent = 'Run a search first.'; return; }
  const rlStart = performance.now(), rlQuery = ($('q').value || '').trim();
  btn.disabled = true;
  out.innerHTML = '<span class="hint">Generating from stored sources…</span>';
  try {
    const res = await api('/api/summarize', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ eventId, modelId })
    });
    logRequest({ action: 'summarize', query: rlQuery, providers: ['model'], model: modelId, mode: 'synthesize',
      status: res.status === 'generated' ? 'ok' : 'unavailable', ms: Math.round(performance.now() - rlStart),
      results: res.status === 'generated' ? 1 : 0, message: res.message || '' });
    if (res.status === 'generated') {
      out.innerHTML = '<div class="summary-card"><div class="answer-label">Cited summary · ' + esc(res.modelId || modelId) + ' · ' + esc(res.provider || '') + '</div>' +
        '<div class="summary-text">' + esc(res.text || '') + '</div>' +
        '<div class="hint">' + esc(res.message || 'Verify against the cited sources.') + '</div></div>';
    } else {
      out.innerHTML = '<div class="answer-note">' + esc(res.message || 'Synthesis unavailable.') +
        (res.status === 'unavailable' ? ' Add the key to <code>.env</code> in the family-search folder and restart the app.' : '') + '</div>';
    }
  } catch (e) {
    logRequest({ action: 'summarize', query: rlQuery, providers: ['model'], model: modelId, mode: 'synthesize',
      status: 'error', ms: Math.round(performance.now() - rlStart), results: 0, message: friendlyError(e) });
    out.innerHTML = '<div class="answer-note">' + esc(friendlyError(e)) + '</div>';
  } finally {
    btn.disabled = false;
  }
}

function renderSearch(data) {
  const demo = String(data.mode || '').toLowerCase() === 'demo';
  const providers = (data.providers || []).map(p => {
    const name = typeof p === 'string' ? p : (p.name || p.id || 'provider');
    const count = typeof p === 'object' ? (p.count !== undefined ? p.count : (Array.isArray(p.hits) ? p.hits.length : '—')) : '—';
    const ms = typeof p === 'object' && p.ms !== undefined ? ' / ' + p.ms + 'ms' : '';
    const err = typeof p === 'object' && p.error ? ' · ' + p.error : '';
    return '<span class="badge' + (err ? ' error' : '') + '">' + esc(name) + ' ' + esc(count) + ' hits' + esc(ms) + esc(err) + '</span>';
  }).join('');
  const shown = (data.results || []).length;
  const total = data.totalCandidates != null ? data.totalCandidates : shown;
  const rl = data.rateLimit || {};
  $('status').innerHTML =
    (demo ? '<span class="badge demo">DEMO FIXTURES</span>' : '<span class="badge live">LIVE</span>') +
    '<span class="badge">' + esc(data.intent || 'web') + '</span>' +
    (data.lens && data.lens !== 'general' ? '<span class="badge lens">' + esc(data.lens) + ' lens</span>' : '') +
    (data.bangLabel ? '<span class="badge lens">' + esc(data.bangLabel) + '</span>' : '') +
    providers +
    '<span class="badge">' + shown + ' shown / ' + total + ' relevant</span>' +
    (rl.limit != null ? '<span class="badge">' + esc(rl.remaining) + '/' + esc(rl.limit) + ' budget left</span>' : '') +
    (data.elapsedMs != null ? '<span class="badge">' + esc(data.elapsedMs) + 'ms</span>' : '');

  const results = data.results || [];
  if (!results.length) {
    const reason = total === 0
      ? 'No provider returned candidates. Check provider keys and network access.'
      : 'All ' + total + ' candidates were filtered out by the relevance gate or your domain rules. Try a broader query, another Lens, or remove strict rules.';
    $('results').innerHTML = '<div class="empty">No relevant results. ' + esc(reason) + '</div>';
    return;
  }
  $('results').innerHTML = results.map(r => {
    const p = r.parts || {};
    const badges = (r.seenIn || []).map(s => '<span class="badge">' + esc(s) + '</span>').join('');
    const matched = (r.matchedTerms || []).length
      ? '<span class="badge match">matched: ' + esc((r.matchedTerms || []).join(', ')) + '</span>' : '';
    const snippetKind = r.snippetKind
      ? '<span class="badge snippet-kind">' + esc(r.snippetKind) + '</span>' : '';
    const llmScore = (r.rerankScore !== null && r.rerankScore !== undefined)
      ? '<span class="badge llm-score">LLM ' + esc(Number(r.rerankScore).toFixed(1)) + '/10</span>' : '';
    const llmReason = r.rerankReason
      ? '<div class="why">Model reason: ' + esc(r.rerankReason) + '</div>' : '';
    const src = fmt(p.source ?? p.sourceScore); const text = fmt(p.text ?? p.textScore);
    const rec = fmt(p.recency ?? p.dateScore); const pref = fmt(p.preference ?? p.prefScore);
    return '<article class="result" data-domain="' + esc(r.domain || '') + '">' +
      '<h2><a href="' + esc(safeHref(r.url)) + '" target="_blank" rel="noopener noreferrer">' + highlightTerms(r.title || r.url || '(untitled)', r.matchedTerms) + '</a></h2>' +
      '<div class="url" title="' + esc(r.url || '') + '">' + esc(r.url || '') + (r.date ? ' · ' + esc(r.date) : '') + (r.domain ? ' · ' + esc(r.domain) : '') + '</div>' +
      '<p class="snippet">' + highlightTerms(r.snippet || '', r.matchedTerms) + '</p>' +
      (r.snippetExpanded && r.snippetExpanded !== r.snippet
        ? '<details class="snippet-more"><summary>More context</summary><p class="snippet">' + esc(r.snippetExpanded) + '</p></details>'
        : '') +
      (r.why ? '<div class="why">Why this result: ' + esc(r.why) + '</div>' : '') +
      llmReason +
      '<div class="meta">' + badges + matched + snippetKind + llmScore +
        '<span class="score-parts" title="Rank score breakdown">score ' + fmt(r.score) + ' (src ' + src + ' + text ' + text + ' + date ' + rec + ' + pref ' + pref + ')</span>' +
        '<span class="actions">' +
          '<button data-action="boost">Boost</button>' +
          '<button data-action="demote">Demote</button>' +
          '<button data-action="pin">Pin</button>' +
          '<button data-action="block">Block</button>' +
        '</span></div></article>';
  }).join('');

  // Related searches / questions from Serper (live mode), clickable to run a new search.
  const related = (data.relatedSearches || []).slice(0, 6);
  const questions = (data.relatedQuestions || []).slice(0, 3);
  if (related.length || questions.length) {
    $('results').insertAdjacentHTML('beforeend',
      '<section class="related-panel"><h3>Explore further</h3>' +
      (related.length ? '<div class="related-chips">' + related.map(q =>
        '<button type="button" class="related-chip" data-q="' + esc(q) + '">' + esc(q) + '</button>').join('') + '</div>' : '') +
      (questions.length ? '<ul class="related-questions">' + questions.map(item =>
        '<li><strong>' + esc(item.question) + '</strong>' +
        (item.snippet ? ' — ' + esc(item.snippet) : '') +
        (item.url ? ' <a href="' + esc(safeHref(item.url)) + '" target="_blank" rel="noopener noreferrer">source</a>' : '') + '</li>').join('') + '</ul>' : '') +
      '</section>');
    document.querySelectorAll('.related-chip').forEach(btn => btn.addEventListener('click', () => {
      $('q').value = btn.dataset.q || '';
      search({ query: $('q').value });
    }));
  }

  document.querySelectorAll('#results article.result h2 a').forEach(link => {
    link.addEventListener('click', () => {
      if (!data.eventId || !link.href) return;
      api('/api/history/' + encodeURIComponent(data.eventId), {
        method: 'PATCH', headers: { 'Content-Type': 'application/json' },
        body: JSON.stringify({ clickedUrl: link.href })
      }).then(() => loadHistory()).catch(() => {});
    });
  });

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

  function fmt(v) { return (typeof v === 'number' && isFinite(v)) ? v.toFixed(3) : esc(String(v ?? '—')); }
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
    return '<article class="snap-result"><h3>' + (url ? '<a href="' + esc(safeHref(url)) + '" target="_blank" rel="noopener noreferrer">' + esc(title) + '</a>' : esc(title)) + '</h3>' +
      '<div class="url">' + esc(url) + (domain ? ' · ' + esc(domain) : '') + (source ? ' · ' + esc(source) : '') + '</div>' +
      (snippet ? '<p class="snippet">' + esc(snippet) + '</p>' : '') +
      '</article>';
  }).join('');
  return '<div class="snapshot"><div class="snapshot-head">Stored results for: <strong>' + esc(ev.query || '(untitled)') + '</strong></div>' + rows + '</div>';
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
      '<div class="h-query" data-query="' + esc(ev.query || '') + '"><strong>Searched:</strong> ' + esc(ev.query || '(untitled)') + '</div>' +
      '<div class="h-meta"><span>' + esc(date) + '</span><span>' + esc(ev.resultCount ?? 0) + ' provider result links</span><span>AI model selected: ' + esc(ev.modelId || 'none') + ' (links come from search providers, not the model)</span>' + (ev.clickedUrl ? '<span>clicked ' + esc(ev.clickedUrl) + '</span>' : '') + '</div>' +
      '<div class="h-meta">' + topics + '</div>' +
      '<div class="h-notes">' +
        '<input type="text" class="note-input" placeholder="Add a note…" value="' + esc(ev.notes || '') + '" aria-label="Note">' +
        '<select class="rating-select" aria-label="Rating">' +
          [0,1,2,3,4,5].map(n => '<option value="' + n + '"' + (n === rating ? ' selected' : '') + '>' + (n ? n + ' / 5' : 'rate…') + '</option>').join('') +
        '</select>' +
        '<button class="save-note">Save</button>' +
      '</div>' +
      '<div class="h-actions">' +
        '<button class="view" data-event-id="' + esc(ev.eventId) + '">' + (hasSnapshot ? 'Hide results' : 'View results') + '</button>' +
        '<button class="replay" data-event-id="' + esc(ev.eventId) + '">Replay links</button>' +
        '<button class="answer-model" data-event-id="' + esc(ev.eventId) + '" data-query="' + esc(ev.query || '') + '" data-model="' + esc(ev.modelId || '') + '">Answer with model</button>' +
        '<button class="delete" data-event-id="' + esc(ev.eventId) + '">Delete</button>' +
      '</div>' +
      '<div class="snapshot-slot" data-event-id="' + esc(ev.eventId) + '"' + (hasSnapshot ? '' : ' hidden') + '>' + (hasSnapshot ? snapshotBlock(ev) : '') + '</div>' +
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
      const q = item.querySelector('.h-query').dataset.query || '';
      $('q').value = q;
      const ev = historyCache.find(e => String(e.eventId) === String(btn.dataset.eventId)) || {};
      await search({
        query: q,
        mode: ev.mode || undefined,
        lens: ev.lens || undefined,
        modelId: ev.modelId || undefined,
        providerIds: Array.isArray(ev.providers) ? ev.providers : undefined
      });
      $('results').scrollIntoView({ behavior: 'smooth', block: 'start' });
      showInfo('Replayed search providers for fresh links. The AI model is called only when you click Synthesize, Smart rerank, Agent, or Answer with model.');
    });
  });
  document.querySelectorAll('.history-item .answer-model').forEach(btn => {
    btn.addEventListener('click', async () => {
      const q = btn.getAttribute('data-query') || '';
      const model = btn.getAttribute('data-model') || $('modelPicker').value || '';
      if (!q) return;
      $('q').value = q;
      if (model) $('modelPicker').value = model;
      await askModelOnly(q, model);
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
      const q = item.querySelector('.h-query').dataset.query || '';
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
  const retDays = data && (data.retentionDays ?? data.retention_days);
  const retLine = retDays != null ? '<div class="hint">Retention: ' + esc(retDays) + ' days (admin / member; child 90 days)</div>' : '';
  el.className = '';
  el.innerHTML = '<div class="admin-grid">' + sections + '</div>' + retLine;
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

async function loadMemory(selectedFile) {
  const body = $('memoryBody');
  if (!body) return;
  const q = ($('memQ')?.value || '').trim();
  const params = new URLSearchParams();
  if (q) params.set('q', q);
  if (selectedFile) params.set('file', selectedFile);
  try {
    const data = await api('/api/memory' + (params.size ? '?' + params.toString() : ''));
    if (data.installed === false) {
      body.innerHTML = '<div class="empty">' + esc(data.message || 'Memory bundle not installed.') + '</div>';
      return;
    }
    const entries = data.entries || [];
    let html = '<div class="hint">Export ' + esc(data.exportedAt) + ' · ' + (data.ageMemories || 0) +
      ' AGE memories · ' + entries.length + ' files (search UI + agentic memory)</div>';
    if (!entries.length) html += '<div class="empty">No matching files.</div>';
    for (const e of entries) {
      const open = !!e.content;
      html += '<details class="history-item"' + (open ? ' open' : '') + '><summary><strong>' + esc(e.name) +
        '</strong> <span class="hint">[' + esc(e.group) + ' · ' + (e.bytes || 0) + ' chars]</span></summary>' +
        (open ? '<pre class="memory-content">' + esc(e.content) + '</pre>' : '') + '</details>';
    }
    body.innerHTML = html;
  } catch (e) {
    body.innerHTML = '<div class="empty">Memory bundle unavailable: ' + esc(friendlyError(e)) + '</div>';
  }
}

function init() {
  const initialQ = new URLSearchParams(location.search).get('q');
  if (initialQ) $('q').value = initialQ;

  $('searchForm').addEventListener('submit', e => { e.preventDefault(); search(); });
  document.querySelectorAll('input[name="intent"]').forEach(el => el.addEventListener('change', updateModeHelp));
  const aiToggle = $('aiEnabled');
  if (aiToggle) {
    try { aiToggle.checked = localStorage.getItem('familySearchAi') !== 'off'; } catch (e) { aiToggle.checked = true; }
    aiToggle.addEventListener('change', () => {
      try { localStorage.setItem('familySearchAi', aiToggle.checked ? 'on' : 'off'); } catch (e) { /* storage blocked */ }
      if (aiToggle.checked && !currentProviderIds().length) {
        const sKeys = (currentHealth && currentHealth.searchKeysConfigured) || {};
        if (sKeys.perplexity || (!sKeys.serper && !sKeys.perplexity)) $('prov-perplexity-fast').checked = true;
        else $('prov-serper').checked = true;
        showInfo('Enabled a search provider automatically so the model has sources to summarize or rerank.');
      }
      updateModelUseStatus();
      if (lastSearch) renderAnswer(lastSearch, String(lastSearch.mode || '').toLowerCase() === 'demo');
    });
  }
  $('modelPicker').addEventListener('change', updateModelUseStatus);
  $('agentBtn').addEventListener('click', runAgent);
  document.querySelectorAll('.preset-chip').forEach(btn => btn.addEventListener('click', () => {
    const p = btn.dataset.preset;
    $('prov-serper').checked = p === 'both' || p === 'serper';
    $('prov-perplexity-fast').checked = p === 'both' || p === 'perplexity';
    $('prov-perplexity-standard').checked = false;
  }));
  document.querySelectorAll('.bang-chip').forEach(btn => btn.addEventListener('click', () => {
    $('q').value = (btn.dataset.bang || '') + $('q').value.trim();
    $('q').focus();
  }));
  updateModeHelp();
  $('refreshPrefs').addEventListener('click', loadPrefs);
  $('refreshHistory').addEventListener('click', loadHistory);
  $('historyFilters').addEventListener('submit', e => { e.preventDefault(); loadHistory(); });
  $('refreshMemory').addEventListener('click', () => loadMemory());
  $('memoryFilters').addEventListener('submit', e => { e.preventDefault(); loadMemory(); });
  $('memoryBody').addEventListener('click', ev => {
    const s = ev.target.closest('details summary');
    if (!s) return;
    const name = s.querySelector('strong')?.textContent;
    const det = s.parentElement;
    if (name && !det.querySelector('pre')) loadMemory(name);
  });
  $('refreshAdmin').addEventListener('click', loadAdmin);
  renderRequestLog();
  const clearLog = $('clearRequestLog');
  if (clearLog) clearLog.addEventListener('click', rlClearAll);
  const rlToggle = $('rlEnabled');
  if (rlToggle) rlToggle.addEventListener('change', () => {
    try { localStorage.setItem(RL_ENABLE_KEY, rlToggle.checked ? '1' : '0'); } catch (e) { /* ignore */ }
    renderRequestLog();
  });
  const rlBody = $('requestLogBody');
  if (rlBody) rlBody.addEventListener('click', e => {
    const clr = e.target.closest('.rl-clear-group');
    if (clr) { rlClearGroupKey(clr.getAttribute('data-rl-key') || ''); return; }
    const hist = e.target.closest('.rl-history-link');
    if (hist) {
      const target = document.querySelector('.history-item[data-event-id="' + CSS.escape(hist.getAttribute('data-rl-history') || '') + '"]');
      if (target) { target.scrollIntoView({ behavior: 'smooth', block: 'center' }); target.classList.add('rl-highlight'); setTimeout(() => target.classList.remove('rl-highlight'), 1600); }
      return;
    }
    const head = e.target.closest('.rl-group-head');
    if (head) {
      const d = head.parentElement.querySelector('details.rl-prior');
      if (d) d.open = !d.open;
    }
  });

  (async () => {
    await Promise.all([loadIdentity(), loadHealth()]);
    await loadModels();
    await loadPrefs();
    await loadHistory();
    await loadAdmin();
    await loadMemory();
    if (initialQ) search({ query: initialQ });
  })();
}

document.readyState === 'loading' ? document.addEventListener('DOMContentLoaded', init) : init();
