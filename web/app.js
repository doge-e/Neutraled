/* Neutraled local web UI (zero dependencies: native fetch + DOM, no framework, no CDN).
   Design notes:
     · only reachable from this machine (the server already rejects non-loopback requests), so there is no login/auth here;
     · destructive actions (switch profile / roll back a snapshot / apply a restore point / run the queue / install a mod / deploy / stop the server) always ask for confirmation with window.confirm;
     · themes: if the active theme from /api/themes has a colors dictionary, each key is written into the :root CSS variables, and every var() in the stylesheet has a fallback;
     · all strings coming from the server go through textContent (never innerHTML), so angle brackets in mod/plugin names never become HTML. */
'use strict';

const TABS = [
  { id: 'overview',  label: 'Overview' },
  { id: 'mods',      label: 'Mods' },
  { id: 'profiles',  label: 'Profiles' },
  { id: 'snapshots', label: 'Snapshots' },
  { id: 'restore',   label: 'Restore points' },
  { id: 'downloads', label: 'Downloads' },
  { id: 'plugins',   label: 'Plugins' },
  { id: 'themes',    label: 'Themes' },
  { id: 'lang',      label: 'Language' },
  { id: 'deploy',    label: 'Deploy' }
];

const CHAPTERS = ['root', 'chapter1', 'chapter2', 'chapter3', 'chapter4', 'chapter5', 'all'];

const state = { status: null, tab: 'overview', themes: null, snapMod: '', chapters: null, currentChapter: 'root' };

/* ------------------------------------------------------------------ Infrastructure */

function el(tag, attrs, ...kids) {
  const n = document.createElement(tag);
  if (attrs) {
    for (const k of Object.keys(attrs)) {
      const v = attrs[k];
      if (v === null || v === undefined || v === false) continue;
      if (k === 'class') n.className = v;
      else if (k === 'text') n.textContent = v;
      else if (k.startsWith('on') && typeof v === 'function') n.addEventListener(k.slice(2), v);
      else n.setAttribute(k, v === true ? '' : String(v));
    }
  }
  for (const kid of kids) {
    if (kid === null || kid === undefined || kid === false) continue;
    if (Array.isArray(kid)) { for (const k2 of kid) if (k2 !== null && k2 !== undefined) n.append(k2 instanceof Node ? k2 : document.createTextNode(String(k2))); }
    else n.append(kid instanceof Node ? kid : document.createTextNode(String(kid)));
  }
  return n;
}

async function api(path, method, body) {
  const opt = { method: method || 'GET', headers: {} };
  if (body !== undefined && body !== null) {
    opt.headers['Content-Type'] = 'application/json';
    opt.body = JSON.stringify(body);
  }
  const res = await fetch(path, opt);
  let data = null;
  try { data = await res.json(); } catch (e) { data = null; }
  if (!res.ok) {
    const msg = (data && data.error) ? data.error : ('HTTP ' + res.status);
    throw new Error(msg);
  }
  return data;
}

function asList(data, ...keys) {
  if (Array.isArray(data)) return data;
  for (const k of keys) if (data && Array.isArray(data[k])) return data[k];
  return [];
}

/* Chapter list: prefer GET /api/chapters (official targets + external chapters); on failure fall back to the six built-in chapters + all.
   External chapters have deployable=false (they cannot be a deploy/install target); dropdowns list only deployable entries. */
function chapterList() {
  const raw = Array.isArray(state.chapters) ? state.chapters : [];
  const list = raw
    .filter(function (c) { return c && c.id && c.deployable !== false; })
    .map(function (c) { return { id: c.id, name: c.name || c.id }; });
  if (list.length) return list;
  return CHAPTERS.map(function (c) { return { id: c, name: c }; });
}

async function loadChapters() {
  try { state.chapters = asList(await api('/api/chapters'), 'chapters'); }
  catch (e) { state.chapters = null; /* old backend / transient failure: use the built-in list; the page still works */ }
}

function currentChapter() {
  const cur = state.currentChapter || 'root';
  const ids = chapterList().map(function (c) { return c.id; });
  return ids.indexOf(cur) >= 0 ? cur : 'root';
}

let toastTimer = null;
function toast(msg, kind) {
  const t = document.getElementById('toast');
  t.textContent = msg;
  t.className = 'toast' + (kind ? ' ' + kind : '');
  t.hidden = false;
  if (toastTimer) clearTimeout(toastTimer);
  toastTimer = setTimeout(function () { t.hidden = true; }, 4200);
}

async function guard(fn) {
  document.body.classList.add('busy');
  try { await fn(); }
  catch (e) { toast('Failed: ' + e.message, 'bad'); }
  finally { document.body.classList.remove('busy'); }
}

function fmtBytes(n) {
  n = Number(n) || 0;
  if (n < 1024) return n + ' B';
  if (n < 1024 * 1024) return (n / 1024).toFixed(1) + ' KB';
  if (n < 1024 * 1024 * 1024) return (n / 1024 / 1024).toFixed(1) + ' MB';
  return (n / 1024 / 1024 / 1024).toFixed(2) + ' GB';
}

function table(headers, rows) {
  if (!rows.length) return el('p', { class: 'empty', text: '(empty)' });
  return el('div', { class: 'table-wrap' },
    el('table', null,
      el('thead', null, el('tr', null, headers.map(function (h) { return el('th', { text: h }); }))),
      el('tbody', null, rows)));
}

/* ------------------------------------------------------------------ Themes */

function applyTheme(theme) {
  const root = document.documentElement;
  const known = ['bg', 'panel', 'panel-2', 'panel2', 'fg', 'muted', 'border', 'accent', 'accent-fg', 'danger', 'ok', 'warn', 'dim', 'error'];
  for (const k of known) root.style.removeProperty('--' + k);
  root.style.removeProperty('--font-family');
  root.style.removeProperty('--font-size');
  if (!theme) return;
  const colors = theme.colors || {};
  // Color key names in themes (SPEC §3.6: bg/fg/accent/dim/error/warn/ok/highlight/selection…) do not all match the UI variable names,
  // so map them here to make colors like dim→--muted and error→--danger actually take effect (observed: writing only --dim changes nothing visible).
  const alias = { dim: '--muted', error: '--danger', panel2: '--panel-2', 'panel-2': '--panel-2' };
  for (const k of Object.keys(colors)) {
    const v = colors[k];
    if (typeof v === 'string' && v) {
      root.style.setProperty('--' + k, v);
      if (alias[k]) root.style.setProperty(alias[k], v);
    }
  }
  if (theme.fontFamily) root.style.setProperty('--font-family', theme.fontFamily);
  if (theme.fontSize) root.style.setProperty('--font-size', (Number(theme.fontSize) || 14) + 'px');
}

async function loadThemes() {
  const data = await api('/api/themes');
  state.themes = data || {};
  const list = asList(data, 'themes');
  const active = (data && data.active) || '';
  const hit = list.filter(function (t) { return t.id === active; })[0];
  applyTheme(hit || null);
}

/* ------------------------------------------------------------------ Top bar / footer */

function paintMeta(s) {
  state.status = s;
  document.getElementById('meta-platform').textContent = 'Platform: ' + (s.platform || '—');
  const rootEl = document.getElementById('meta-root');
  rootEl.textContent = 'Game root: ' + (s.gameRoot || '—');
  rootEl.title = s.gameRoot || '';
  document.getElementById('meta-lang').textContent = 'Language: ' + (s.lang || 'zh');
  document.getElementById('foot-version').textContent = 'Version ' + (s.version || '—');
  document.getElementById('foot-port').textContent = s.port ? ('Port ' + s.port) : '';
}

/* ------------------------------------------------------------------ Panels */

async function renderOverview(view) {
  const s = await api('/api/status');
  paintMeta(s);
  const kv = function (k, v) {
    return el('div', { class: 'kv' }, el('span', { class: 'k', text: k }), el('span', { class: 'v', text: v }));
  };
  const grid = el('div', { class: 'grid' },
    kv('Game root', s.gameRoot || '—'),
    kv('Platform', s.platform || '—'),
    kv('Chapter suffix', s.chapterSuffix || '—'),
    // WEB-01: mod count aggregated by Id (leaf entries are listed separately; explains 71 leaves vs 39 mods)
    kv('Total mods', String(s.mods == null ? 0 : s.mods)),
    kv('Enabled mods', String(s.enabled == null ? 0 : s.enabled)),
    kv('Current profile', s.active_profile || '(unused)'),
    kv('UI language', s.lang || 'zh'),
    kv('Current theme', s.theme || 'default'),
    kv('Version', s.version || '—'),
    kv('Profiles', asList(s.profiles).join(', ') || '(none)'));
  if (s.leafMods != null && s.leafMods !== s.mods) grid.append(kv('Mod leaves', String(s.leafMods)));
  if (s.partial) grid.append(kv('Partially enabled mods', String(s.partial)));
  view.append(
    el('section', { class: 'panel' },
      el('h2', { text: 'Overview' }), grid),
    el('section', { class: 'panel' },
      el('h2', { text: 'Quick actions' }),
      el('p', { class: 'muted', text: 'The web UI and the command line share the same modules, so changes are written to disk immediately; deploy calls the deploy flow of the main program.' }),
      el('div', { class: 'row' },
        el('button', { text: 'Refresh', onclick: function () { return load(); } }),
        el('button', { text: 'Deploy root', onclick: function () { return doDeploy('root'); } }),
        el('button', { text: 'Deploy current chapter (' + currentChapter() + ')', onclick: function () { return doDeploy(currentChapter()); } }))));
}

async function renderMods(view) {
  const data = await api('/api/mods');
  const list = asList(data, 'mods');
  const rows = list.map(function (m) {
    // enabledState = the tri-state aggregated by the backend per Id: all / partial / none
    const st = m.enabledState || (m.enabled === false ? 'none' : 'all');
    const on = st === 'all';
    const label = st === 'all' ? 'Enabled' : st === 'none' ? 'Disabled' : 'Partially enabled';
    const badgeClass = st === 'all' ? 'on' : st === 'none' ? 'off' : '';
    const chapters = Array.isArray(m.chapters) && m.chapters.length ? m.chapters.join(', ') : (m.chapter || '');
    return el('tr', null,
      el('td', { class: 'mono', text: m.id || '' }),
      el('td', { text: m.name || '' }),
      el('td', { class: 'mono', text: m.version || '' }),
      el('td', { text: m.author || '' }),
      el('td', { text: chapters }),
      el('td', null, el('span', { class: 'badge ' + badgeClass, text: label })),
      el('td', null, el('button', {
        text: on ? 'Disable' : (st === 'none' ? 'Enable' : 'Enable all'),
        onclick: function () { return toggleMod(m.id, !on); }
      })));
  });
  view.append(el('section', { class: 'panel' },
    el('h2', { text: 'Mods (' + list.length + ', aggregated by Id)' }),
    el('p', { class: 'muted', text: 'Enabling/disabling rewrites the mod manifest and directory name directly (the same path as the command line mods on|off); a disabled mod is no longer loaded by the game. Toggling a multi-chapter mod covers all of its leaves.' }),
    table(['id', 'Name', 'Version', 'Author', 'Chapters', 'State', 'Action'], rows)));
}

async function toggleMod(id, want) {
  // WEB-05: disabling is destructive, so it requires confirmation; enabling takes effect directly.
  if (!want && !window.confirm('While disabled the mod has no effect. Continue?\n(multi-chapter mods disable all their leaves at once)')) return;
  await guard(async function () {
    const r = await api('/api/mods/toggle', 'POST', { id: id, enabled: want });
    const changed = r && r.changed != null ? r.changed : 0;
    toast((want ? 'Enabled ' : 'Disabled ') + id + (changed ? ' (' + changed + ' leaves)' : ''), 'good');
    await load();
  });
}

async function renderProfiles(view) {
  const list = asList(await api('/api/profiles'), 'profiles');
  const rows = list.map(function (p) {
    const ids = Array.isArray(p.enabled) ? p.enabled : [];
    return el('tr', null,
      el('td', { class: 'mono', text: p.id || '' }),
      el('td', { text: p.name || '' }),
      el('td', { class: 'muted', text: p.description || '' }),
      el('td', { class: 'mono', text: ids.length ? ids.join(', ') : '(empty)' }),
      el('td', null, p.active ? el('span', { class: 'badge on', text: 'In use' }) : el('span', { class: 'badge', text: '—' })),
      el('td', null,
        el('button', { text: 'Apply', onclick: function () { return useProfile(p.id); } }),
        ' ',
        el('button', { text: 'Save current', onclick: function () { return saveProfile(p.id, p.name); } })));
  });
  view.append(el('section', { class: 'panel' },
    el('h2', { text: 'Profiles (' + list.length + ')' }),
    el('p', { class: 'muted', text: 'Applying a profile switches the mod enable state as a whole to what that profile recorded; saving the current state writes the present enable state back into that profile.' }),
    table(['id', 'Name', 'Description', 'Enabled mods', 'State', 'Action'], rows)),
    el('section', { class: 'panel' },
      el('h2', { text: 'New profile' }),
      el('div', { class: 'row' },
        el('input', { type: 'text', id: 'new-profile-id', placeholder: 'id (letters, digits, -_)' }),
        el('input', { type: 'text', id: 'new-profile-name', placeholder: 'name (optional)' }),
        el('button', { class: 'primary', text: 'Create from current state', onclick: createProfile }))));
}

async function useProfile(id) {
  if (!window.confirm('Apply profile "' + id + '"?\nThe current mod enable state will be overwritten.')) return;
  await guard(async function () {
    const r = await api('/api/profile/use', 'POST', { id: id });
    toast('Applied "' + id + '", ' + (r && r.changed != null ? r.changed : '?') + ' change(s)', 'good');
    await load();
  });
}

async function saveProfile(id, name) {
  if (!window.confirm('Save the current mod enable state into profile "' + (name || id) + '"?\nThe existing records of that profile will be overwritten.')) return;
  await guard(async function () {
    const r = await api('/api/profile/save', 'POST', { id: id, name: name || id });
    toast('Saved "' + id + '", ' + (r && r.captured != null ? r.captured : '?') + ' mod(s)', 'good');
    await load();
  });
}

async function createProfile() {
  const id = (document.getElementById('new-profile-id').value || '').trim();
  const name = (document.getElementById('new-profile-name').value || '').trim();
  if (!id) { toast('Please fill in an id first', 'bad'); return; }
  await guard(async function () {
    const r = await api('/api/profile/save', 'POST', { id: id, name: name || id });
    toast('Created "' + id + '", ' + (r && r.captured != null ? r.captured : '?') + ' mod(s)', 'good');
    await load();
  });
}

async function renderSnapshots(view) {
  const mods = asList(await api('/api/mods'), 'mods');
  if (!state.snapMod && mods.length) state.snapMod = mods[0].id;
  const picker = el('select', { onchange: function (e) { state.snapMod = e.target.value; return load(); } });
  picker.append(el('option', { value: '', text: '(all mods)' }));
  for (const m of mods) picker.append(el('option', { value: m.id, text: m.id + ' — ' + (m.name || ''), selected: m.id === state.snapMod }));
  picker.value = state.snapMod;
  const q = state.snapMod ? ('?modId=' + encodeURIComponent(state.snapMod)) : '';
  const list = asList(await api('/api/snapshots' + q), 'snapshots');
  const rows = list.map(function (s) {
    return el('tr', null,
      el('td', { class: 'mono', text: s.modId || '' }),
      el('td', { class: 'mono', text: s.version || '' }),
      el('td', { text: s.name || '' }),
      el('td', { text: s.author || '' }),
      el('td', { class: 'muted', text: s.created || '' }),
      el('td', { text: s.source || '' }),
      el('td', { class: 'mono', text: (s.files || 0) + ' / ' + fmtBytes(s.bytes) }),
      el('td', null, el('button', { text: 'Roll back to this version', onclick: function () { return useSnapshot(s.modId, s.version); } })));
  });
  view.append(el('section', { class: 'panel' },
    el('h2', { text: 'Snapshots (' + list.length + ')' }),
    el('p', { class: 'muted', text: 'A snapshot is a backup of an older mod version; rolling back overwrites the matching directory under mods/ with the snapshot, which is a destructive action.' }),
    el('div', { class: 'row' }, el('span', { class: 'muted', text: 'Filter mod: ' }), picker),
    table(['modId', 'Version', 'Name', 'Author', 'Created', 'Source', 'Files / size', 'Action'], rows)));
}

async function useSnapshot(modId, version) {
  if (!window.confirm('Roll mod "' + modId + '" back to version ' + version + '?\nExisting files will be overwritten by the snapshot.')) return;
  await guard(async function () {
    const r = await api('/api/snapshot/use', 'POST', { modId: modId, version: version });
    toast('Rolled back ' + modId + ' → ' + version + ', restored ' + (r && r.restored != null ? r.restored : '?') + ' file(s)', 'good');
    await load();
  });
}

async function renderRestore(view) {
  const list = asList(await api('/api/restore'), 'points');
  const rows = list.map(function (p) {
    return el('tr', null,
      el('td', { class: 'mono', text: p.id || '' }),
      el('td', { text: p.name || '' }),
      el('td', { class: 'muted', text: p.created || '' }),
      el('td', { text: p.from || '' }),
      el('td', { class: 'mono', text: p.profileId || '' }),
      el('td', { class: 'mono', text: fmtBytes(p.bytes) }),
      el('td', null, p.hasData ? el('span', { class: 'badge on', text: 'With data' }) : el('span', { class: 'badge', text: 'Manifest only' })),
      el('td', null, el('button', { class: 'danger', text: 'Restore', onclick: function () { return applyRestore(p.id, p.hasData); } })));
  });
  view.append(el('section', { class: 'panel' },
    el('h2', { text: 'Restore points (' + list.length + ')' }),
    el('p', { class: 'muted', text: 'A restore point records the complete state of one moment (including a game data backup); restoring overwrites dist/ and the game data and cannot be undone automatically.' }),
    table(['id', 'Name', 'Created', 'Source', 'Profile', 'Size', 'Data', 'Action'], rows)));
}

async function applyRestore(id, hasData) {
  const extra = hasData ? '\nThis overwrites dist/ and the game data files.' : '\nThis restore point has no data backup, so only the manifest will be restored.';
  if (!window.confirm('Restore restore point "' + id + '"?' + extra)) return;
  await guard(async function () {
    const r = await api('/api/restore/apply', 'POST', { id: id });
    toast('Restored "' + id + '", ' + (r && r.applied != null ? r.applied : '?') + ' item(s)', 'good');
    await load();
  });
}

async function renderDownloads(view) {
  const box = el('input', { type: 'search', id: 'gb-q', placeholder: 'Search GameBanana (e.g. Chapter 4 localization)', style: 'min-width:320px' });
  const installChapter = el('select', { id: 'gb-chapter' });
  // WEB-03/WEB-09: shares the dynamic chapter table from GET /api/chapters with the deploy panel (root + chapter1..5 + all).
  for (const c of chapterList()) installChapter.append(el('option', { value: c.id, text: c.name }));
  installChapter.value = currentChapter();

  const resultBox = el('div', { id: 'gb-results', class: 'muted', text: 'Type keywords and press Enter to search.' });
  const searchRow = el('div', { class: 'row' },
    box,
    el('button', { class: 'primary', text: 'Search', onclick: doSearch }),
    el('span', { class: 'muted', text: 'Install chapter: ' }), installChapter);
  box.addEventListener('keydown', function (e) { if (e.key === 'Enter') doSearch(); });

  const queue = asList(await api('/api/queue'), 'queue');
  const qrows = queue.map(function (it) {
    const st = String(it.state || '');
    const bad = /fail|error/i.test(st);
    return el('tr', null,
      el('td', { class: 'mono', text: it.id || '' }),
      el('td', { text: it.modName || String(it.modId || '') }),
      el('td', { class: 'mono', text: it.fileName || '' }),
      el('td', null, el('span', { class: 'badge' + (bad ? ' bad' : ''), text: st || '—' })),
      el('td', { class: 'mono', text: (it.got && it.size) ? (fmtBytes(it.got) + ' / ' + fmtBytes(it.size)) : '' }),
      el('td', { class: 'muted', text: it.error || '' }));
  });

  view.append(
    el('section', { class: 'panel' },
      el('h2', { text: 'GameBanana search' }),
      el('p', { class: 'muted', text: 'Search uses the existing GameBanana client of this repo; results are already filtered by the blocklist.' }),
      searchRow, resultBox),
    el('section', { class: 'panel' },
      el('h2', { text: 'Download queue (' + queue.length + ')' }),
      el('div', { class: 'row' },
        el('button', { class: 'primary', text: 'Run queue (download and install)', onclick: function () { return runQueue(true); } }),
        el('button', { text: 'Run queue (download only)', onclick: function () { return runQueue(false); } })),
      table(['id', 'mod', 'File', 'State', 'Progress', 'Error'], qrows)));
}

async function doSearch() {
  const q = (document.getElementById('gb-q').value || '').trim();
  const box = document.getElementById('gb-results');
  if (!q) { toast('Please enter search keywords', 'bad'); return; }
  await guard(async function () {
    box.textContent = 'Searching…';
    const data = await api('/api/gb/search?q=' + encodeURIComponent(q));
    const list = asList(data, 'results');
    box.textContent = '';
    if (data && data.filtered) box.append(el('p', { class: 'muted', text: 'The blocklist filtered out ' + data.filtered + ' result(s).' }));
    if (!list.length) { box.append(el('p', { class: 'empty', text: 'No results.' })); return; }
    const rows = list.map(function (r) {
      return el('tr', null,
        el('td', { class: 'mono', text: String(r.id == null ? '' : r.id) }),
        el('td', { text: r.name || '' }),
        el('td', { text: r.author || '' }),
        el('td', { class: 'mono', text: String(r.downloadCount == null ? '' : r.downloadCount) }),
        el('td', { class: 'muted', text: (r.description || '').slice(0, 160) }),
        el('td', null, el('button', { class: 'primary', text: 'Install', onclick: function () { return installMod(r.id, r.name); } })));
    });
    box.append(table(['id', 'Name', 'Author', 'Downloads', 'Summary', 'Action'], rows));
  });
}

async function installMod(modId, name) {
  const chapter = (document.getElementById('gb-chapter') || {}).value || 'root';
  if (!window.confirm('Install "' + (name || modId) + '" into ' + chapter + '?\nThe installation downloads from the network and writes into the mods/ directory.')) return;
  await guard(async function () {
    const r = await api('/api/gb/install', 'POST', { modId: modId, chapter: chapter });
    toast((r && r.ok ? 'Install complete' : 'Install finished (return code ' + (r && r.code) + ')') + ': ' + (name || modId), r && r.ok ? 'good' : '');
    await load();
  });
}

async function runQueue(autoInstall) {
  const msg = autoInstall
    ? 'Run the download queue?\nEach item will be downloaded and installed automatically, writing directly into the mods/ directory.'
    : 'Run the download queue (download only)?';
  if (!window.confirm(msg)) return;
  await guard(async function () {
    const r = await api('/api/queue/run', 'POST', { autoInstall: autoInstall });
    toast('Queue finished, ' + (r && r.processed != null ? r.processed : '?') + ' item(s) processed', 'good');
    await load();
  });
}

async function renderPlugins(view) {
  const list = asList(await api('/api/plugins'), 'plugins');
  const rows = list.map(function (p) {
    const st = String(p.state || '');
    const bad = /error|fail|invalid/i.test(st);
    const diags = Array.isArray(p.diagnostics) ? p.diagnostics : [];
    return el('tr', null,
      el('td', { class: 'mono', text: p.id || '' }),
      el('td', { text: p.name || '' }),
      el('td', { class: 'mono', text: p.version || '' }),
      el('td', { text: p.author || '' }),
      el('td', null, el('span', { class: 'badge' + (bad ? ' bad' : ''), text: st || '—' })),
      el('td', { class: 'muted', text: (p.description || '') + (diags.length ? ('\nDiagnostics: ' + diags.join('; ')) : '') }));
  });
  view.append(el('section', { class: 'panel' },
    el('h2', { text: 'Plugins (' + list.length + ')' }),
    el('p', { class: 'muted', text: 'Plugin directory: Neutraled/plugins/<id>/plugin.json; this view is read-only, use the command line to install/uninstall.' }),
    table(['id', 'Name', 'Version', 'Author', 'State', 'Description'], rows)));
}

async function renderThemes(view) {
  const data = await api('/api/themes');
  state.themes = data || {};
  const list = asList(data, 'themes');
  const active = (data && data.active) || '';
  const rows = list.map(function (t) {
    const colors = t.colors || {};
    const swatch = Object.keys(colors).slice(0, 8).map(function (k) {
      const v = String(colors[k] || '');
      return el('span', { title: k + '=' + v, style: 'display:inline-block;width:14px;height:14px;border-radius:3px;border:1px solid var(--border);background:' + v });
    });
    return el('tr', null,
      el('td', { class: 'mono', text: t.id || '' }),
      el('td', { text: t.name || '' }),
      el('td', { text: t.author || '' }),
      el('td', { class: 'muted', text: t.description || '' }),
      el('td', null, swatch),
      el('td', null, (t.id === active)
        ? el('span', { class: 'badge on', text: 'In use' })
        : el('button', { text: 'Apply', onclick: function () { return useTheme(t.id); } })));
  });
  view.append(el('section', { class: 'panel' },
    el('h2', { text: 'Themes (' + list.length + ')' }),
    el('p', { class: 'muted', text: 'A theme affects both the command line and the web UI: colors are taken from the theme colors dictionary, and missing entries fall back to the built-in palette.' }),
    table(['id', 'Name', 'Author', 'Description', 'Colors', 'Action'], rows)));
}

async function useTheme(id) {
  await guard(async function () {
    const r = await api('/api/theme/use', 'POST', { id: id });
    if (r && r.ok === false) { toast('Theme switch failed (return code ' + r.code + ')', 'bad'); return; }
    await loadThemes();
    await load();
    toast('Applied theme "' + id + '"', 'good');
  });
}

async function renderLang(view) {
  const data = await api('/api/lang');
  const active = (data && data.active) || 'zh';
  const avail = asList(data, 'available');
  const builtIn = asList(data, 'builtIn');
  const picker = el('select', { id: 'lang-code' });
  const codes = avail.slice();
  for (const c of builtIn) if (codes.indexOf(c) < 0) codes.push(c);
  if (codes.indexOf(active) < 0) codes.push(active);
  for (const c of codes) picker.append(el('option', { value: c, text: c + (builtIn.indexOf(c) >= 0 ? ' (built-in)' : ''), selected: c === active }));
  picker.value = active;
  const report = el('div', { id: 'lang-report' });
  view.append(el('section', { class: 'panel' },
    el('h2', { text: 'UI language' }),
    el('p', { class: 'muted', text: 'The language choice is written to the lang key of config.json and loads the external Neutraled/lang/<code>.json language pack; the command line --lang / NTL_LANG take precedence.' }),
    el('div', { class: 'row' },
      el('span', { class: 'muted', text: 'Current: ' + active }),
      picker,
      el('button', { class: 'primary', text: 'Switch', onclick: useLang }),
      el('button', { text: 'Show translation coverage', onclick: checkCoverage })),
    report,
    el('h3', { text: 'Available languages' }),
    el('p', { class: 'mono', text: codes.join(', ') || '(none)' })));
}

async function useLang() {
  const code = (document.getElementById('lang-code') || {}).value;
  if (!code) return;
  await guard(async function () {
    await api('/api/lang/use', 'POST', { code: code });
    await load();
    toast('Switched to language "' + code + '" (console output takes effect too)', 'good');
  });
}

async function checkCoverage() {
  const code = (document.getElementById('lang-code') || {}).value || 'zh';
  await guard(async function () {
    const r = await api('/api/lang/coverage?code=' + encodeURIComponent(code));
    const box = document.getElementById('lang-report');
    box.textContent = '';
    box.append(
      el('h3', { text: 'Coverage (' + code + ', return code ' + (r && r.result) + ')' }),
      el('pre', { class: 'report', text: (r && r.report) || '(no output)' }));
  });
}

async function renderDeploy(view) {
  const chapter = el('select', { id: 'deploy-chapter' });
  for (const c of chapterList()) chapter.append(el('option', { value: c.id, text: c.name }));
  chapter.value = currentChapter();
  // The chapter selected in the deploy panel = this page's "current chapter" (the overview quick deploy uses it too); no longer guessed from chapterSuffix.
  chapter.addEventListener('change', function () { state.currentChapter = chapter.value; });
  const out = el('div', { id: 'deploy-out' });
  view.append(el('section', { class: 'panel' },
    el('h2', { text: 'Deploy' }),
    el('p', { class: 'muted', text: 'Deploy applies the changes in mods/ to dist/ and syncs the game data directory (the same flow as the command line deploy). If the main program has not injected the deploy hook, this returns 501.' }),
    el('div', { class: 'row' },
      el('span', { class: 'muted', text: 'Chapter: ' }),
      chapter,
      el('button', { class: 'primary', text: 'Start deploy', onclick: function () { return doDeploy(chapter.value); } })),
    out));
}

async function doDeploy(chapter) {
  if (!window.confirm('Deploy to ' + chapter + '?\nIt overwrites dist/ and the game data directory, which is a destructive action.')) return;
  await guard(async function () {
    const r = await api('/api/deploy', 'POST', { chapter: chapter });
    const box = document.getElementById('deploy-out');
    if (box) {
      box.textContent = '';
      box.append(el('p', { class: r && r.ok ? 'ok' : 'err', text: (r && r.ok ? 'Deploy succeeded: ' : 'Deploy finished (return code ' + (r && r.code) + '): ') + chapter }));
    }
    toast(r && r.ok ? ('Deploy complete: ' + chapter) : ('Deploy return code ' + (r && r.code)), r && r.ok ? 'good' : 'bad');
    if (state.tab === 'overview') await load();
  });
}

/* ------------------------------------------------------------------ Dispatch */

const RENDER = {
  overview: renderOverview,
  mods: renderMods,
  profiles: renderProfiles,
  snapshots: renderSnapshots,
  restore: renderRestore,
  downloads: renderDownloads,
  plugins: renderPlugins,
  themes: renderThemes,
  lang: renderLang,
  deploy: renderDeploy
};

async function load() {
  const view = document.getElementById('view');
  view.textContent = '';
  view.append(el('p', { class: 'muted', text: 'Loading…' }));
  const fn = RENDER[state.tab] || renderOverview;
  try {
    view.textContent = '';
    await fn(view);
  } catch (e) {
    view.textContent = '';
    view.append(el('div', { class: 'error', text: 'Load failed: ' + e.message }));
  }
  document.querySelectorAll('#tabs button').forEach(function (b) {
    b.classList.toggle('active', b.dataset.tab === state.tab);
  });
}

function buildTabs() {
  const tabs = document.getElementById('tabs');
  for (const t of TABS) {
    tabs.append(el('button', {
      text: t.label,
      'data-tab': t.id,
      onclick: function () { state.tab = t.id; return load(); }
    }));
  }
}

async function refreshStatus() {
  try { paintMeta(await api('/api/status')); } catch (e) { /* if the status cannot be fetched, ignore it for now; the panel reports its own errors */ }
}

async function boot() {
  buildTabs();
  document.getElementById('btn-refresh').addEventListener('click', function () { return load(); });
  document.getElementById('btn-shutdown').addEventListener('click', shutdown);
  loadThemes().catch(function () { /* fall back to the built-in palette when no theme is available */ });
  await loadChapters();   // fetch the dynamic chapter table first so the deploy/download dropdowns do not flash the old list
  await load();
  setInterval(refreshStatus, 15000);
}

async function shutdown() {
  if (!window.confirm('Stop the local web server?\nAfter stopping, run --web again to reopen it.')) return;
  try {
    await api('/api/shutdown', 'POST', {});
    document.body.innerHTML = '<main class="view"><section class="panel"><h2>Server stopped</h2>'
      + '<p class="muted">The web UI has exited and this page can be closed. To start it again, run --web on the command line.</p></section></main>';
  } catch (e) {
    toast('Stop failed: ' + e.message, 'bad');
  }
}

document.addEventListener('DOMContentLoaded', boot);
