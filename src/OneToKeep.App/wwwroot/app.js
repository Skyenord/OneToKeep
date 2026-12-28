'use strict';
// ---- Small helpers ----
const $ = id => document.getElementById(id);
const el = (tag, cls, text) => { const e = document.createElement(tag); if (cls) e.className = cls; if (text != null) e.textContent = text; return e; };
const btn = (text, onclick, cls) => { const b = el('button', cls, text); b.type = 'button'; b.onclick = onclick; return b; };
/** Adds the file or folder to a button's name for screen readers, because many buttons have the same text. */
const labelled = (b, what) => { b.setAttribute('aria-label', b.textContent + ': ' + what); return b; };
const num = n => n.toLocaleString();
const plural = (n, one, many) => num(n) + ' ' + (n === 1 ? one : many || one + 's');
const size = b => !b ? '0 KB' : b >= 1099511627776 ? (b / 1099511627776).toFixed(1) + ' TB' : b >= 1073741824 ? (b / 1073741824).toFixed(1) + ' GB' : b >= 1048576 ? (b / 1048576).toFixed(1) + ' MB' : Math.max(1, Math.round(b / 1024)) + ' KB';
const ext = n => { const i = n.lastIndexOf('.'); return i < 0 ? '' : n.slice(i + 1).toLowerCase(); };
// The app runs on Windows and on Mac. Only the way paths are written and some words differ.
const MAC = document.documentElement.dataset.system === 'mac', SEP = MAC ? '/' : '\\', JOIN = ' ' + SEP + ' ';
const SYSTEM = MAC ? 'macOS' : 'Windows', FINDER = MAC ? 'Finder' : 'File Explorer', PLAY_IN = MAC ? 'Play in its app' : 'Play in Windows', OPEN_IN = MAC ? 'Open in its app' : 'Open in Windows';
/** The part of a path that says which drive it is on. */
const driveOf = p => MAC ? (/^\/volumes\/[^/]+/i.exec(p) || ['/'])[0] : p.slice(0, 2);
const short = p => p.split(SEP).filter(Boolean).slice(-2).join(JOIN);
/** The name of a chosen place where there is little room. */
const placeName = p => MAC ? p.split(SEP).filter(Boolean).pop() || 'Startup disk' : p;
/** True when an element shows on the page. Safari knows the question since version 17.4. */
const isShown = e => e.checkVisibility ? e.checkVisibility({ visibilityProperty: true }) : e.offsetParent !== null;
const bare = p => p.endsWith(SEP) ? p.slice(0, -1) : p;
const day = s => { if (!s) return ''; const [y, m, d] = s.split('-'); return new Date(y, m - 1, d).toLocaleDateString(undefined, { year: 'numeric', month: 'short', day: 'numeric' }); };
const changed = s => 'changed ' + day(s.slice(0, 10)) + (s.length > 10 ? ', ' + s.slice(11, 16) : '');
const fileUrl = (path, f, n) => path + '?f=' + f + '&n=' + encodeURIComponent(n);

const IMG = ['jpg', 'jpeg', 'png', 'gif', 'bmp', 'webp', 'avif'];
const RAW = ['heic', 'cr2', 'cr3', 'tif', 'tiff', 'psd', 'rw2', 'nef', 'arw', 'dng'];
const PLAY = ['mov', 'mp4', 'm4v', 'webm'];                                   // a page can play these
const CLIP = ['m2ts', 'mts', 'avi', 'wmv', 'flv', 'mpg', 'mpeg', 'mkv', '3gp']; // the system makes a short preview of these
const VID = [...PLAY, ...CLIP];
const AUD = ['mp3', 'wav', 'm4a', 'flac', 'ogg'];
const HELP = ['db', 'ds_store', 'aae', 'thm', 'modd', 'moff', 'ini', 'lnk', 'tmp', 'xml', 'plist'];
const LEFTOVER = ['thumbs.db', 'desktop.ini', '.ds_store'];                   // these never keep a folder alive
const kind = n => { const e = ext(n); return n.startsWith('._') ? 'mac' : IMG.includes(e) || RAW.includes(e) ? 'photo' : VID.includes(e) ? 'video' : AUD.includes(e) || e === 'wma' ? 'audio' : 'doc'; };
const moving = n => ['video', 'audio'].includes(kind(n)) && ext(n) !== 'wma';

let messageTimer;
function msg(text) {
  (['ask', 'where', 'view', 'xp'].map($).find(d => d.open) || document.body).append($('msg'));
  $('msg').textContent = text;
  $('msg').hidden = false;
  clearTimeout(messageTimer);
  messageTimer = setTimeout(() => $('msg').hidden = true, 6000);
}
function fail(text) { $('err').textContent = text; $('err').hidden = false; }

class Refused extends Error { }
async function answer(r) {
  if (r.ok) return r.json();
  const text = await r.text();
  throw r.status >= 400 && r.status < 500 ? new Refused(text) : new Error(text);
}
const get = url => fetch(url).then(answer);
const post = (url, body) => fetch(url, { method: 'POST', headers: { 'Content-Type': 'application/json', 'X-Review': '1' }, body: JSON.stringify(body || {}) }).then(answer);
/** Runs a request and explains a failure to the person. Returns null when it failed. */
async function attempt(promise) {
  try { const r = await promise; $('err').hidden = true; return r; }
  catch (e) { if (e instanceof Refused) msg(e.message); else fail('That did not work. Check that the OneToKeep window is still open, then try again.'); return null; }
}
function ask(text, yes, rest) {
  return new Promise(done => {
    $('askt').textContent = text; $('askyes').textContent = yes; $('askyes').className = / for good$/.test(yes) ? 'danger' : 'main'; $('askrest').hidden = !rest; $('askrest').textContent = rest || '';
    const close = v => { $('ask').onclose = null; $('ask').close(); done(v); };
    $('askyes').onclick = () => close('yes'); $('askrest').onclick = () => close('rest'); $('askno').onclick = () => close(null);
    $('ask').onclose = () => { if (!$('ask').open) done(null); }; // the event of the question before this one can still be on its way
    $('ask').showModal();
    if (/ for good$/.test(yes)) $('askno').focus();
  });
}

// The second half of a double click must not reach the button that is under the mouse by then.
addEventListener('click', e => {
  if (e.detail > 1 && e.target.closest('button') && !e.target.closest('#prev, #next, #undo, #vundo, #xundo, .hb')) { e.preventDefault(); e.stopImmediatePropagation(); }
}, true);
// A key that is held down does not go through one row after another.
addEventListener('keydown', e => { if (e.repeat && e.key === 'Enter' && e.target.closest('button')) e.preventDefault(); }, true);
/** Runs a redraw and gives the keyboard focus back to the same control, or to the heading when it is gone. */
function keepFocus(box, heading, redraw) {
  const a = document.activeElement, had = a && a !== box && box.contains(a), name = e => e.dataset.f || e.getAttribute('aria-label') || e.textContent;
  const same = k => [...box.querySelectorAll('button, select, input, textarea, summary')].filter(e => name(e) === k), key = had && name(a), n = had ? same(key).indexOf(a) : 0;
  redraw();
  if (!had || a.isConnected) return;
  const all = same(key), to = all[n] || all[0] || heading();
  if (to) focusOn(to);
}
let lastItem = null; // the item in Rows, Gallery or Easy folders that had the focus last
addEventListener('focusin', e => lastItem = e.target.closest('#stream [data-k]'));
/** When the button that was used is gone or can't be used any more, its item gets the focus, or else the text at the top of the page or window. */
function rescue() {
  const a = document.activeElement;
  if (a && a !== document.body && a.tagName !== 'DIALOG' && !a.disabled && isShown(a)) return;
  const open = ['ask', 'where', 'view', 'xp'].find(d => $(d).open);
  if (open === 'ask' || open === 'where') return;
  const near = !open && lastItem && lastItem.isConnected && [...lastItem.querySelectorAll('button')].find(b => !b.disabled && isShown(b));
  const to = near || (open === 'view' ? $('pos') : open === 'xp' ? $('xt') : mode === 'folders' ? $('detail').querySelector('h2') : $('stream').querySelector('h2, .count, .empty'));
  if (to) focusOn(to);
}
for (const kind of ['click', 'keydown']) addEventListener(kind, e => { if (kind === 'click' ? !e.detail : e.ctrlKey || /^[ak]$/i.test(e.key)) for (const wait of [60, 500]) setTimeout(rescue, wait); });
function focusOn(e) { if (!e.matches('button, select, input, textarea, summary')) e.tabIndex = -1; e.focus({ preventScroll: true }); }

// ---- The scan and the decisions ----
const G_ = 0, F_ = 1, N_ = 2, B_ = 3, M_ = 4, R_ = 5, L_ = 6, A_ = 7, Y_ = 8; // file: group, folder, name, bytes, modified, role, names on disk, added, reason
const KEEP = 0, EXTRA = 1;                                                   // roles; 2 is "leave alone"
let D = null;             // scan data
let S = {};               // decisions by file number: 'r' is removed, 'k' was chosen to stay. Every other copy stays too, but can still be suggested
let F = {};               // folder choices by folder number: { outcome, left, note, home }
let T = {};               // videos to shorten, by group number: { start, end } in seconds
let G = new Map();        // group -> files that are still in place
let X = [];               // folders with copies, other than the one to keep. "extra" counts those that are suggested for removal
let low = [];             // folder paths in lower case, for searching
let M = new Set();        // files that "Use all suggestions" decided, and nobody changed since
let gone = new Set(), multi = false, undo = [], mode = 'scan', lastView = 'rows';
let byName, sigs, quick, homes, atHome; // worked out when first needed

async function load() {
  await saved();
  const [data, scan] = await Promise.all([get('/api/data'), get('/api/scan')]);
  hush();
  if (!data.id) { D = null; M = new Set(); S = {}; F = {}; T = {}; G = new Map(); X = []; progress(); return scan; }
  undo = D && D.id === data.id ? [...setAside, ...undo] : []; setAside = [];
  D = data;
  const state = await get('/api/state');
  S = state.files; F = state.folders || {}; T = state.trims || {}; M = new Set(state.suggested || []);
  byName = sigs = quick = homes = atHome = null;
  gone = new Set(D.gone); multi = D.drives.length > 1; low = D.folders.map(f => f.toLowerCase());
  const folders = new Map();
  G = new Map();
  D.files.forEach((f, i) => { if (gone.has(i)) return; if (!G.has(f[G_])) G.set(f[G_], []); G.get(f[G_]).push(i); });
  for (const [g, ids] of G) if (ids.length < 2) G.delete(g);
  for (const [g, ids] of G) for (const i of ids) {
    const f = D.files[i];
    if (f[R_] !== EXTRA && (i === lead(g) || f[L_] > 1)) continue;
    if (!folders.has(f[F_])) folders.set(f[F_], { f: f[F_], ids: [], b: 0, extra: 0, keeps: new Map() });
    const x = folders.get(f[F_]), k = D.files[keeperOf(i)][F_];
    x.ids.push(i); x.b += f[B_]; x.extra += f[R_] === EXTRA; x.keeps.set(k, (x.keeps.get(k) || 0) + 1);
  }
  X = [...folders.values()].sort((a, b) => b.b - a.b);
  cur = cur && X.find(x => x.f === cur.f) || null;
  const chosen = $('step').value, option = (v, t) => { const o = el('option', '', t); o.value = v; $('step').append(o); };
  $('step').textContent = '';
  option('', 'Everything');
  D.steps.forEach((n, i) => option(i, placeName(n)));
  if (multi) { option('both', 'On more than one drive'); $('step').lastChild.id = 'both'; }
  if ([...$('step').options].some(o => o.value === chosen)) $('step').value = chosen;
  $('step').hidden = D.steps.length < 2 && !multi;
  const kinds = new Set([...G.values()].map(ids => kind(D.files[ids[0]][N_])));
  if (type && !kinds.has(type)) type = '';
  [...$('types').children].forEach(b => { b.hidden = b.dataset.t !== '' && !kinds.has(b.dataset.t); b.setAttribute('aria-pressed', b.dataset.t === type); });
  $('albums').textContent = '';
  const poor = new Set(D.homes);
  D.folders.filter((p, i) => !poor.has(i)).sort().forEach(p => { const o = el('option'); o.value = p; $('albums').append(o); });
  dropOldUndo(); undoLabel(); progress();
  if ($('view').open && vl.some(g => !G.has(g))) $('view').close();
  return scan;
}

const near1 = (a, b) => D.drive[D.files[a][F_]] === D.drive[D.files[b][F_]]; // on the same drive
const across = ids => multi && ids.some(i => !near1(i, ids[0]));
const group = id => G.get(D.files[id][G_]) || [id];
/** The copy that stays when this one is removed, on the same drive when there is one. */
const keeperOf = id => {
  const g = group(id).filter(j => j !== id);
  return g.find(j => near1(j, id) && D.files[j][R_] === KEEP) ?? g.find(j => near1(j, id) && D.files[j][R_] === 2) ?? g.find(j => D.files[j][R_] === KEEP) ?? g[0];
};
const extras = g => G.get(g).filter(i => D.files[i][R_] === EXTRA);
/** Finished when something was decided and no suggestion is open. */
const settled = g => G.get(g).some(i => S[i]) && !openCount(g);
const lead = g => G.get(g).find(i => D.files[i][R_] === KEEP) ?? G.get(g)[0];
/** The copy on another drive that is not suggested for removal. It only gets a label, and can be removed like any other copy. */
const isBackup = id => multi && D.files[id][R_] !== EXTRA && G.has(D.files[id][G_]) && !near1(id, lead(D.files[id][G_]));
/** The copy to keep first, then the others that are not suggested for removal, so a copy on another drive is easy to see. */
const order = g => { const at = i => [0, 2, 1][D.files[i][R_]]; return [...G.get(g)].sort((a, b) => at(a) - at(b)); };
const keepAll = g => { const c = {}; G.get(g).forEach(i => c[i] = 'k'); return c; };
const left = x => x.ids.filter(i => !S[i]).length;
/**
 * The one button of every copy: Remove, or Don't remove. A copy that is taken off again counts as chosen to stay, so no suggestion marks it later.
 * "alone" is for places that show only this copy. Elsewhere the person sees all copies, so the others are chosen to stay, except those that are still suggested.
 */
async function toggle(id, alone) {
  if (S[id] === 'r') return decide({ [id]: 'k' });
  const rest = group(id).filter(j => j !== id), c = { [id]: 'r' };
  if (rest.length && rest.every(j => S[j] === 'r')) {
    if (rest.length > 1) return msg('One copy has to stay. To remove this one, first take the mark off another copy.');
    if (!await ask('One copy has to stay, and the other one is marked for removal. Remove this one instead, and let the other one stay?', 'Remove this one instead')) return;
    c[rest[0]] = 'k';
  } else if (alone) { const k = staysFor(id); if (k !== undefined && !S[k]) c[k] = 'k'; }
  else {
    const was = S[id]; S[id] = 'r';
    const open = openIn(group(id));
    if (was) S[id] = was; else delete S[id];
    rest.forEach(j => { if (!S[j] && open[j] !== 'r') c[j] = 'k'; });
  }
  decide(c);
}
/** Asks before a button for a whole folder marks files that were chosen to stay. Returns the ones to leave alone, or null for "Cancel". */
async function leaveKept(ids) {
  const kept = ids.filter(i => S[i] === 'k' && group(i).some(j => j !== i && S[j] !== 'r')), one = kept.length === 1;
  if (!kept.length) return new Set();
  const a = await ask(num(kept.length) + ' of these files ' + (one ? 'is' : 'are') + ' set to stay.', 'Leave ' + (one ? 'that one' : 'those ' + num(kept.length)), one ? 'Mark it too' : 'Mark them too');
  return a ? new Set(a === 'yes' ? kept : []) : null;
}

// Choices show at once and are saved in the background, so a slow drive never holds up a click.
const noChanges = () => ({ files: {}, folders: {}, trims: {}, suggested: {} });
let pending = noChanges(), saving = null;
const unsaved = () => Object.keys(pending.files).length + Object.keys(pending.folders).length + Object.keys(pending.trims).length;
/** The same rule as in the app: at least one copy stays, and files with several names stay. */
function refusedLocally(ch) {
  const now = i => i in ch && ch[i] !== 'r' ? ch[i] : S[i], taken = new Set(), last = [], linked = [];
  Object.keys(ch).filter(k => ch[k] === 'r').map(Number).sort((a, b) => a - b).forEach(i => {
    if (D.files[i][L_] > 1) linked.push(i);
    else if (group(i).some(j => j !== i && now(j) !== 'r' && !taken.has(j))) taken.add(i);
    else last.push(i);
  });
  return { last, linked };
}
function saved() { return saving || Promise.resolve(); }
/** The Mac window waits for this when it is closed right after a click. The Windows window asks the page instead. */
const tellWindow = text => { try { if (window.external && window.external.sendMessage) window.external.sendMessage(text); } catch (e) { } };
function save() {
  if (!saving) { tellWindow('saving'); saving = saveAll().finally(() => { saving = null; tellWindow('saved'); }); }
  return saving;
}
async function saveAll() {
  $('sv').textContent = 'Saving...';
  while (unsaved()) {
    const b = pending;
    pending = noChanges();
    try {
      const r = await post('/api/decide', { scan: D.id, ...b, suggested: Object.keys(b.suggested).map(Number) });
      $('err').hidden = true;
      if ((r.lastCopy.length || r.linked.length) && !unsaved()) await reread();
    } catch (e) {
      if (e instanceof Refused) { pending = noChanges(); await reread().catch(() => { }); msg(e.message); $('sv').textContent = ''; return; }
      for (const k in pending.files) delete b.suggested[k];
      pending = { suggested: { ...b.suggested, ...pending.suggested }, files: { ...b.files, ...pending.files }, folders: { ...b.folders, ...pending.folders }, trims: { ...b.trims, ...pending.trims } };
      fail('Your last choices are not saved yet. Check that the OneToKeep window is still open. Trying again...');
      await new Promise(r => setTimeout(r, 2000));
    }
  }
  $('sv').textContent = 'Saved';
}
async function reread() { const s = await get('/api/state'); S = s.files; F = s.folders || {}; T = s.trims || {}; M = new Set(s.suggested || []); undo = []; undoLabel(); progress(); setMode(mode); }
addEventListener('beforeunload', e => { if (saving) e.preventDefault(); });

/** Changes decisions for files, choices for folders, and which part of a video to keep. "suggested" lists the files that "Use all suggestions" decides. */
function decide(changes, folders, isUndo, trims, suggested) {
  folders = folders || {};
  const back = {}, fback = {}, tback = {}, tnow = {}, bySuggestion = new Set(suggested || []), was = [];
  for (const g in trims || {}) { tback[g] = T[g] || null; tnow[g] = trims[g]; if (trims[g]) T[g] = trims[g]; else delete T[g]; pending.trims[g] = trims[g]; dirty.add(+g); }
  if (!isUndo) for (const k in folders) if (F[k] && F[k].home && !(folders[k] && 'home' in folders[k])) folders[k] = { left: '', note: '', ...folders[k], home: F[k].home };
  if (!isUndo) for (const k in folders) if (plainChoice(folders[k]) === plainChoice({})) folders[k] = null;
  const { last, linked } = refusedLocally(changes), no = new Set([...last, ...linked].map(String));
  for (const k in changes) {
    dirty.add(D.files[k][G_]);
    if (no.has(k)) continue;
    back[k] = S[k] || '';
    if (changes[k]) S[k] = changes[k]; else delete S[k];
    pending.files[k] = changes[k];
    if (M.has(+k)) was.push(+k);
    if (changes[k] && bySuggestion.has(+k)) { M.add(+k); pending.suggested[k] = 1; } else { M.delete(+k); delete pending.suggested[k]; }
  }
  for (const k in folders) {
    fback[k] = F[k] || null;
    if (folders[k]) F[k] = folders[k]; else delete F[k];
    pending.folders[k] = folders[k];
  }
  const files = Object.keys(back), places = Object.keys(fback);
  if (!isUndo && (trims || files.some(k => back[k] !== (S[k] || '')) || places.some(k => JSON.stringify(fback[k]) !== JSON.stringify(F[k] || null)))) {
    const now = {}, fnow = {};
    files.forEach(k => now[k] = S[k] || ''); places.forEach(k => fnow[k] = F[k] || null);
    undo.push({ c: back, f: fback, now, fnow, t: tback, tnow, s: was, at: new Date(), x: places.length ? +places[0] : null });
  }
  undoLabel(); progress(); counts();
  if (unsaved()) save();
  if (last.length) msg(last.length === 1 ? 'Not changed: at least one copy has to stay.' : num(last.length) + ' files were not changed, because at least one copy has to stay.');
  else if (linked.length) msg('Not changed: this file has more than one name on the disk, so removing one of them frees no space.');
  else if (multi && !isUndo) {
    const alone = files.filter(k => S[k] === 'r' && !group(+k).some(j => near1(j, +k) && S[j] !== 'r'));
    if (alone.length) msg('Note: ' + (alone.length === 1 ? 'the only copy left is' : num(alone.length) + ' files now have their only copy') + ' on another drive.');
  }
}
function progress() {
  let total = 0, open = 0, bytes = 0, marked = 0;
  for (const [g, ids] of G) { open += openCount(g); for (const i of ids) { if (D.files[i][R_] === EXTRA) total++; if (S[i] === 'r') { marked++; bytes += D.files[i][B_]; } } }
  const done = total - open;
  $('prog').textContent = D ? !total ? G.size ? 'No suggestions' : 'Nothing to decide' : num(done) + ' of ' + num(total) + ' decided' : ''; $('prog').title = bytes ? size(bytes) + ' marked for removal' : '';
  $('bar').style.width = (total ? done / total * 100 : 0) + '%';
  // The way to the next step is on the page where the choices are made, so nobody has to look for it.
  const ready = marked || Object.keys(T).some(g => G.has(+g)) || (D && movingMerges().length > 0);
  $('next3').hidden = !ready; $('next3').textContent = marked ? 'Next: remove ' + plural(marked, 'copy', 'copies') : 'Next: clean up';
  $('useall').hidden = !open; $('useall').className = ready ? '' : 'gold'; $('useall').textContent = allText(open);
}
const goText = n => n === 1 ? 'Remove the suggested copy' : 'Remove the ' + num(n) + ' suggested copies';
/** What happens to an item, such as "1 goes, 2 stay". */
const tally = g => { const n = G.get(g).length, r = G.get(g).filter(i => S[i] === 'r').length, s = n - r; return r ? num(r) + (r === 1 ? ' goes, ' : ' go, ') + num(s) + (s === 1 ? ' stays' : ' stay') : 'all ' + num(n) + ' stay'; };
/** The same, for an item that can still have open suggestions. */
const status = g => settled(g) ? 'Done: ' + tally(g) : G.get(g).some(i => S[i] === 'r') ? tally(g) + ' so far' : 'all stay so far';
const allText = n => n === 1 ? 'Use the suggestion' : 'Use all ' + num(n) + ' suggestions';
/** The suggestions that are still open, for these copies of one file. Choices made by hand always win, and a copy only goes when one on the same drive stays. */
function openIn(ids, c = {}) {
  for (const i of ids) {
    const f = D.files[i];
    if (S[i] || f[R_] !== EXTRA || f[L_] > 1) continue;
    let k = ids.find(j => S[j] === 'k' && near1(j, i)) ?? ids.find(j => S[j] !== 'r' && D.files[j][R_] !== EXTRA && near1(j, i));
    // Without the backup rule, the copy that is kept can be on another drive.
    if (k === undefined && !ids.some(j => D.files[j][R_] !== EXTRA && near1(j, i))) k = ids.find(j => S[j] !== 'r' && D.files[j][R_] === KEEP);
    if (k === undefined) continue;
    c[i] = 'r'; if (!S[k]) c[k] = 'k';
  }
  return c;
}
const openCount = g => Object.values(openIn(G.get(g))).filter(v => v === 'r').length;
function openSuggestions() { const c = {}; for (const ids of G.values()) openIn(ids, c); return c; }
/** Marks everything that is suggested, as one change, and shows it. Nothing moves. */
function useAll() {
  const c = openSuggestions(), n = Object.values(c).filter(v => v === 'r').length;
  if (!n) return msg('Nothing is left to mark. The other suggestions don\'t fit what you chose by hand.');
  endPeek();
  decide(c, null, false, null, Object.keys(c).map(Number));
  setMode('sum');
  msg(plural(n, 'copy is', 'copies are') + ' marked. Nothing has moved yet, and Undo takes it all back.');
}
$('useall').onclick = useAll;
const anyChoice = () => [S, F, T].some(o => Object.keys(o).length > 0);
/** Back to the start: every mark, trim and folder choice goes, as one change. The list and the suggestion rules stay. */
async function clearAll() {
  if (!await ask('Clear all your choices? No copy is marked for removal any more, and trims and folder choices are cleared too. Your files and the list stay as they are.\n\nYou can undo this until you close the app.', 'Clear all choices')) return;
  const c = {}, f = {}, t = {};
  for (const k in S) c[k] = '';
  for (const k in F) f[k] = { home: {} };
  for (const k in T) t[k] = null;
  endPeek();
  decide(c, f, false, t);
  undo[undo.length - 1].all = true;
  $('hide').checked = false;
  setMode('scan');
  msg('All choices are cleared. Undo brings them back.');
}
function undoLabel() {
  for (const i of ['undo', 'vundo', 'xundo']) { $(i).disabled = !undo.length; $(i).textContent = undo.length ? 'Undo (' + undo.length + ')' : 'Undo'; }
  document.querySelectorAll('.hb').forEach(b => b.disabled = !undo.length);
  if (peeked && !undo.includes(peeked)) endPeek();
}
let setAside = []; // the changes that can be undone again once the files have moved
/** The same choice can come back from the app with its parts in another order, or with empty parts left out. */
const plainChoice = v => v ? JSON.stringify([v.outcome || '', v.left || '', v.note || '', Object.entries(v.home || {}).sort((a, b) => a[0] - b[0])]) : '';
const asideUndo = () => { setAside = undo; undo = []; undoLabel(); };
/** Files that moved and folders that are empty now have no choice any more. This takes them out of the list of changes, and changes that are empty then. */
function dropOldUndo() {
  const now = { c: { ...S }, f: { ...F }, t: { ...T } }, plain = v => JSON.stringify(v ? [v.start, v.end] : null);
  for (const b of [...undo].reverse()) {
    const over = new Set(Object.keys(b.c).filter(k => gone.has(+k) || (b.now[k] === 'r' && now.c[k] !== 'r')).map(k => D.files[k][G_])); // also the copies that were set to stay with them
    for (const [was, is, at, form] of [[b.c, b.now, now.c, v => v || ''], [b.f, b.fnow, now.f, plainChoice], [b.t, b.tnow, now.t, plain]])
      for (const k in was) if ((was === b.c && (gone.has(+k) || (is[k] === 'k' && over.has(D.files[k][G_])))) || (was === b.f && D.total[k] === 0) || form(at[k]) !== form(is[k]) || form(was[k]) === form(is[k])) { delete was[k]; delete is[k]; } else at[k] = was[k];
  }
  undo = undo.filter(b => [b.c, b.f, b.t].some(o => Object.keys(o).length));
}
/** Takes one change back. Files that were changed again later keep the later choice. */
function takeBack(b) {
  const same = (x, y) => JSON.stringify(x ? [x.start, x.end] : null) === JSON.stringify(y ? [y.start, y.end] : null), c = {}, f = {}, t = {};
  let later = 0;
  for (const k in b.c) if ((S[k] || '') === b.now[k]) c[k] = b.c[k]; else later++;
  for (const k in b.f) if (plainChoice(F[k]) === plainChoice(b.fnow[k])) f[k] = b.f[k]; else later++;
  for (const k in b.t) if (same(T[k], b.tnow[k])) t[k] = b.t[k]; else later++;
  const last = refusedLocally(c).last;
  last.forEach(k => { delete c[k]; later++; });
  if (last.length && ![c, f, t].some(o => Object.keys(o).length)) return msg('This one can\'t be undone by itself, because one copy has to stay. Undo your later choice for this file first.');
  const off = Object.keys(c).filter(k => S[k] === 'r' && c[k] !== 'r').length, on = Object.keys(c).filter(k => S[k] !== 'r' && c[k] === 'r').length;
  undo = undo.filter(u => u !== b);
  decide(c, f, true, t, b.s);
  const n = Object.keys(c).length;
  if (b.all && !later) return msg('Undone. All your choices are back.');
  if (Object.keys(t).length) return msg('Undone. The trim is back to how it was.');
  if (n || Object.keys(f).length) msg((n ? 'Undone. ' + ([off ? plural(off, 'copy is', 'copies are') + ' not marked any more' : '', on ? plural(on, 'copy is', 'copies are') + ' marked again' : ''].filter(Boolean).join(', and ') || plural(n, 'choice is', 'choices are') + ' back to how ' + (n === 1 ? 'it was' : 'they were')) + '.' : 'Undone. The folder choice is back to how it was.') + (later ? ' Later choices were left as they are.' : ''));
  else msg('Nothing to undo there, because it was changed again later.');
}
function undoLast() {
  if (!undo.length) return;
  const b = undo[undo.length - 1];
  takeBack(b);
  if ($('view').dataset.trim) draw();
  if ($('view').open && !$('view').dataset.solo) { const i = vl.indexOf(groupsOf(b)[0]); if (i >= 0 && i !== vi) { vi = i; draw(); } else draw(true); }
  else { const y = b.x != null && X.find(x => x.f === b.x); if (y && mode === 'folders') cur = y; refresh(); }
}
$('undo').onclick = $('vundo').onclick = $('xundo').onclick = undoLast;
// A file that is dropped on the window would open in place of this page.
for (const kind of ['dragover', 'drop']) addEventListener(kind, e => { if (e.dataTransfer && [...e.dataTransfer.types].includes('Files')) e.preventDefault(); });
addEventListener('keydown', e => { if ((e.ctrlKey || e.metaKey) && !e.shiftKey && e.key.toLowerCase() === 'z' && !e.target.matches('input:not([type=checkbox]), textarea') && !$('ask').open && !$('where').open) { e.preventDefault(); undoLast(); } });
function openLocal(f, n, how) { post('/api/open', { f, n: n || '', mode: how }).then(r => { if (!r.ok) msg(r.message); }).catch(() => msg(SYSTEM + ' could not open that.')); }

// ---- History of choices: see each one, go to it, and undo just that one ----
let peeked = null, firstFolder = null;
const groupsOf = b => [...new Set([...Object.keys(b.c).map(k => D.files[k][G_]), ...Object.keys(b.t).map(Number)])].filter(g => G.has(g));
const word = v => ({ k: 'Stays', r: 'Remove' })[v] || 'Clear';
function folderWord(v) {
  if (!v) return 'No choice for the folder';
  const to = v.left && v.left.startsWith('move:') ? short(D.folders[+v.left.slice(5)]) : '';
  const homes = Object.keys(v.home || {}).length;
  return v.outcome === 'merge' ? 'Merge into ' + to : v.outcome === 'both' ? 'Keep both folders' : to ? 'Move the files that are left to ' + to : v.left === 'stay' ? 'Leave the other files here' : v.left === 'sort' ? 'Sort the other files later' : homes ? plural(homes, 'file') + ' with a chosen folder' : v.note ? 'A note: ' + v.note : 'No choice for the folder';
}
/** A short title and the place of one change. */
function describe(b) {
  if (b.all) return { title: 'Cleared all choices', place: Object.keys(b.c).length ? plural(Object.keys(b.c).length, 'file') : '' };
  const cut = Object.keys(b.t)[0];
  if (cut) return { title: b.tnow[cut] ? 'Trim to ' + part(b.tnow[cut]) : 'Keep the full video', place: G.has(+cut) ? D.files[lead(+cut)][N_] : '' };
  const ids = Object.keys(b.c), n = v => ids.filter(k => b.now[k] === v).length, rm = n('r'), keep = n('k'), clear = n('');
  const counts = [rm && num(rm) + ' marked for removal', keep && num(keep) + ' set to stay', clear && num(clear) + ' cleared'].filter(Boolean).join(', ');
  if (b.x != null) return { title: folderWord(b.fnow[b.x]), place: short(D.folders[b.x]) + (counts ? ': ' + counts : '') };
  const f = D.files[ids.find(k => b.now[k] === 'r') || ids[0]], groups = new Set(ids.map(k => D.files[k][G_])).size;
  if (ids.length === 1 || (groups === 1 && rm === 1)) return { title: word(rm ? 'r' : b.now[ids[0]]) + ': ' + f[N_], place: 'In ' + short(D.folders[f[F_]]) };
  const text = counts;
  if (groups === 1) return { title: f[N_] + ', ' + ids.length + ' copies', place: text };
  const from = new Set(ids.filter(k => b.now[k] === 'r').map(k => D.files[k][F_]));
  return { title: plural(groups, 'item'), place: text + (from.size === 1 ? ', removing from ' + short(D.folders[f[F_]]) : '') };
}
const clockTime = d => d.toLocaleTimeString(undefined, { hour: 'numeric', minute: '2-digit' });
let changesOpen = false; // a click outside the list closes it, also a click on the arrow itself
function showChanges(e) {
  const was = changesOpen; changesOpen = false;
  const h = $('hist'), r = e.currentTarget.getBoundingClientRect(), all = [...undo].reverse();
  if (h.matches(':popover-open')) return e.detail > 1 ? null : h.hidePopover();
  if (was && !(e.detail > 1)) return; // the second half of a double click leaves the list open
  (e.currentTarget.closest('dialog') || document.body).append(h);
  h.textContent = '';
  h.append(el('p', 'path', 'Your changes since you opened the app, newest first. Click one to go to it.'));
  all.slice(0, 200).forEach(b => {
    const t = describe(b), q = btn('', () => { h.hidePopover(); peek(b); }, 'hi');
    q.append(el('time', '', clockTime(b.at)), el('b', '', t.title), el('small', '', t.place));
    if (b === peeked) q.setAttribute('aria-current', 'true');
    h.append(q);
  });
  if (all.length > 200) h.append(el('p', 'path', 'Older changes are not listed. Undo still reaches them.'));
  h.showPopover();
  h.style.left = Math.max(10, Math.min(r.left, innerWidth - h.offsetWidth - 10)) + 'px';
  h.style.top = (r.bottom + h.offsetHeight + 16 < innerHeight ? r.bottom + 6 : Math.max(10, r.top - h.offsetHeight - 6)) + 'px';
  h.querySelector('.hi').focus({ preventScroll: true });
}
document.querySelectorAll('.hb').forEach(b => { b.onpointerdown = () => changesOpen = $('hist').matches(':popover-open'); b.onclick = showChanges; });
/** Goes to the place of one change and shows what it was before. Nothing changes until the person chooses. */
function peek(b) {
  endPeek();
  if ($('xp').open) $('xp').close();
  peeked = b;
  const groups = groupsOf(b), x = b.x != null && X.find(y => y.f === b.x);
  if (b.all) { if ($('view').open) $('view').close(); }
  else if (b.x != null) {
    if ($('view').open) $('view').close();
    $('step').value = ''; $('q').value = ''; $('hide').checked = false;
    if (Object.keys((b.fnow[b.x] || b.f[b.x] || {}).home || {}).length) { firstFolder = b.x; setMode('home'); firstFolder = null; }
    else if (x) { cur = x; tab = 'dup'; setMode('folders'); const c = document.querySelector('.fi[aria-current=true]'); if (c) c.scrollIntoView({ block: 'center' }); }
    else explore(b.x);
  } else if (groups.length) view(groups, 0);
  paintPeek();
}
function paintPeek() {
  const b = peeked, p = $('peek');
  if (!b) return;
  if ($('view').open) document.querySelector('#view .vh').after(p); else if ($('xp').open) document.querySelector('#xp .vh').after(p); else document.querySelector('main').before(p);
  const t = describe(b), text = el('div'), inView = $('view').open ? vl[vi] : null, ids = Object.keys(b.c).filter(k => inView == null || D.files[k][G_] === inView);
  p.textContent = '';
  text.append(el('b', '', 'Your change at ' + clockTime(b.at) + ': ' + t.title), el('div', 'path', t.place));
  const l = el('ul');
  for (const k in b.f) l.append(el('li', '', 'Folder: was "' + folderWord(b.f[k]) + '", now "' + folderWord(b.fnow[k]) + '"'));
  for (const k in b.t) l.append(el('li', '', 'Video: was "' + (b.t[k] ? part(b.t[k]) : 'full length') + '", now "' + (b.tnow[k] ? part(b.tnow[k]) : 'full length') + '"'));
  if (ids.length <= 6) ids.forEach(k => l.append(el('li', '', D.files[k][N_] + ' in ' + short(D.folders[D.files[k][F_]]) + ': was "' + word(b.c[k]) + '", now "' + word(b.now[k]) + '"')));
  else if (ids.length) { const was = new Set(ids.map(k => b.c[k])); l.append(el('li', '', plural(ids.length, 'file') + (was.size === 1 ? ', before: "' + word([...was][0]) + '"' : ', with different choices before'))); }
  if (!b.all) text.append(l);
  p.append(text, btn('Undo this change', () => { endPeek(); takeBack(b); if ($('view').open) draw(true); else refresh(); }, 'main'), btn('Leave as it is', () => { endPeek(); if ($('view').open) $('view').close(); }));
  p.hidden = false;
}
function endPeek() { peeked = null; $('peek').hidden = true; }

// ---- Folders that can be typed, picked or chosen from the list ----
function learnFolder(n, path) {
  D.folders[n] = path; low[n] = path.toLowerCase();
  if (D.drive[n] === undefined) { const k = low.findIndex((p, i) => i !== n && D.drive[i] !== undefined && p && (MAC ? driveOf(p) === driveOf(low[n]) : p.slice(0, 3) === low[n].slice(0, 3))); D.drive[n] = k < 0 ? -1 : D.drive[k]; }
}
async function folderNumber(text) {
  const t = bare(text.trim()).toLowerCase();
  if (!t) { msg('Type or choose a folder first.'); return null; }
  const known = low.findIndex(p => bare(p) === t);
  if (known >= 0) return known;
  const r = await attempt(post('/api/place', { path: text }));
  if (!r) return null;
  learnFolder(r.n, r.path);
  return r.n;
}
async function browse(several) {
  const a = await attempt(post('/api/pick', { several: !!several }));
  if (a && !a.available) msg('The folder window only opens in the app. Type the folder instead.');
  return a ? a.paths : [];
}
/** Asks for one folder. Returns its number, or null. */
function askFolder(text) {
  return new Promise(done => {
    const i = $('wherei');
    $('wheret').textContent = text; i.value = '';
    const close = v => { $('where').onclose = null; $('where').close(); done(v); };
    const ok = async () => { const n = await folderNumber(i.value); if (n != null) close(n); };
    $('whereok').onclick = ok; i.onkeydown = e => { if (e.key === 'Enter') { e.preventDefault(); ok(); } };
    $('wherepick').onclick = async () => { const [p] = await browse(); if (p) i.value = p; };
    $('whereno').onclick = () => close(null);
    $('where').onclose = () => { if (!$('where').open) done(null); };
    $('where').showModal(); i.focus();
  });
}

// ---- Tags: which year folder, which drive, and why ----
const yearOf = f => (/[\\/]((?:19|20)\d\d)(?=[\\/]|$)/.exec(D.folders[f]) || [])[1] || '';
const driveName = f => D.drives[D.drive[f]] || driveOf(D.folders[f]);
/** The name of the drive of a folder, for places where the other folder is on another drive. */
const onDrive = (f, other) => D.drive[f] === D.drive[other] ? '' : driveName(f) + ', ';
function yearTag(p, folders) {
  const y = [...new Set(folders.map(yearOf).filter(Boolean))].sort();
  if (y.length) { const s = el('span', 'year', y.length > 3 ? y[0] + ' to ' + y[y.length - 1] : y.join(', ')); s.title = 'Year folder'; p.append(s); }
  return p;
}
function placeTag(p, f, id) {
  const b = /[\\/][^\\/]*\b((?:19|20)\d\d)\b[^\\/]*\bbackup\b/i.exec(D.folders[f]);
  if (!multi && !b) return p;
  const s = el('span', 'place d' + Math.max(0, D.drive[f]) % 3, (multi ? driveName(f) : '') + (b ? (multi ? ', ' : '') + b[1] + ' backup' : ''));
  if (id !== undefined && isBackup(id)) { const l = el('span', 'bk', ', suggested backup'); l.hidden = !backupNow(id); s.append(l); }
  s.title = D.folders[f]; p.append(s);
  return p;
}
/** The label goes away once this copy, or the one it is a backup of, is marked for removal. */
const backupNow = id => isBackup(id) && S[id] !== 'r' && S[lead(D.files[id][G_])] !== 'r';
function whyText(g) {
  if (!extras(g).length) return G.get(g).some(i => S[i] === 'r') ? '' : (across(G.get(g)) ? 'The copies are on different drives, so the' : 'The') + ' app does not suggest removing any. You still can.';
  const i = G.get(g).find(i => D.files[i][R_] === KEEP && D.files[i][Y_]);
  if (i === undefined || S[i] === 'r') return '';
  const k = D.files[i], copyName = /\(\d+\)|\bcopy\b/i, twin = k[Y_] !== 'name' && !copyName.test(k[N_]) && G.get(g).some(j => j !== i && D.files[j][F_] === k[F_] && copyName.test(D.files[j][N_]));
  const why = {
    preferred: 'The app would keep the first one, because it is in a folder you chose to keep.',
    place: 'The app would keep the first one, because its folder is not a temporary one, such as "To sort" or "New folder".',
    linked: 'The app would keep the first one, because this file has more than one name on the disk.',
    folder: 'The app would keep the first one, because it is not in a folder that is only a copy of other folders.',
    album: 'The app would keep the first one, because it is in a folder with a real name, and not in a camera folder.',
    name: 'The app would keep the first one, because its name does not look like a copy, such as "photo (1)".',
    year: 'The app would keep the first one, because it is in the ' + yearOf(k[F_]) + ' folder, matching its earliest date.',
    first: 'The app would keep the first one, because this folder had it first, on ' + day(k[A_] || k[M_].slice(0, 10)) + '.',
    older: 'The app would keep the first one, because it is the oldest copy.',
    tidiest: 'Any copy would do. This is the tidiest place.',
  }[k[Y_]] || '';
  return twin && why ? why.replace(/\.$/, ', and because its name does not look like a copy.') : why;
}

// ---- Pictures: only those on or near the screen load, a few at a time, so clicks never wait behind them ----
const waiting = [], got = new Map();
let busy = 0;
function show(i, u, ok) { near.unobserve(i); if (!ok) return i.replaceWith(el('span', 'tile', i.dataset.t)); i.onload = i.onerror = null; if (!i.getAttribute('src')) i.src = u; i.classList.remove('load'); }
function settle(u, ok) { const l = got.get(u); got.set(u, ok ? 'ok' : 'bad'); l.forEach(i => show(i, u, ok)); busy--; pump(); }
function pump() {
  while (busy < 4 && waiting.length) {
    const i = waiting.pop(), u = i.dataset.u, g = got.get(u);
    if (!i.isConnected || i.getAttribute('src')) continue;
    if (Array.isArray(g)) { if (!g.includes(i)) g.push(i); continue; }
    if (g) { show(i, u, g === 'ok'); continue; }
    got.set(u, [i]); busy++;
    i.onload = () => settle(u, true); i.onerror = () => settle(u, false); i.src = u;
  }
}
const near = new IntersectionObserver(es => {
  es.reverse().forEach(e => { const k = waiting.indexOf(e.target); if (k >= 0) waiting.splice(k, 1); if (e.isIntersecting) waiting.push(e.target); });
  pump();
}, { scrollMargin: '400px' });
function thumb(f, n, plain) {
  const b = el('button', 'pic'), e = ext(n);
  b.type = 'button';
  if (plain || n.startsWith('._')) b.append(el('span', 'tile', plain ? 'IN THE CLOUD' : 'MAC FILE'));
  else {
    const i = el('img', 'load'); i.alt = '';
    i.dataset.u = fileUrl('/thumb', f, n) + '&s=480'; i.dataset.t = (e || 'file').toUpperCase();
    b.append(i);
    if (mode === 'sum' && got.get(i.dataset.u) === 'ok') show(i, i.dataset.u, true); else near.observe(i); // no second fade when this page is drawn again
  }
  if (VID.includes(e)) b.append(el('span', 'play', 'Video'));
  if (AUD.includes(e)) b.append(el('span', 'play', 'Audio'));
  b.setAttribute('aria-label', 'Compare ' + n);
  return b;
}

// ---- Rows and Gallery: one entry per item, all of its copies together ----
let type = '', items = [], at = 0, eye;
const made = new Map(), dirty = new Set();
function pickItems(all) {
  const s = $('step').value, q = $('q').value.trim().toLowerCase(), hide = $('hide').checked && !all, inFolders = mode === 'folders', by = inFolders ? 'space' : $('sort').value, out = [];
  for (const [g, ids] of G) {
    const first = D.files[ids[0]], k = kind(first[N_]);
    if (s === 'both' ? !across(ids) : s !== '' && !ids.some(i => D.step[D.files[i][F_]] == s)) continue;
    if (!inFolders && (type ? k !== type : k === 'mac')) continue;
    if (hide && settled(g)) continue;
    if (q && !ids.some(i => low[D.files[i][F_]].includes(q) || D.files[i][N_].toLowerCase().includes(q))) continue;
    const l = D.files[lead(g)];
    out.push([g, by === 'copies' ? ids.length : by === 'new' ? l[M_] : by === 'name' ? l[N_].toLowerCase() : first[B_] * (ids.length - 1)]);
  }
  const way = by === 'name' ? 1 : -1;
  return out.sort((a, b) => a[1] < b[1] ? -way : a[1] > b[1] ? way : 0).map(o => o[0]);
}
/** Copies are identical, so one preview picture serves the whole row and the drive is read once. */
function picture(g, open) {
  const f = D.files[lead(g)], p = thumb(f[F_], f[N_]);
  p.setAttribute('aria-label', 'Compare copies of ' + f[N_]);
  p.onclick = open;
  if (PLAY.includes(ext(f[N_]))) {
    let timer, v;
    const stop = () => { clearTimeout(timer); if (v) { v.onerror = null; v.removeAttribute('src'); v.load(); v.remove(); v = null; } };
    p.onpointerenter = () => { clearTimeout(timer); timer = setTimeout(() => { if (p.querySelector('video')) return; v = el('video'); v.muted = v.loop = v.playsInline = true; v.src = fileUrl('/file', f[F_], f[N_]); v.onerror = () => v && v.remove(); p.append(v); v.play().catch(() => { }); }, 450); };
    p.onpointerleave = stop;
    p.addEventListener('click', stop);
  }
  return p;
}
const compare = (g, play) => { const i = items.indexOf(g); i < 0 ? view([g], 0, play) : view(items, i, play); };
function act(changes) { decide(changes); refresh(); }

// Items whose copies are in exactly the same folders can share one decision.
const sigOf = g => { const a = (G.get(g) || []).map(i => D.files[i][F_]); return new Set(a).size === a.length ? a.sort((x, y) => x - y).join() : ''; };
function alike(g) {
  if (!sigs) { sigs = new Map(); for (const k of G.keys()) { const s = sigOf(k); if (s) { if (!sigs.has(s)) sigs.set(s, []); sigs.get(s).push(k); } } }
  return (sigs.get(sigOf(g)) || []).filter(k => k !== g && G.get(k).every(i => !S[i]));
}
function sameFor(g) {
  const want = new Map(G.get(g).map(i => [D.files[i][F_], S[i] || ''])), c = {};
  alike(g).forEach(k => G.get(k).forEach(i => { const v = want.get(D.files[i][F_]); if (v) c[i] = v; }));
  return c;
}

function row(g) {
  const ids = order(g), f = D.files[lead(g)], r = el('article', 'item'), h = el('div', 'ih'), m = el('div', 'meta'), st = el('div'), why = el('div', 'why'), c = el('div', 'copies');
  const ok = btn('', e => { act(openIn(G.get(g))); if (!e.detail) { let n = r.nextElementSibling; while (n && n.querySelector('.main') && n.querySelector('.main').matches('[hidden], .spent')) n = n.nextElementSibling; if (n && n.querySelector('.main')) n.querySelector('.main').focus(); } }, 'main'), same = btn('', () => { act(sameFor(g)); paint(); }), see = btn('See them', () => view(alike(g), 0), 'go');
  m.append(el('h3', '', f[N_]), st, why);
  h.append(m, same, see);
  if (moving(f[N_])) { const b = btn(PLAY_ALL, () => kind(f[N_]) === 'video' ? together(ids, tiles.map(x => x.p), b) : compare(g, true)); h.append(b); }
  h.append(labelled(btn('Compare', () => compare(g)), f[N_]), labelled(btn('Keep all copies', () => act(keepAll(g))), f[N_]), ok); ok.title = ONLY_MARKS;
  r.append(h, c); r.dataset.k = g;
  const tiles = ids.map(id => {
    const x = D.files[id], path = D.folders[x[F_]], t = el('div', 'copy'), p = picture(g, () => compare(g)), w = el('div', 'where'), a = path.split(SEP).filter(Boolean);
    // The text above can get shorter. Its height stays, so the button does not move away from the mouse.
    const d = removeMark(id, async () => { h.style.minHeight = h.offsetHeight + 'px'; await toggle(id); refresh(); });
    yearTag(p, [x[F_]]); placeTag(p, x[F_], id);
    w.append(el('b', '', a[a.length - 1]), el('span', '', a.slice(1, -1).slice(-2).join(JOIN)));
    if (x[N_] !== f[N_]) w.append(el('div', '', 'Named ' + x[N_]));
    if (x[A_]) w.append(el('div', 'why', 'Added ' + day(x[A_])));
    if (x[L_] > 1) { w.append(el('div', '', 'Has ' + x[L_] + ' names on the disk, so it stays')); }
    const see = btn('Explore this folder', () => explore(x[F_]), 'go');
    see.setAttribute('aria-label', 'Explore this folder: ' + short(path)); p.setAttribute('aria-label', 'Compare ' + x[N_] + ' in ' + short(path));
    w.append(see);
    w.title = path + SEP + x[N_];
    t.append(p, d, w); c.append(t);
    return { id, t, d, p };
  });
  let used = false;
  const paint = () => {
    const open = openCount(g), done = settled(g), more = done ? alike(g).length : 0;
    r.classList.toggle('fin', done); used = used || open > 0; ok.hidden = !used; ok.classList.toggle('spent', !open); if (open) { ok.textContent = goText(open); labelled(ok, f[N_]); } same.hidden = see.hidden = !more; same.textContent = 'Do the same for ' + num(more) + ' more in these folders';
    st.textContent = ids.length + ' copies, ' + size(f[B_]) + ' each' + (done ? '. ' : ': ') + status(g) + (T[g] ? '. Will be trimmed to ' + part(T[g]) : '');
    st.className = done ? 'done' : ''; why.textContent = whyText(g);
    tiles.forEach(({ id, t, d }) => { t.className = 'copy ' + stateOf(id); setMark(d, id); });
  };
  paint(); made.set(g, paint);
  return r;
}
function shot(g) {
  const f = D.files[lead(g)], n = G.get(g).length, s = el('div'), b = el('span', 'badge'), p = picture(g, () => compare(g)), c = el('div', 'cap'), t = el('div'), l = el('span'), ok = btn('', () => act(openIn(G.get(g))));
  p.append(b); yearTag(p, G.get(g).map(i => D.files[i][F_]));
  if (across(G.get(g))) p.append(el('span', 'place both', 'More than one drive'));
  t.append(el('b', '', f[N_]), l); t.title = f[N_]; ok.title = ONLY_MARKS; c.append(t, ok);
  if (moving(f[N_])) { c.classList.add('vc'); c.append(labelled(btn('Play all', () => compare(g, true)), f[N_])); }
  s.append(p, c); s.dataset.k = g;
  const paint = () => {
    const open = openCount(g), done = settled(g), rm = G.get(g).filter(i => S[i] === 'r').length;
    s.className = 'shot' + (done ? ' k' : '');
    b.textContent = done ? tally(g).replace('all', 'All') : n + ' copies';
    l.textContent = done && rm ? size(rm * f[B_]) + ' to remove' : size(f[B_]) + ' each'; if (T[g]) l.textContent += ', trim';
    ok.hidden = !open; ok.textContent = 'Remove ' + num(open); labelled(ok, f[N_]);
  };
  paint(); made.set(g, paint);
  return s;
}
const spots = new Map();
let shownMode = '';
/** Remembers the entry at the top of the screen, so coming back to a view goes to the same place. */
function remember() {
  const d = $('stream');
  if (!shownMode || !d.scrollTop) { if (shownMode) spots.delete(shownMode); return; }
  const top = d.getBoundingClientRect().top, first = [...d.querySelectorAll('[data-k]')].find(x => x.getBoundingClientRect().bottom > top + 1);
  if (first) spots.set(shownMode, { k: first.dataset.k, y: first.getBoundingClientRect().top - top });
}
function clearStream() { remember(); shownMode = ''; const d = $('stream'); if (eye) eye.disconnect(); d.textContent = ''; d.scrollTop = 0; made.clear(); dirty.clear(); items = []; return d; }
/** Adds entries while the person scrolls. */
function scroller(d, box, all, make, count) {
  const end = el('div', 'end');
  let n = 0;
  const spot = spots.get(mode), from = spot ? all.findIndex(x => String(x.f ?? x) === spot.k) : -1;
  shownMode = mode;
  d.append(box, end);
  const more = () => {
    const part = document.createDocumentFragment();
    all.slice(n, n + count).forEach(x => part.append(make(x)));
    box.append(part); n += count;
    if (n >= all.length) eye.disconnect(); else { eye.unobserve(end); eye.observe(end); }
  };
  eye = new IntersectionObserver(e => { if (e.some(x => x.isIntersecting)) more(); }, { root: d, rootMargin: '1400px' });
  more();
  if (from < 0 || from >= 900) return;
  while (n <= from) more();
  // Entries get their real height only once they are near the screen. Those around the place get it now, so it is right at once.
  for (const c of [...box.children].slice(Math.max(0, from - 12), from + 12)) c.style.contentVisibility = 'visible';
  d.scrollTop += box.children[from].getBoundingClientRect().top - d.getBoundingClientRect().top - spot.y;
}
function stream() {
  const d = clearStream(), rows = mode === 'rows';
  items = pickItems();
  if (!items.length) { d.append(el('p', 'empty', G.size ? $('hide').checked && !$('q').value.trim() ? 'Nothing is left to decide here. Untick "Hide finished" to see your choices.' : 'Nothing matches. Try another location, type or search word.' : 'Every file is there only once.')); return; }
  const mac = type || $('q').value ? 0 : [...G.values()].filter(ids => kind(D.files[ids[0]][N_]) === 'mac').length;
  const hidden = $('hide').checked ? pickItems(true).length - items.length : 0;
  d.append(el('p', 'count', plural(items.length, 'item') + (hidden ? ' left, ' + num(hidden) + ' finished ' + (hidden === 1 ? 'one is' : 'ones are') + ' hidden' : '') + (rows ? '. Each row is one item with all of its copies.' : '. Click a picture to compare its copies.') + (mac ? ' ' + num(mac) + ' more are under Mac files.' : '')));
  scroller(d, el('div', rows ? '' : 'wall'), items, rows ? row : shot, rows ? 15 : 60);
}

/** Shown while something loads for longer than a moment. */
function sniffing(text) { const p = el('div', 'empty wait'), s = el('div', 'sq dig on'); s.setAttribute('aria-hidden', 'true'); p.append(s, el('p', '', text)); return p; }

// ---- Folders ----
let cur = null, tab = 'dup', shownList = 150;
const list = () => keepFocus($('list'), () => null, drawList);
const copiesIn = x => { const n = x.ids.length; return x.extra === n ? plural(n, 'extra copy', 'extra copies') : !x.extra && x.ids.every(isBackup) ? plural(n, 'suggested backup') : plural(n, 'copy', 'copies') + (x.extra ? ', ' + num(x.extra) + ' suggested for removal' : ''); };
function drawList() {
  const s = $('step').value, q = $('q').value.trim().toLowerCase(), hide = $('hide').checked;
  const a = X.filter(x => (s === '' || (s === 'both' ? x.ids.some(i => across(group(i))) : D.step[x.f] == s)) && (!q || low[x.f].includes(q) || named(x.ids, q)) && (!hide || left(x) > 0 || x === cur)), L = $('list'), top = L.scrollTop;
  L.textContent = '';
  if (!a.length) L.append(el('p', 'path', 'Nothing matches these filters.'));
  a.slice(0, shownList).forEach(x => {
    const b = btn('', () => { cur = x; tab = 'dup'; list(); detail(); const d = $('detail'); if (d.getBoundingClientRect().top >= L.getBoundingClientRect().bottom) d.scrollIntoView(); }, 'fi'), l = left(x), o = { merge: ': merge', both: ': keep both folders' }[(F[x.f] || {}).outcome] || '';
    b.setAttribute('aria-current', cur === x); b.dataset.f = x.f;
    b.append(el('b', '', short(D.folders[x.f])), el('small', '', copiesIn(x) + ', ' + size(x.b)), el('small', l ? '' : 'done', l === x.ids.length ? 'Not reviewed' : l ? num(l) + ' left to decide' : 'Finished' + o));
    L.append(b);
  });
  if (a.length > shownList) L.append(btn('Show more folders', () => { shownList += 150; list(); }, 'fi'));
  L.scrollTop = top;
}
function plan(x, what, ids) {
  const ch = {}, inX = new Set(x.ids);
  ids.forEach(i => {
    const g = group(i);
    if (what === 'remove') {
      const k = keeperOf(i), out = g.filter(j => !inX.has(j));
      ch[i] = 'r';
      if (!out.some(j => near1(j, i) && S[j] !== 'r')) ch[(near1(k, i) && !inX.has(k) ? k : out.find(j => S[j] !== 'r')) ?? k] = 'k';
    }
    else if (what === 'both') { ch[i] = 'k'; ch[keeperOf(i)] = 'k'; }
    else if (what === 'swap') { const mine = g.filter(j => D.files[j][F_] === x.f), k = keeperOf(i); ch[mine[0]] = 'k'; g.forEach(j => { if (j !== mine[0] && D.files[j][L_] < 2 && (near1(j, mine[0]) ? D.files[j][R_] !== 2 || j === k : isBackup(i) && near1(j, k))) ch[j] = 'r'; }); }
    else { ch[i] = ''; if (S[i] === 'k' && x.ids.every(j => S[j])) g.forEach(j => { if (S[j]) ch[j] = ''; }); } // a decision to keep this folder also decided its copies elsewhere
  });
  return ch;
}
/** The same rule as in the app: a copy that was chosen to stay does not move along when its folder is merged, unless it is the last one. */
const staysInMerge = i => S[i] === 'k' && group(i).some(j => j !== i && near1(j, i) && S[j] !== 'r' && D.files[j][F_] !== D.files[i][F_] && (F[D.files[j][F_]] || {}).outcome !== 'merge');
/** Merged folders with at least one file that will move. */
function movingMerges() {
  const fs = Object.keys(F).filter(f => F[f].outcome === 'merge' && !held.emptied.has(low[f]));
  if (!fs.length) return [];
  const rest = new Map(fs.map(f => [+f, D.total[f] ?? Infinity]));
  D.files.forEach((x, i) => { if (rest.has(x[F_]) && !gone.has(i) && (S[i] === 'r' || staysInMerge(i))) rest.set(x[F_], rest.get(x[F_]) - 1); });
  return fs.filter(f => rest.get(+f) > 0);
}
/** The folder choice without its merge. */
const unmerged = f => (F[f].note ? { left: '', note: F[f].note } : null);
const targetOf = f => { const v = F[f]; return v && v.left && v.left.startsWith('move:') ? +v.left.slice(5) : null; };
/** Folders on the same drive that already hold the copies, the most first. */
const targets = x => [...x.keeps].filter(([f]) => f !== x.f && D.drive[f] === D.drive[x.f]).sort((a, c) => c[1] - a[1]).slice(0, 12);
function badTarget(from, to) {
  if (from === to) return 'That is the same folder.';
  if (D.drive[from] !== D.drive[to]) return 'Choose a folder on the same drive.';
  for (const seen = new Set(); to != null && !seen.has(to); to = targetOf(to)) { if (to === from) return 'That folder is already set to merge into this one. Clear one of the two first.'; seen.add(to); }
  return null;
}
function outcome(x, what, to) {
  const v = F[x.f] || {}, o = { left: v.outcome ? '' : v.left || '', note: v.note || '' };
  if (what === 'merge') { o.outcome = 'merge'; o.left = 'move:' + to; }
  else if (what === 'both') { o.outcome = 'both'; o.left = 'stay'; }
  else if (what === 'clear') o.left = '';
  return o.left || o.note ? o : null;
}
async function whole(what, to) {
  const x = cur;
  if (what === 'merge') {
    if (to === -2) to = await askFolder('Which folder should everything go into?');
    if (to == null) return detail();
    const bad = badTarget(x.f, to);
    if (bad) return msg(bad);
  }
  const how = what === 'merge' ? 'remove' : what, want = how === 'remove' ? 'r' : 'k', old = how === 'clear' ? [] : x.ids.filter(i => S[i] && S[i] !== want);
  let ids = x.ids;
  if (old.length) {
    const a = await ask(plural(old.length, 'file') + ' in this folder already ' + (old.length === 1 ? 'has' : 'have') + ' a different decision.', 'Change those too', 'Only undecided files');
    if (!a) return;
    if (a === 'rest') ids = x.ids.filter(i => !S[i]);
  }
  const c = plan(x, how, ids);
  if (how === 'swap') { const skip = await leaveKept(Object.keys(c).filter(i => c[i] === 'r').map(Number)); if (!skip) return; skip.forEach(i => delete c[i]); }
  const away = how === 'clear' ? Object.keys(c).filter(i => S[i] && !x.ids.includes(+i)).length : 0;
  decide(c, { [x.f]: outcome(x, what, to) });
  list(); detail();
  if (away) msg('Cleared, also ' + (away === 1 ? 'the choice for 1 copy' : 'the choices for ' + num(away) + ' copies') + ' in other folders. Undo brings them back.');
}
function folderSelect(x, label) {
  const s = el('select', 'wide');
  s.setAttribute('aria-label', label);
  const add = (v, t, title) => { const o = el('option', '', t); o.value = v; if (title) o.title = title; s.append(o); };
  const t = targets(x), now = targetOf(x.f);
  t.forEach(([f]) => add(f, short(D.folders[f]), D.folders[f]));
  if (now != null && !t.some(([f]) => f === now)) add(now, short(D.folders[now]), D.folders[now]);
  add(-2, 'Another folder...');
  if (now != null) s.value = now;
  return s;
}
let seen = {}; // how many cards of this folder are shown, so a redraw looks the same
/** Shows the folder again, at the same place on the page. */
function detail() {
  const d = $('detail'), y = cur && seen.f === cur.f ? d.scrollTop : 0;
  if (cur && (seen.f !== cur.f || seen.tab !== tab)) seen = { f: cur.f, tab, n: 0, more: seen.f === cur.f && seen.more };
  keepFocus(d, () => d.querySelector('h2'), drawDetail);
  d.scrollTop = y;
}
function drawDetail() {
  const d = $('detail');
  d.textContent = '';
  if (!cur) {
    d.append(el('h2', '', 'Choose a folder to start'), el('p', '', 'Each folder on the left contains files that are also kept somewhere else. You can decide a whole folder at once, or file by file.'), el('p', '', 'Your choices are saved as you go.'));
    return;
  }
  const x = cur, p = D.folders[x.f], b = el('div', 'box'), u = el('ul'), r = el('div', 'row'), v = F[x.f] || {}, n = x.ids.length, all = D.total[x.f] ?? n, pure = x.extra === n;
  d.append(el('h2', '', short(p)), placeTag(yearTag(el('div', 'xy'), [x.f]), x.f), el('div', 'path', p));
  b.append(el('p', '', !pure ? (all > n ? num(n) + ' of the ' + num(all) + ' files here' : n === 1 ? 'The only file here' : 'All ' + num(n) + ' files here') + (n === 1 ? ' also exists' : ' also exist') + ' somewhere else. ' + (x.extra ? 'The app suggests removing ' + num(x.extra) + ' of them.' : x.ids.every(isBackup) ? n === 1 ? 'It is a suggested backup of a file on another drive.' : 'They are suggested backups of files on another drive.' : 'The app does not suggest removing ' + (n === 1 ? 'it.' : 'them.')) : (all > n ? num(n) + ' of the ' + num(all) + ' files here ' + (n === 1 ? 'is an extra copy' : 'are extra copies') + '. The rest stays.' : n === 1 ? 'The only file here is an extra copy.' : 'All ' + num(n) + ' files here are extra copies.')));
  const keeps = [...x.keeps].sort((a, c) => c[1] - a[1]), own = keeps.length === 1 && keeps[0][0] === x.f, now = new Map();
  x.ids.forEach(i => { const k = staysFor(i); if (k !== undefined) { const o = D.files[k][F_]; now.set(o, (now.get(o) || 0) + 1); } });
  const stay = [...now].sort((a, c) => c[1] - a[1]), alone = n - stay.reduce((s, y) => s + y[1], 0);
  b.firstChild.append(stay.length ? (n - alone === 1 ? ' The copy to keep is in:' : ' The copies to keep are in:') : '');
  if (alone) b.append(el('p', '', (alone === 1 ? 'One stays here' : num(alone) + ' stay here') + ', because the copies elsewhere are marked for removal.'));
  stay.slice(0, 6).forEach(([f, c]) => { const l = el('li', '', (f === x.f ? 'this same folder' : D.folders[f]) + ' (' + num(c) + ') '); if (f !== x.f) l.append(labelled(btn('Explore', () => explore(f)), short(D.folders[f]))); u.append(l); });
  if (stay.length > 6) u.append(el('li', '', 'and ' + plural(stay.length - 6, 'more folder')));
  if (stay.length) b.append(u);
  const other = Object.values(plan(x, 'swap', x.ids)).filter(v => v === 'r').length;
  const s = folderSelect(x, 'Folder to merge into'), chosen = v.outcome || (x.ids.every(i => S[i] === 'r') ? 'remove' : x.ids.every(i => S[i] === 'k') ? 'keep' : ''), ways = el('div', 'ways');
  const way = (what, title, text, extra, run) => { const w = el('div', 'way'), q = btn(title, run, !chosen && pure && what === 'remove' ? 'main' : ''); q.setAttribute('aria-pressed', chosen === what); if (chosen === what) w.classList.add('on'); w.append(q); if (extra) w.append(extra); w.append(el('p', 'path', text)); ways.append(w); };
  way('remove', n === 1 ? 'Mark the ' + (pure ? 'extra ' : '') + 'copy for removal' : 'Mark the ' + num(n) + (pure ? ' extra' : '') + ' copies for removal', 'Everything else stays in this folder.', null, () => whole('remove'));
  if (!own) way('merge', 'Merge into', (pure ? 'The extra copies' : 'These copies') + ' are marked for removal. The files that are left move into that folder, and this one is removed once it is empty. Copies you chose to leave stay.', s, () => whole('merge', +s.value));
  way('both', own ? 'Keep them all' : 'Keep both folders', 'Nothing in this folder changes.', null, () => whole('both'));
  if (left(x) === 0) { const next = X.find(y => y !== x && left(y) > 0 && ($('step').value === '' || D.step[y.f] == $('step').value)); r.append(el('span', 'tag k', 'This folder is finished')); if (next) r.append(btn('Next folder', () => { cur = next; tab = 'dup'; list(); detail(); $('detail').scrollTop = 0; }, 'main')); }
  const rest = el('details'), rr = el('div', 'row'), keepsMost = keeps[0] ? short(D.folders[keeps[0][0]]) : '';
  rest.append(el('summary', '', 'More choices'), rr); rest.open = !!seen.more; rest.ontoggle = () => { if (rest.isConnected) seen.more = rest.open; };
  if (!own && other) rr.append(btn('Keep the copies here, mark the other ' + (other === 1 ? 'one' : num(other)) + (keepsMost ? ' in ' + keepsMost + (keeps.length > 1 ? ' and elsewhere' : '') : '') + ' for removal', () => whole('swap')));
  rr.append(btn('Clear choices', () => whole('clear')), btn('Explore folder', () => explore(x.f)), btn('Open in ' + FINDER, () => openLocal(x.f, '', 'folder')));
  b.append(ways); if (r.childNodes.length) b.append(r); b.append(rest); d.append(b);
  const t = el('div', 'tabs'), t1 = btn((pure ? 'Extra copies (' : 'Copies (') + num(n) + ')', () => { tab = 'dup'; detail(); }), t2 = btn('No exact copy' + (x.only ? ' (' + num(x.only.length) + ')' : ''), () => { tab = 'only'; detail(); });
  t1.setAttribute('aria-pressed', tab === 'dup'); t2.setAttribute('aria-pressed', tab === 'only');
  t.append(t1, t2); d.append(t);
  if (tab === 'dup') cards(d, x.ids, id => card(x, id), seen.n, n => seen.n = n); else only(d, x);
}
/** Cards in a grid with a "Show more" button. Tells how many are shown, so a redraw can show the same number. */
function cards(parent, all, make, first, shown) {
  const g = el('div', 'grid');
  let n = 0;
  const more = btn('Show more', () => add(60)), add = k => { all.slice(n, n + k).forEach(v => g.append(make(v))); n += k; more.hidden = n >= all.length; if (shown) shown(n); };
  parent.append(g, more); add(Math.max(60, first || 0));
}
/** Said by every Remove button, so nobody thinks that a click deletes something. */
const ONLY_MARKS = 'Only marks this copy. It moves to a holding folder in step 3, and nothing is deleted until you say so.';
/** r: will be removed, k: chosen to stay, s1: the app suggests to remove it, s0: nothing to do. */
const stateOf = id => S[id] || (openIn(group(id))[id] === 'r' ? 's1' : 's0');
let clickedAt = '';
/** The small button on the picture of a copy. It says what a click does, or that the copy is marked. */
function removeMark(id, run) {
  const at = e => Math.round(e.clientX) + ',' + Math.round(e.clientY), w = el('span', 'words');
  const b = btn('', async e => {
    const box = b.closest('#stream, #detail'), y = b.getBoundingClientRect().top;
    clickedAt = at(e); await run();
    // Lines that came or went above the button must not move it away from the mouse.
    if (box && b.isConnected) box.scrollTop += b.getBoundingClientRect().top - y;
  });
  w.append(el('span'), el('span')); b.append(el('i'), w);
  // On a marked copy the words change when the mouse comes to it, and not right after the click that marked it.
  b.onpointerenter = e => { if (at(e) !== clickedAt) b.classList.add('over'); };
  b.onpointerleave = () => b.classList.remove('over');
  setMark(b, id);
  return b;
}
function setMark(b, id) {
  const s = stateOf(id), on = s === 'r', fixed = D.files[id][L_] > 1, [now, over] = b.lastChild.children;
  b.className = 'mark ' + s; b.disabled = fixed;
  now.textContent = fixed ? 'Always stays' : on ? 'Will be removed' : s === 's1' ? 'Remove, suggested' : 'Remove';
  over.textContent = on ? 'Don\'t remove' : '';
  b.setAttribute('aria-label', (on ? 'Will be removed. Select to not remove it' : now.textContent) + ': ' + D.files[id][N_] + ' in ' + short(D.folders[D.files[id][F_]])); b.dataset.f = 'm' + id;
  b.title = fixed ? 'This file has more than one name on the disk, so removing one of them frees no space.' : on ? '' : ONLY_MARKS;
  const l = b.parentElement && b.parentElement.querySelector('.bk');
  if (l) l.hidden = !backupNow(id);
}
function card(x, id) {
  const f = D.files[id], k = D.files[staysFor(id) ?? keeperOf(id)], c = el('div', 'card'), pic = placeTag(yearTag(thumb(f[F_], f[N_]), [f[F_]]), f[F_], id), t = el('div', 't'), at = x.ids.indexOf(id), all = () => x.ids.map(i => D.files[i][G_]);
  pic.onclick = () => view(all(), at);
  t.append(el('div', '', f[N_] + ' (' + size(f[B_]) + ')'), el('div', 'path', 'Other copy: ' + onDrive(k[F_], x.f) + short(D.folders[k[F_]]) + JOIN + k[N_]));
  if (moving(f[N_])) t.append(btn('Play all copies', () => view(all(), at, true), 'go'));
  const mark = removeMark(id, async () => { await toggle(id, true); paint(); list(); }), paint = () => { c.className = 'card ' + stateOf(id); setMark(mark, id); };
  c.append(pic, mark, t); paint();
  return c;
}
async function only(d, x) {
  const w = el('div');
  d.append(w); w.append(sniffing('Looking in the folder...'));
  let j;
  try { j = await get('/api/folder?i=' + x.f); } catch (e) { w.textContent = 'The folder could not be read. Check that the drive is plugged in.'; return; }
  const has = new Set(D.files.filter((f, i) => f[F_] === x.f && !gone.has(i) && G.has(f[G_])).map(f => f[N_]));
  x.only = j.files.filter(f => !has.has(f[0]));
  if (cur !== x || tab !== 'only') return;
  w.textContent = '';
  w.append(el('p', '', x.only.length ? x.only.length === 1 ? 'This 1 file has no exact copy that was found, so it is never removed.' : 'These ' + num(x.only.length) + ' files have no exact copy that was found, so they are never removed.' : 'Every file here has an exact copy.' + (j.subfolders ? '' : ' The folder will be empty once the extra copies are removed.')));
  if (j.subfolders) w.append(el('p', '', 'This folder also contains ' + plural(j.subfolders, 'subfolder') + ', reviewed separately.'));
  if (!x.only.length) return;
  const b = el('div', 'box'), s = el('select', 'wide'), v = F[x.f] || {}, n = el('textarea'), t = targets(x), now = targetOf(x.f);
  b.append(el('p', '', 'What should happen to the files that are left?'));
  const add = (value, text) => { const o = el('option', '', text); o.value = value; s.append(o); };
  add('', 'Decide later'); add('stay', 'Leave them in this folder');
  t.forEach(([f]) => add('move:' + f, 'Move them to ' + D.folders[f]));
  if (now != null && !t.some(([f]) => f === now)) add('move:' + now, 'Move them to ' + D.folders[now]);
  add('other', 'Move them to another folder...'); add('sort', 'I will sort them myself later');
  s.value = v.left || ''; s.setAttribute('aria-label', 'What should happen to the files that are left');
  n.rows = 2; n.placeholder = 'Notes, such as a better folder name'; n.setAttribute('aria-label', 'Notes'); n.value = v.note || '';
  const keep = async () => {
    let choice = s.value;
    if (choice === 'other') { const to = await askFolder('Which folder should these files go into?'); if (to == null) { s.value = v.left || ''; return; } choice = 'move:' + to; }
    if (choice.startsWith('move:')) { const bad = badTarget(x.f, +choice.slice(5)); if (bad) { s.value = v.left || ''; return msg(bad); } }
    const o = choice || n.value ? { left: choice, note: n.value } : null;
    if (o && v.outcome && choice === v.left) o.outcome = v.outcome;
    decide({}, { [x.f]: o }); list(); detail();
  };
  s.onchange = n.onchange = keep;
  b.append(s, n); w.append(b);
  cards(w, x.only, f => {
    const c = el('div', 'card'), pic = thumb(x.f, f[0], f[3]), t = el('div', 't');
    pic.setAttribute('aria-label', 'Open ' + f[0]);
    if (f[3]) pic.disabled = true; else pic.onclick = () => solo(x.f, f);
    t.append(el('div', '', f[0] + ' (' + size(f[1]) + ')'), el('div', 'path', cap(changed(f[2]))));
    if (!f[1]) t.append(el('span', 'tag', 'Empty file')); else if (HELP.includes(ext(f[0]))) t.append(el('span', 'tag', 'Helper file'));
    c.append(pic, t);
    return c;
  });
}

// ---- Playing videos and music ----
const PLAY_ALL = 'Play all together', NO_PLAY = 'This video does not play here. Use "' + PLAY_IN + '".';
/** Plays the file itself, or a short preview made by the system when a page can't open it. */
function loadVideo(v, f, n, failed) {
  let clip = CLIP.includes(ext(n));
  v.src = fileUrl(clip ? '/clip' : '/file', f, n);
  v.onerror = () => {
    if (!clip) { clip = true; v.src = fileUrl('/clip', f, n); return; }
    v.onerror = null; v.dispatchEvent(new Event('dead'));
    if (failed) failed();
  };
}
const ready = m => m.readyState >= 3 && !m.seeking ? null : new Promise(r => {
  const timer = setTimeout(done, (m.currentSrc || m.src).includes('/clip') ? 125000 : 15000);
  function done() { clearTimeout(timer); r(); }
  m.addEventListener('canplay', done, { once: true }); m.addEventListener(m.tagName === 'VIDEO' ? 'dead' : 'error', done, { once: true });
  m.preload = 'auto';
});
/** Keeps a copy in step with the first one. A small gap closes by playing slightly faster or slower, a large one with a jump. */
function follow(o, first) {
  if (o.seeking || o.ended) return;
  const ahead = o.currentTime - first.currentTime, far = Math.abs(ahead) > .4;
  if (far) o.currentTime = first.currentTime;
  const rate = first.playbackRate * (far || Math.abs(ahead) < .04 ? 1 : 1 - ahead);
  if (Math.abs(o.playbackRate - rate) > .01) o.playbackRate = rate;
}
// Play all copies of one row right where they are shown. The first copy has the sound.
let live = null;
function hush() {
  if (!live) return;
  const l = live; live = null;
  l.vs.forEach(v => { v.onerror = v.ontimeupdate = v.onended = null; v.pause(); v.removeAttribute('src'); v.load(); v.remove(); });
  l.b.textContent = PLAY_ALL;
}
async function together(ids, pictures, b) {
  if (live && live.b === b) return hush();
  hush();
  const vs = pictures.map((p, i) => { const f = D.files[ids[i]], v = el('video'); v.muted = i > 0; v.playsInline = true; v.preload = 'auto'; loadVideo(v, f[F_], f[N_]); p.append(v); return v; });
  const me = live = { vs, b }, first = vs[0];
  b.textContent = 'Getting ready...';
  await Promise.all(vs.map(ready));
  if (live !== me) return;
  if (vs.some(v => v.readyState < 2)) { hush(); return msg(NO_PLAY); }
  first.ontimeupdate = () => vs.forEach(o => { if (o !== first) follow(o, first); });
  first.onended = hush; b.textContent = 'Stop';
  const r = await Promise.allSettled(vs.map(v => v.play()));
  if (live === me && r.some(x => x.status === 'rejected')) { hush(); msg('The copies could not start. Click Compare to play them.'); }
}

// ---- Compare ----
let vl = [], vi = 0;
function media(f, n) {
  const e = ext(n), b = el('div', 'media');
  const fallback = why => { b.textContent = ''; const i = el('img'); i.alt = ''; i.src = fileUrl('/thumb', f, n) + '&s=1200'; i.onerror = () => i.replaceWith(el('span', 'tile', (e || 'file').toUpperCase())); b.append(i); if (why) msg(why); };
  if (IMG.includes(e)) { const i = el('img'); i.alt = n; i.src = fileUrl('/file', f, n); i.onerror = () => fallback(); b.append(i); }
  else if (VID.includes(e)) {
    const v = el('video'), note = el('span', 'clip', 'Getting this video ready...');
    v.controls = true; v.preload = 'metadata'; v.poster = fileUrl('/thumb', f, n) + '&s=1200';
    if (CLIP.includes(e)) b.append(note);
    v.addEventListener('loadedmetadata', () => { if (v.currentSrc.includes('/clip')) b.append(note); note.textContent = v.duration > 119 ? 'Preview: first 2 minutes' : ''; note.hidden = !note.textContent; });
    loadVideo(v, f, n, () => fallback(NO_PLAY)); b.prepend(v);
  }
  else if (AUD.includes(e)) { const a = el('audio'); a.controls = true; a.preload = 'metadata'; a.src = fileUrl('/file', f, n); b.append(a); }
  else if (e === 'pdf') { const i = el('iframe'); i.title = n; i.src = fileUrl('/file', f, n); b.append(i); }
  else fallback();
  return b;
}
function info(f, n, bytes, modified, id) {
  const i = el('div', 'info'), r = el('div', 'row'), e = ext(n);
  i.append(el('b', '', n), placeTag(yearTag(el('div', 'xy'), [f]), f, id), el('div', 'path', D.folders[f]), el('div', 'path', size(bytes) + ', ' + changed(modified)));
  r.append(btn(VID.includes(e) || AUD.includes(e) ? PLAY_IN : OPEN_IN, () => openLocal(f, n, 'open')), btn('Show in ' + FINDER, () => openLocal(f, n, 'show')), btn('Explore folder', () => explore(f)));
  r.childNodes.forEach(b => labelled(b, n + ' in ' + short(D.folders[f])));
  i.append(r);
  return i;
}
function view(l, i, play) { hush(); vl = l; vi = i; $('view').dataset.solo = ''; const fresh = !$('view').open; if (fresh) $('view').showModal(); draw(); if (fresh) focusOn($('pos')); if (play) playAll(false); }
function solo(f, x) {
  delete $('view').dataset.trim; $('cut').hidden = true;
  vl = []; $('view').dataset.solo = '1';
  if (!$('view').open) $('view').showModal();
  const p = el('div', 'pane');
  p.append(media(f, x[0]), info(f, x[0], x[1], x[2]));
  $('panes').textContent = ''; $('panes').append(p); $('pos').textContent = 'No other copy to compare with';
  wire();
  document.querySelector('.vf').hidden = $('prev').hidden = $('next').hidden = true;
}
function draw(decisionsOnly) {
  if (!decisionsOnly) delete $('view').dataset.trim;
  document.querySelector('.vf').hidden = $('prev').hidden = $('next').hidden = false;
  const ids = order(vl[vi]);
  $('pos').textContent = num(vi + 1) + ' of ' + num(vl.length) + '. ' + ids.length + ' copies: ' + status(vl[vi]).replace('Done: ', '');
  $('whyt').textContent = 'These are exact copies. ' + whyText(vl[vi]);
  const video = D.files[ids[0]]; $('cut').hidden = !CUT.includes(ext(video[N_])); $('cut').textContent = T[vl[vi]] ? 'Trimmed to ' + part(T[vl[vi]]) : 'Trim video';
  $('prev').disabled = vi === 0; $('next').disabled = vi >= vl.length - 1;
  const open = openCount(vl[vi]);
  $('acc').firstChild.data = open ? goText(open) + ', next ' : settled(vl[vi]) ? 'Done, next ' : 'Decide later, next ';
  if (!decisionsOnly) { $('panes').textContent = ''; document.querySelector('.vf').style.minHeight = ''; }
  ids.forEach((id, n) => {
    const f = D.files[id], p = decisionsOnly ? $('panes').children[n] : el('div');
    p.className = 'pane ' + stateOf(id);
    if (decisionsOnly) return setMark(p.querySelector('.mark'), id);
    p.append(media(f[F_], f[N_]), removeMark(id, async () => { const b = document.querySelector('.vf'); b.style.minHeight = b.offsetHeight + 'px'; await toggle(id); draw(true); }), info(f[F_], f[N_], f[B_], f[M_], id)); $('panes').append(p);
  });
  if (!decisionsOnly) wire();
}
const step = n => { if (!vl.length) return; if (vi + n >= 0 && vi + n < vl.length) { vi += n; draw(); paintPeek(); } else { draw(true); if (n > 0) msg('That was the last one.'); } };
$('prev').onclick = () => step(-1);
$('next').onclick = () => step(1);
$('close').onclick = () => $('view').close();
$('view').onclose = () => { if (peeked && peeked.x == null) endPeek(); $('panes').textContent = ''; document.body.append($('msg')); if (D && (mode !== 'sum' || dirty.size)) refresh(); };
$('acc').onclick = () => { const c = openIn(G.get(vl[vi])); if (Object.keys(c).length) decide(c); step(1); };
$('all').onclick = () => { decide(keepAll(vl[vi])); step(1); };
$('cut').onclick = () => trimmer(vl[vi]);
addEventListener('keydown', e => {
  if (!$('view').open || $('ask').open || $('hist').matches(':popover-open') || !vl.length || $('view').dataset.trim || e.ctrlKey || e.altKey || e.metaKey || /VIDEO|AUDIO|INPUT|TEXTAREA|SELECT/.test(e.target.tagName)) return;
  const k = e.key.toLowerCase();
  if (k === 'arrowright') step(1); else if (k === 'arrowleft') step(-1); else if (!e.repeat && k === 'a') $('acc').click(); else if (!e.repeat && k === 'k') $('all').click();
});
$('single').onclick = () => { const s = pickItems().filter(g => !settled(g)); if (!s.length) return msg('Nothing left to decide here.'); view(s, 0); };

// Play every copy together. The first copy has the sound; pausing or skipping one does the same to the rest.
let sync = null;
const players = () => [...$('panes').querySelectorAll('video,audio')];
function syncUI() {
  const p = players(), two = p.length > 1;
  $('pall').hidden = !two; $('rall').hidden = !two || !sync; $('pall').disabled = false;
  $('pall').textContent = sync && p.some(m => !m.paused) ? 'Pause all' : PLAY_ALL;
}
async function playAll(fromStart) {
  let p = players();
  if (p.length < 2) { if (vl.length) msg(NO_PLAY); return; }
  if (!fromStart && sync && p.some(m => !m.paused)) { p.forEach(m => m.pause()); return; }
  const start = fromStart || p[0].ended ? 0 : p[0].currentTime, mine = p;
  sync = null;
  p.forEach((m, i) => { m.pause(); m.muted = i > 0; if (Math.abs(m.currentTime - start) > .05) m.currentTime = start; });
  $('pall').disabled = true; $('pall').textContent = 'Getting ready...';
  await Promise.all(p.map(ready));
  if (!mine.some(m => m.isConnected)) return;
  p = players();
  if (p.length < 2) { syncUI(); return; }
  sync = p;
  const r = await Promise.allSettled(p.map(m => m.play()));
  if (sync === p && r.some(x => x.status === 'rejected')) msg('One of the copies could not start. Press play on it directly.');
  syncUI();
}
function wire() {
  sync = null;
  players().forEach(m => {
    const others = () => sync && sync.includes(m) ? sync.filter(o => o !== m && o.isConnected) : [];
    m.addEventListener('play', () => { others().forEach(o => { if (o.paused) o.play().catch(() => { }); }); syncUI(); });
    m.addEventListener('pause', () => { if (!m.ended) others().forEach(o => { if (!o.paused) o.pause(); }); syncUI(); });
    m.addEventListener('ended', syncUI);
    m.addEventListener('seeking', () => others().forEach(o => { if (Math.abs(o.currentTime - m.currentTime) > .3) o.currentTime = m.currentTime; }));
    m.addEventListener('timeupdate', () => { if (sync && sync[0] === m && !m.seeking && !m.paused) others().forEach(o => follow(o, m)); });
    m.addEventListener(m.tagName === 'VIDEO' ? 'dead' : 'error', () => setTimeout(syncUI, 0));
  });
  syncUI();
}
$('pall').onclick = () => playAll(false);
$('rall').onclick = () => playAll(true);

// ---- Trim: keep one part of a video, in the same quality ----
const CUT = ['mp4', 'mov', 'm4v'];
const clockAt = s => { const t = Math.round(s * 10), m = Math.floor(t / 600), h = Math.floor(m / 60); return (h ? h + ':' + String(m % 60).padStart(2, '0') : m) + ':' + String(Math.floor(t / 10) % 60).padStart(2, '0') + '.' + t % 10; };
const part = t => clockAt(t.start) + ' - ' + clockAt(t.end);
async function trimmer(g) {
  const f = D.files[order(g)[0]], url = '/api/trim?f=' + f[F_] + '&n=' + encodeURIComponent(f[N_]), s = await attempt(get(url));
  if (!s || vl[vi] !== g || !$('view').open) return;
  if (s.why) return msg(s.why);
  const had = T[g], box = el('div', 'trim'), b = el('div', 'media'), v = el('video'), bar = el('div', 'cutbar'), kept = el('div', 'cutkeep'), now = el('div', 'cutnow'), text = el('p', 'lead'), row = el('div', 'row'), out = el('div', 'row');
  let start = had ? had.start : 0, real = start, end = had ? Math.min(had.end, s.length) : s.length, timer, token = 0, only = false;
  const slide = (name, value) => { const i = el('input'); i.type = 'range'; i.min = 0; i.max = s.length; i.step = .1; i.value = value; i.setAttribute('aria-label', name); return i; };
  const a = slide('Start of the part to keep', start), z = slide('End of the part to keep', end);
  const use = btn('Use this trim', () => { decide({}, {}, false, { [g]: { start: real, end } }); draw(); msg('Saved. The video is trimmed when you clean up, and the full one waits in the holding folder.'); }, 'main');
  const whole = () => start < .05 && end > s.length - .05;
  const paint = () => {
    kept.style.left = start / s.length * 100 + '%'; kept.style.right = 100 - end / s.length * 100 + '%';
    a.setAttribute('aria-valuetext', clockAt(start)); z.setAttribute('aria-valuetext', clockAt(end));
    use.disabled = true; clearTimeout(timer);
    if (whole()) { text.textContent = 'Drag the two handles, or play the video and press "Start here" and "End here".'; return; }
    text.textContent = 'Keep ' + clockAt(start) + ' to ' + clockAt(end) + ' of ' + clockAt(s.length) + '.';
    const me = ++token;
    timer = setTimeout(async () => {
      const l = await attempt(get(url + '&start=' + start + '&end=' + end));
      if (!l || me !== token) return;
      if (l.why) { text.textContent = l.why; return; }
      text.textContent = 'Keeps ' + clockAt(l.start) + ' to ' + clockAt(l.end) + ' of ' + clockAt(s.length) + '. From ' + size(s.size) + ' to ' + size(l.size) + '.' + (start - l.start > .15 ? ' It starts ' + (start - l.start).toFixed(1) + ' seconds earlier than you chose, because the quality only stays the same from there.' : '');
      real = Math.max(0, Math.round(l.start * 1000 + 1) / 1000); // where it really starts, so every screen shows the same time
      use.disabled = false;
    }, 200);
  };
  const set = (x, y, at) => { start = Math.max(0, Math.min(x, s.length - .5)); end = Math.min(s.length, Math.max(y, start + .5)); a.value = start; z.value = end; if (at != null) { only = false; v.pause(); v.currentTime = at; } paint(); };
  a.oninput = () => set(Math.min(+a.value, end - .5), end, Math.min(+a.value, end - .5));
  z.oninput = () => set(start, Math.max(+z.value, start + .5), Math.max(+z.value, start + .5));
  v.controls = true; v.preload = 'auto'; v.src = fileUrl('/file', f[F_], f[N_]);
  v.onerror = () => { if ($('view').dataset.trim && box.isConnected) { draw(); msg('This video can\'t be played here in full, so it can\'t be trimmed here either.'); } };
  v.ontimeupdate = () => { now.style.left = Math.min(100, v.currentTime / s.length * 100) + '%'; if (only && v.currentTime >= end) { only = false; v.pause(); } };
  bar.append(kept, now, a, z); b.append(v);
  row.append(btn('Start here', () => set(v.currentTime, Math.max(end, v.currentTime + .5))), btn('End here', () => set(Math.min(start, v.currentTime - .5), v.currentTime)), btn('Play the part to keep', () => { v.currentTime = start; only = true; v.play().catch(() => { }); }));
  if (had) out.append(btn('Keep the full video', () => { decide({}, {}, false, { [g]: null }); draw(); msg('The video keeps its full length.'); }));
  out.prepend(use); out.append(btn('Cancel', () => draw()), el('span', 'path', 'Picture and sound stay exactly as they are. Every copy you keep gets the same trim, and nothing changes until you clean up.'));
  box.append(b, bar, row, text, out);
  hush(); sync = null;
  $('view').dataset.trim = '1';
  document.querySelector('.vf').hidden = $('prev').hidden = $('next').hidden = $('pall').hidden = $('rall').hidden = true;
  $('pos').textContent = 'Trim ' + f[N_];
  $('panes').textContent = ''; $('panes').append(box);
  paint(); a.focus();
}

// ---- Explore one folder: what is safe to remove, and what exists only here ----
let xf = null, xj = null, xs = '', xn = 0, xtok = 0;
const idAt = (f, n) => {
  if (!byName) { byName = new Map(); D.files.forEach((x, i) => { if (!gone.has(i)) byName.set(x[F_] + '|' + x[N_].toLowerCase(), i); }); }
  return byName.get(f + '|' + n.toLowerCase());
};
async function explore(f) {
  hush();
  if ($('view').open) $('view').close();
  const mine = ++xtok, b = $('xb');
  xf = f; xj = null; xs = ''; xn = 0;
  b.textContent = ''; b.append(sniffing('Looking in the folder...'));
  $('xt').textContent = short(D.folders[f]);
  if (!$('xp').open) $('xp').showModal();
  focusOn($('xt'));
  try {
    const j = await get('/api/tree?i=' + f);
    if (mine !== xtok) return;
    for (const k in j.dirs) learnFolder(+k, j.dirs[k]);
    xj = j; xdraw();
  } catch (e) { if (mine === xtok) { b.textContent = ''; b.append(el('p', 'empty', 'The folder could not be read. Check that the drive is plugged in.')); } }
}
function sortOut() {
  const tree = new Set(Object.keys(xj.dirs).map(Number)), o = { dup: [], only: [], help: [], junk: 0 };
  xj.files.forEach(([f, n, b, m, cloud]) => {
    const id = idAt(f, n), e = { f, n, b, m, cloud, id, to: null, note: 'No other copy found' };
    if (LEFTOVER.includes(n.toLowerCase())) { o.junk++; return; }
    if (id === undefined || D.files[id][B_] !== b || !G.has(D.files[id][G_])) { delete e.id; (HELP.includes(ext(n)) || n.startsWith('._') || !b ? o.help : o.only).push(e); return; }
    const out = group(id).filter(j => !tree.has(D.files[j][F_])), ok = out.filter(j => S[j] !== 'r').sort((a, c) => near1(c, id) - near1(a, id) || D.files[a][R_] - D.files[c][R_]);
    if (ok.length) { e.to = ok[0]; e.far = !near1(ok[0], id); o.dup.push(e); }
    else { e.note = out.length ? 'The other copy is marked for removal' : 'Its copies are all inside this folder'; o.only.push(e); }
  });
  return o;
}
function xdraw() { if (xj) keepFocus($('xb'), () => $('xt'), xdrawNow); }
function xdrawNow() {
  const b = $('xb'), top = b.scrollTop, o = sortOut(), d = o.dup, sum = a => a.reduce((s, e) => s + e.b, 0), n = d.length + o.only.length, h = el('div', 'box');
  const all = d.length && d.every(e => S[e.id] === 'r'), stay = d.filter(e => D.files[e.id][R_] !== EXTRA).length, complete = !o.only.length && !xj.unread && !xj.more, whole = complete && !o.help.length;
  const far = d.filter(e => e.far).length, elsewhere = far && far === d.length ? ' on another drive.' : ' in another folder.';
  b.textContent = '';
  h.append(placeTag(yearTag(el('div', 'xy'), [xf]), xf), el('div', 'path', D.folders[xf]));
  h.append(el('p', 'xbig ' + (complete && d.length ? 'ok' : o.only.length ? 'no' : ''), !n ? 'There are no photos, videos or documents here.' : complete ? (n === 1 ? 'The 1 file here also exists' : 'All ' + num(n) + ' files here also exist') + elsewhere : !d.length ? 'Nothing here has a copy in another folder. Keep this one.' : num(d.length) + ' of ' + num(n) + ' files also exist' + elsewhere + ' ' + (o.only.length === 1 ? '1 does not.' : num(o.only.length) + ' do not.')));
  const where = new Map();
  d.forEach(e => { const k = D.files[e.to][F_]; where.set(k, (where.get(k) || 0) + 1); });
  const places = [...where].sort((a, c) => c[1] - a[1]);
  if (places.length) h.append(placesRow('The other copies are in', places, 5));
  const to = (F[xf] || {}).outcome === 'merge' ? targetOf(xf) : null, r = el('div', 'row');
  const pick = async () => { const skip = await leaveKept(d.map(e => e.id)), c = {}; if (!skip) return null; const go = d.filter(e => !skip.has(e.id)); go.forEach(e => c[e.id] = 'r'); go.forEach(e => { if (!S[e.to]) c[e.to] = 'k'; }); return c; };
  const clear = () => btn('Clear these choices', () => { const c = {}; d.forEach(e => c[e.id] = ''); decide(c, to != null ? { [xf]: unmerged(xf) } : {}); refresh(); });
  if (all) r.append(el('span', 'tag r', plural(d.length, 'file') + ' marked for removal, ' + size(sum(d))), clear());
  else if (d.length) r.append(btn(whole ? 'Mark this whole folder for removal' : 'Mark the ' + num(d.length) + ' with copies for removal, keep the rest', async () => { const c = await pick(); if (c) act(c); }, stay ? '' : 'main'), el('span', 'path', size(sum(d)) + '. Nothing moves yet.' + (stay ? ' The app suggests keeping ' + (stay === d.length ? (stay === 1 ? 'this copy' : 'these copies') : num(stay) + ' of these copies') + ' here.' : '')));
  if (to != null && !all) r.append(clear());
  r.append(btn('Open in ' + FINDER, () => openLocal(xf, '', 'folder')));
  h.append(r);
  const going = d.filter(e => S[e.id] !== 'r'), leave = going.filter(e => staysInMerge(e.id)).length, rest = o.only.length + o.help.length + going.length - leave, subs = Object.keys(xj.dirs).length - 1;
  if (to != null && !rest) h.append(el('p', '', 'No file is left to move to ' + D.folders[to] + '.' + (leave ? ' The copies you chose to leave stay here.' : '')));
  else if (to != null) h.append(el('p', '', (rest === 1 ? 'The 1 file left' : 'The ' + num(rest) + ' files left') + ' will move to ' + D.folders[to] + (leave ? '. ' + (leave === 1 ? 'The copy' : 'The ' + num(leave) + ' copies') + ' you chose to leave ' + (leave === 1 ? 'stays' : 'stay') + ' here.' : ', and this folder will be removed once it is empty.')));
  else if (d.length && o.only.length && complete === false && !xj.unread && !xj.more && !subs) {
    const q = el('div', 'row'), s = folderSelect({ f: xf, keeps: where }, 'Folder to move them into');
    q.append(btn('Mark the ' + num(d.length) + ' with copies for removal, and move ' + (o.only.length === 1 ? 'the 1 left' : 'the ' + num(o.only.length) + ' left'), async () => {
      let t = +s.value;
      if (t === -2) t = await askFolder('Which folder should these files go into?');
      if (t == null) return;
      const bad = badTarget(xf, t);
      if (bad) return msg(bad);
      const c = await pick();
      if (!c) return;
      decide(c, { [xf]: { outcome: 'merge', left: 'move:' + t, note: (F[xf] || {}).note || '' } }); refresh();
    }), el('span', '', 'into'), s);
    h.append(q);
  }
  const notes = [];
  if (far && far < d.length) notes.push('For ' + num(far) + ' of these files, the other copy is on another drive.');
  if (o.help.length) notes.push(plural(o.help.length, 'helper or empty file') + ' without a copy would stay here.');
  if (subs) notes.push('Includes ' + plural(subs, 'subfolder') + '.');
  if (xj.unread) notes.push('Some of it could not be read, so the whole folder cannot be removed.');
  if (xj.more) notes.push('This folder is very large. Explore its subfolders one at a time.');
  if (notes.length) h.append(el('p', 'path', notes.join(' ')));
  b.append(h);
  const sets = [['only', 'Only here', o.only], ['dup', 'Has another copy', d]].filter(x => x[2].length);
  if (!sets.length) return;
  if (!sets.some(x => x[0] === xs)) xs = sets[0][0];
  const t = el('div', 'tabs');
  sets.forEach(([k, l, a]) => { const q = btn(l + ' (' + num(a.length) + ')', () => { xs = k; xn = 0; xdraw(); }); q.setAttribute('aria-pressed', k === xs); t.append(q); });
  b.append(t);
  cards(b, sets.find(x => x[0] === xs)[2], xcard, xn, n => xn = n);
  b.scrollTop = top;
}
function placesRow(label, places, most) {
  const u = el('div', 'row xw');
  u.append(el('span', 'path', label));
  places.slice(0, most).forEach(([k, c]) => { const q = btn(short(D.folders[k]) + ' (' + num(c) + ')', () => explore(k)); q.title = D.folders[k]; u.append(q); });
  if (places.length > most) u.append(el('span', 'path', 'and ' + num(places.length - most) + ' more'));
  return u;
}
function xcard(e) {
  const c = el('div', 'card'), p = thumb(e.f, e.n, e.cloud), t = el('div', 't'), known = e.id !== undefined;
  p.onclick = () => known ? view([D.files[e.id][G_]], 0) : solo(e.f, [e.n, e.b, e.m]);
  if (e.cloud) p.disabled = true;
  if (!known) p.setAttribute('aria-label', 'Open ' + e.n);
  t.append(el('div', '', e.n + ' (' + size(e.b) + ')'));
  if (e.f !== xf) t.append(el('div', 'path', 'In ' + D.folders[e.f].slice(bare(D.folders[xf]).length + 1)));
  t.append(e.to == null ? el('span', 'tag', e.note) : el('div', 'path', 'Also in ' + onDrive(D.files[e.to][F_], e.f) + short(D.folders[D.files[e.to][F_]])));
  if (known && moving(e.n)) t.append(btn('Play all copies', () => view([D.files[e.id][G_]], 0, true), 'go'));
  c.append(p);
  if (e.to != null) { c.classList.add(stateOf(e.id)); c.append(removeMark(e.id, async () => { await toggle(e.id, true); refresh(); })); }
  c.append(t);
  return c;
}
$('xc').onclick = () => $('xp').close();
$('xp').onclose = () => { if (peeked) endPeek(); xtok++; xj = null; $('xb').textContent = ''; document.body.append($('msg')); if (mode === 'folders') { list(); detail(); } };

// ---- Easy folders: folders where every file also exists somewhere else. One decision per folder ----
const inTree = (f, root) => { const a = bare(low[f]), b = bare(low[root]); return a === b || a.startsWith(b + SEP); };
function quickList() {
  if (!quick) quick = D.quick.map(f => { const x = { f, ids: [], b: 0 }; X.forEach(y => { if (inTree(y.f, f)) { x.ids.push(...y.ids); x.b += y.b; } }); return x; }).filter(x => x.ids.length).sort((a, b) => b.b - a.b);
  return quick;
}
/** Another copy outside this folder, on the same drive, that is still being kept. */
const spare = (i, root) => group(i).filter(j => j !== i && near1(j, i) && S[j] !== 'r' && !inTree(D.files[j][F_], root)).sort((a, b) => D.files[a][R_] - D.files[b][R_])[0];
const named = (ids, q) => ids.some(i => D.files[i][N_].toLowerCase().includes(q));
const matches = ({ f, ids }) => { const s = $('step').value, q = $('q').value.trim().toLowerCase(); return (s === '' || s === 'both' || D.step[f] == s) && (!q || low[f].includes(q) || named(ids, q)); };
function folderRows(all, make, none) {
  const d = clearStream(), top = el('p', 'count');
  if (!all.length) { d.append(el('p', 'empty', none)); return null; }
  d.append(top);
  scroller(d, el('div'), all, make, 12);
  return top;
}
function quickView() {
  const done = x => x.ids.every(i => S[i]), a = quickList().filter(x => matches(x) && !($('hide').checked && done(x)));
  const top = folderRows(a, quickRow, quickList().length ? $('hide').checked && !$('q').value.trim() ? 'Nothing is left to decide here. Untick "Hide finished" to see your choices.' : 'Nothing matches. Try another location or search word.' : 'No folder is a complete copy of files kept somewhere else on the same drive.');
  if (!top) return;
  const inHere = new Set(quickList().flatMap(x => x.ids)), spread = [...G.values()].some(across);
  const say = () => { const l = a.filter(x => !done(x)), others = X.reduce((s, x) => s + x.ids.filter(i => !S[i] && D.files[i][R_] === EXTRA && !inHere.has(i)).length, 0); top.textContent = l.length ? plural(l.length, 'folder') + ' to go, ' + size(l.reduce((s, x) => s + x.b, 0)) + '. Every file in ' + (l.length === 1 ? 'it' : 'them') + ' also exists in another folder, so you can decide a whole folder at once.' : 'All of these folders are decided.'; if (others > 0) top.textContent += ' ' + plural(others, 'more extra copy is', 'more extra copies are') + ' in other folders. Find ' + (others === 1 ? 'it' : 'them') + ' under Rows.'; if (spread) top.textContent += ' Rows also shows every file that is on more than one drive.'; };
  made.set('top', say); say();
}
function quickRow(x) {
  const r = el('article', 'item'), h = el('div', 'ih'), m = el('div', 'meta'), st = el('div');
  const goAll = x.ids.length === 1 ? 'Mark the 1 file for removal' : 'Mark all ' + num(x.ids.length) + ' files for removal', go = btn(goAll, async e => {
    const c = {}, skip = await leaveKept(x.ids);
    let stay = 0;
    if (!skip) return;
    x.ids.forEach(i => { if (skip.has(i)) return; const k = spare(i, x.f); if (k === undefined) stay++; else { c[i] = 'r'; if (!S[k]) c[k] = 'k'; } });
    act(c);
    if ((go.disabled || go.hidden) && !e.detail) no.focus();
    if (stay) msg(plural(stay, 'file') + ' stayed, because all other copies are marked for removal.');
  }, 'main');
  const no = btn('Clear choices', () => { const c = {}; x.ids.forEach(i => c[i] = ''); act(c); });
  m.append(el('h3', '', short(D.folders[x.f])), st, el('div', 'why', D.folders[x.f]));
  h.append(placeTag(yearTag(el('span', 'xy'), [x.f]), x.f), m, no, go, btn('Explore folder', () => explore(x.f)));
  const strip = el('div', 'strip'), pics = x.ids.filter(i => ['photo', 'video'].includes(kind(D.files[i][N_]))), from = pics.length ? pics : x.ids, n = Math.min(6, from.length);
  for (let i = 0; i < n; i++) { const f = D.files[from[Math.floor(i * from.length / n)]], p = thumb(f[F_], f[N_]); p.title = f[N_]; p.onclick = () => view([f[G_]], 0); strip.append(p); }
  const stays = el('div');
  let fresh = true, can = 0;
  r.dataset.k = x.f; r.append(h, strip, stays);
  /** Follows the choices, so it never names a place whose copy is marked for removal. */
  const places = () => {
    const where = new Map();
    let last = 0;
    can = 0;
    x.ids.forEach(i => { const k = spare(i, x.f); if (k !== undefined && S[i] !== 'r') can++; if (k === undefined) last++; else { const o = D.files[k][F_]; where.set(o, (where.get(o) || 0) + 1); } });
    stays.replaceChildren(...(where.size ? [placesRow('Kept in', [...where].sort((a, b) => b[1] - a[1]), 4)] : []), ...(last ? [el('p', 'path', (last === 1 ? '1 file stays here' : num(last) + ' files stay here') + ', because the other copies are marked for removal.')] : []));
  };
  const paint = () => {
    if (fresh || x.ids.some(i => dirty.has(D.files[i][G_]))) { places(); fresh = false; }
    const rm = x.ids.filter(i => S[i] === 'r').length, all = rm === x.ids.length, done = x.ids.every(i => S[i]);
    r.classList.toggle('off', all); go.disabled = all; go.hidden = !all && !can; go.textContent = all ? 'Marked for removal' : can === x.ids.length ? goAll : 'Mark the other ' + (can === 1 ? 'file' : num(can) + ' files') + ' for removal'; h.querySelectorAll('button').forEach(b => labelled(b, short(D.folders[x.f]))); no.hidden = !x.ids.some(i => S[i]);
    st.className = done ? 'done' : '';
    st.textContent = plural(x.ids.length, 'file') + ', ' + size(x.b) + (all ? '. All marked for removal' : done ? '. Decided' : rm ? '. ' + num(rm) + ' marked for removal' : '');
  };
  paint(); made.set('q' + x.f, paint);
  return r;
}

// ---- Needs a folder: files whose copy to keep is in a temporary or to-delete folder ----
const homeOf = i => ((F[D.files[i][F_]] || {}).home || {})[i] ?? (arrived().has(i) ? -1 : undefined);
/** Files that already moved to the folder chosen for them. */
function arrived() {
  if (!atHome) { atHome = new Set(); for (const f in F) for (const [i, to] of Object.entries(F[f].home || {})) if (D.files[i] && D.files[i][F_] === to) atHome.add(+i); }
  return atHome;
}
function homeList() {
  if (!homes) {
    const poor = new Set(D.homes), m = new Map();
    D.files.forEach((x, i) => { if (x[R_] === KEEP && poor.has(x[F_]) && !gone.has(i)) { if (!m.has(x[F_])) m.set(x[F_], []); m.get(x[F_]).push(i); } });
    homes = [...m].map(([f, ids]) => ({ f, ids })).sort((a, b) => b.ids.length - a.ids.length);
  }
  return homes.map(x => ({ f: x.f, ids: x.ids.filter(i => S[i] !== 'r') })).filter(x => x.ids.length);
}
const homelessCount = () => homeList().reduce((s, x) => s + x.ids.filter(i => homeOf(i) === undefined).length, 0);
function counts() {
  const e = D ? quickList().filter(x => !x.ids.every(i => S[i])).length : 0, h = D ? homelessCount() : 0;
  $('nEasy').textContent = e ? num(e) : ''; $('nHome').textContent = h ? num(h) : '';
  document.querySelector('#views [data-v=easy]').hidden = !D || (!quickList().length && mode !== 'easy'); document.querySelector('#morebox [data-v=home]').hidden = !D || (!homeList().length && mode !== 'home');
}
function homeView() {
  const done = x => x.ids.every(i => homeOf(i) !== undefined), a = homeList().filter(x => matches(x) && !($('hide').checked && done(x)));
  if (firstFolder != null) a.sort((x, y) => (y.f === firstFolder) - (x.f === firstFolder));
  const top = folderRows(a, homeRow, homeList().length ? 'Nothing left to show here. Try another location or search word, or show finished folders.' : 'Every file already has a good place. Nothing here needs a folder.');
  if (!top) return;
  const say = () => { const n = a.reduce((s, x) => s + x.ids.filter(i => homeOf(i) === undefined).length, 0); top.textContent = n ? plural(n, 'file') + ' still ' + (n === 1 ? 'needs' : 'need') + ' a real folder. All copies are in temporary folders, so tick files and choose where to keep them.' : 'Every file here has a folder.'; };
  made.set('top', say); say();
}
function homeRow(x) {
  const r = el('article', 'item tall'), h = el('div', 'ih'), m = el('div', 'meta'), st = el('div'), g = el('div'), bar = el('div', 'row hm'), ticked = new Set();
  const homesOf = () => ({ ...((F[x.f] || {}).home || {}) }), put = home => { const o = F[x.f] || {}; decide({}, { [x.f]: { left: o.left || '', note: o.note || '', ...(o.outcome ? { outcome: o.outcome } : {}), home } }); refresh(); };
  const set = v => { if (!ticked.size) return msg('Tick at least one file first.'); const home = homesOf(); ticked.forEach(i => home[i] = v); ticked.clear(); put(home); };
  const typed = el('input'), here = btn('', async () => {
    const f = await folderNumber(typed.value);
    if (f == null) return;
    if (f === x.f) return msg('They are already in that folder.');
    if (D.drive[f] !== D.drive[x.f]) return msg('Choose a folder on the same drive.');
    set(f);
  }, 'main');
  typed.type = 'text'; typed.setAttribute('list', 'albums'); typed.placeholder = 'Type part of a folder name'; typed.setAttribute('aria-label', 'Folder to move the ticked files into');
  const stay = btn('', () => set(-1)), all = btn('', () => { const some = ticked.size; ticked.clear(); if (!some) x.ids.forEach(i => { if (homeOf(i) === undefined) ticked.add(i); }); paint(); });
  m.append(el('h3', '', short(D.folders[x.f])), st, el('div', 'why', D.folders[x.f]));
  h.append(placeTag(yearTag(el('span', 'xy'), [x.f]), x.f), m, btn('Explore folder', () => explore(x.f)));
  bar.append(typed, btn('Browse...', async () => { const [p] = await browse(); if (p) { typed.value = p; label(); } }), here, stay);
  typed.oninput = () => label();
  h.insertBefore(all, h.lastChild);
  r.dataset.k = x.f; r.append(h, bar, g);
  let shown = 60;
  const label = () => { const k = ticked.size, to = typed.value.trim(), open = x.ids.filter(i => homeOf(i) === undefined).length; here.textContent = !k ? 'Tick some files first' : !to ? 'Choose a folder for ' + plural(k, 'file') : 'Move ' + plural(k, 'file') + ' to ' + short(to); stay.textContent = k ? 'Leave ' + num(k) + ' where ' + (k === 1 ? 'it is' : 'they are') : 'Leave ticked files where they are'; here.disabled = !k || !to; stay.disabled = !k; all.hidden = !open; all.textContent = k ? 'Untick all' : 'Tick all ' + num(open); };
  const paint = () => {
    const n = x.ids.filter(i => homeOf(i) === undefined).length;
    st.className = n ? '' : 'done'; st.textContent = n ? num(n) + ' of ' + plural(x.ids.length, 'file') + ' still to place' : plural(x.ids.length, 'file') + ', all placed';
    g.textContent = '';
    cards(g, x.ids, i => {
      const f = D.files[i], c = el('div', 'card'), p = thumb(f[F_], f[N_]), t = el('div', 't'), l = el('label'), b = el('input'), v = homeOf(i);
      b.type = 'checkbox'; b.checked = ticked.has(i); b.onchange = () => { if (b.checked) ticked.add(i); else ticked.delete(i); label(); };
      p.onclick = () => G.has(f[G_]) ? view([f[G_]], 0) : solo(f[F_], [f[N_], f[B_], f[M_]]);
      l.append(b, ' ' + f[N_]); t.append(l, el('div', 'path', size(f[B_])));
      if (v !== undefined) t.append(el('span', 'tag k', v < 0 ? 'Stays here' : 'Moves to ' + short(D.folders[v])), btn('Clear', () => { const home = homesOf(); delete home[i]; ticked.add(i); put(home); }, 'go'));
      if (moving(f[N_]) && G.has(f[G_])) t.append(btn('Play all copies', () => view([f[G_]], 0, true), 'go'));
      c.append(p, t); return c;
    }, shown, k => shown = k);
    label();
  };
  paint(); made.set('h' + x.f, paint);
  return r;
}

// ---- The squirrel and its places ----
const calm = matchMedia('(prefers-reduced-motion: reduce)');
const sleep = ms => new Promise(r => setTimeout(r, ms));
const ART = {
  drive: '<svg viewBox="0 0 120 78"><rect x="4" y="8" width="112" height="66" rx="12" fill="#1f5a60"/><rect x="4" y="8" width="112" height="60" rx="12" fill="#2f7f86"/><rect x="14" y="17" width="92" height="30" rx="7" fill="#ffffff" opacity=".12"/><circle cx="24" cy="58" r="4" fill="#ffd486"/><rect x="36" y="55.500" width="44" height="5" rx="2.500" fill="#ffffff" opacity=".3"/></svg>',
  folder: '<svg viewBox="0 0 120 78"><path d="M6 18a9 9 0 0 1 9-9h27l11 11h52a9 9 0 0 1 9 9v36a9 9 0 0 1-9 9H15a9 9 0 0 1-9-9z" fill="#c98f3c"/><path d="M6 34a8 8 0 0 1 8-8h92a8 8 0 0 1 8 8v31a9 9 0 0 1-9 9H15a9 9 0 0 1-9-9z" fill="#ecbd6b"/></svg>',
  photo: '<svg viewBox="0 0 44 48"><rect width="44" height="48" rx="4" fill="#fffdf6"/><rect x="4" y="4" width="36" height="32" rx="2" fill="#f4a56a"/><circle cx="29" cy="14" r="5" fill="#ffd486"/><path d="M4 27l10-8 9 7 8-6 9 7v7a2 2 0 0 1-2 2H6a2 2 0 0 1-2-2z" fill="#2f6f63"/></svg>',
};
const art = (name, cls) => { const s = el('span', cls); s.innerHTML = ART[name]; s.setAttribute('aria-hidden', 'true'); return s; };
/** Places stand on the ground, and the squirrel runs between them to look. It never carries anything away, because looking changes nothing. */
function scene() {
  const box = el('div', 'scene'), row = el('div', 'spots'), runner = el('div', 'runner'), sq = el('div', 'sq rest');
  runner.setAttribute('aria-hidden', 'true'); runner.append(sq); box.append(row, runner);
  let turn = 0, spots = [], known = new Set(), came = false;
  const look = name => sq.className = 'sq ' + name;
  const now = () => new DOMMatrix(getComputedStyle(runner).transform).m41;
  const put = x => runner.style.transform = 'translateX(' + x + 'px)';
  /** Left of the drive or folder, with only the nose in front of it, so names stay readable. */
  const beside = s => { const t = s.querySelector('.thing'); return Math.max(0, s.offsetLeft + (t ? t.offsetLeft : 0) - runner.offsetWidth * .8); };
  async function go(s) {
    if (!came) { came = true; put(calm.matches ? beside(s) : -runner.offsetWidth); }
    const from = now(), to = beside(s);
    runner.getAnimations().forEach(a => a.cancel());
    put(to);
    if (calm.matches || Math.abs(to - from) < 4) return;
    look('run'); sq.style.scale = to < from ? '-1 1' : '';
    await runner.animate([{ transform: 'translateX(' + from + 'px)' }, { transform: 'translateX(' + to + 'px)' }], { duration: Math.max(500, Math.abs(to - from) * 3.4) }).finished.catch(() => { });
    sq.style.scale = '';
  }
  /** The same picture shows up in two places at once, and one of them gets a gold ring. */
  function light(s) {
    spots.forEach(o => o.classList.remove('found', 'best', 'twice'));
    const others = spots.filter(o => o !== s);
    s.classList.add('found', 'best');
    if (others.length) others[Math.floor(Math.random() * others.length)].classList.add('found'); else s.classList.add('twice');
  }
  const rest = () => { turn++; look('rest'); };
  async function visit(list) {
    const mine = ++turn;
    for (const s of list) { await go(s); if (mine !== turn) return; look('rest'); light(s); await sleep(900); if (mine !== turn) return; }
    look('rest');
  }
  async function search() {
    const mine = ++turn;
    for (let i = 0; mine === turn && box.isConnected; i++) {
      if (!spots.length) return;
      if (calm.matches || document.hidden) { look('rest'); await sleep(1000); continue; }
      const s = spots[i % spots.length];
      await go(s); if (mine !== turn) return;
      look(''); void sq.offsetWidth; look('dig');
      await sleep(2500); if (mine !== turn) return;
      light(s); await sleep(1300);
    }
  }
  /** Shows up to five places. "add" makes the dashed spot, which is a real button. */
  function set(list, add) {
    const fresh = [], had = row.contains(document.activeElement);
    row.textContent = ''; spots = [];
    list.slice(0, 5).forEach(x => {
      const s = el('div', 'spot'), pics = el('span', 'pics');
      pics.append(art('photo', 'ph'), art('photo', 'ph two')); s.append(pics, art(x.kind, 'thing'), el('b', '', x.name), el('small', '', x.sub)); s.title = x.path;
      if (x.remove) { const r = btn('Take off the list', x.remove, 'go'); r.setAttribute('aria-label', 'Take ' + x.name + ' off the search list'); s.append(r); }
      if (!known.has(x.path)) { s.classList.add('new'); fresh.push(s); }
      row.append(s); spots.push(s);
    });
    known = new Set(list.map(x => x.path));
    if (list.length > 5) { const m = el('div', 'spot more'); m.append(el('b', '', '+' + (list.length - 5) + ' more')); row.append(m); }
    if (add) { const b = btn('', add, 'spot add'); b.append(el('span', 'plus', '+'), el('b', '', list.length ? 'Add another place' : 'Add a place'), el('small', '', 'A drive or a folder')); row.append(b); if (had) focusOn(b); if (!spots.length) { visit0(b); return; } }
    if (fresh.length) visit(fresh); else if (!box.isConnected || !spots.length) rest();
  }
  async function visit0(b) { const mine = ++turn; await go(b); if (mine === turn) look('rest'); }
  return { box, set, search, rest, tour: () => visit(spots) };
}

// ---- Find: the first screen ----
let places = null, scanTimer, moveTimer;
const stat = (label, value) => { const d = el('div', '', label); d.prepend(el('b', '', value)); return d; };
const sheet = () => { const s = el('div', 'sheet'); clearStream().append(s); return s; };
const panel = (parent, title, text) => { const p = el('section', 'panel'); if (title) p.append(el('h3', '', title)); if (text) p.append(el('p', 'path', text)); parent.append(p); return p; };
const hero = (parent, title, text) => { const p = el('section', 'panel hero'); p.append(el('h2', '', title), el('p', 'lead', text)); parent.append(p); if (document.activeElement === document.body && p.isConnected) focusOn(p.firstChild); return p; };
const line = (main, sub, button) => { const r = el('div'), t = el('div', '', main); if (sub) t.append(document.createElement('br'), el('span', '', sub)); r.append(t); if (button) r.append(button); return r; };
const samePlace = (a, b) => bare(a).toLowerCase() === bare(b).toLowerCase();
/** What a place is called in the scene: the drive's own name, or the folder's name. */
function placeOf(path, drives) {
  const d = drives.find(x => samePlace(x.path, path)), parts = path.split(SEP).filter(Boolean), dr = drives.find(x => driveOf(x.path).toLowerCase() === driveOf(path).toLowerCase());
  return d && MAC ? { path, kind: 'drive', name: driveOf(path) === '/' ? 'Home folder' : d.label, sub: driveOf(path) === '/' ? d.label : 'External drive' } : d ? { path, kind: 'drive', name: d.label || 'Drive ' + bare(path), sub: d.label ? bare(path) : size(d.total) } : { path, kind: 'folder', name: parts[parts.length - 1], sub: 'On ' + (dr && dr.label ? dr.label : parts[0]) };
}

async function scanView() {
  clearTimeout(scanTimer);
  const s = await attempt(get('/api/scan'));
  if (!s || mode !== 'scan') return;
  const both = s.running && board && board.kind === 'scan' && board.box.isConnected ? [] : await attempt(Promise.all([get('/api/settings'), get('/api/drives')]));
  if (!both || mode !== 'scan') return;
  const [settings, drives] = both;
  if (s.running) return running(s, settings, drives);
  if (!places) places = [...(s.unfinished || settings.locations)];
  const w = sheet();
  if (held.remind) reminder(w);
  if (s.message) panel(w, s.message === 'Stopped.' ? 'The search was stopped' : s.message.startsWith('The saved list') ? 'Your last list could not be opened' : 'The search did not finish', s.message === 'Stopped.' ? null : s.message);
  if (s.unfinished) {
    const p = panel(w, 'A search was not finished', 'Files that were already read are remembered, so it carries on quickly.'), r = el('div', 'row');
    r.append(btn('Continue the search', () => startScan(s.unfinished), 'main')); p.append(r);
  }
  if (!D) return choosePlaces(w, drives);
  listReady(w, settings, drives);
  const d = el('details', 'panel again');
  let made = false;
  d.append(el('summary', '', 'Search again, or search other places'));
  d.ontoggle = () => { if (d.open && !made) { made = true; choosePlaces(d, drives); d.scrollIntoView({ block: 'start', behavior: calm.matches ? 'auto' : 'smooth' }); } };
  w.append(d);
}
/** One place or many. The places stand in the picture, and each click on a drive adds it there. */
function choosePlaces(w, drives) {
  const p = hero(w, 'Find every copy. Keep the right one.', 'Add one place or many. OneToKeep looks inside and across all of them for identical files. It never syncs, and looking changes nothing.'), sc = scene(), list = el('ul', 'places'), backups = el('p', 'path', 'You will see copies across all drives. One copy on each other drive is labelled as a suggested backup, and you can remove any copy you don\'t need.');
  const inside = (a, b) => (bare(a) + SEP).toLowerCase().startsWith((bare(b) + SEP).toLowerCase());
  const add = x => {
    if (places.some(y => samePlace(x, y))) return;
    const above = places.find(y => inside(x, y)), below = places.filter(y => inside(y, x));
    if (above) return msg(x + ' is already included in ' + above + '.');
    places = places.filter(y => !below.includes(y)); places.push(x);
    if (below.length) msg(x + ' includes ' + below.join(' and ') + ', so it is on the list once.');
    paint();
  };
  const take = x => { places = places.filter(y => !samePlace(x, y)); paint(); };
  const pick = async () => { const a = await attempt(post('/api/pick', { several: true })); if (!a) return; if (!a.available) { typed.focus(); return msg('The folder window only opens in the app. Type the folder instead.'); } a.paths.forEach(add); };
  const typed = el('input'), addTyped = async () => {
    if (!typed.value.trim()) { typed.focus(); return true; }
    const r = await attempt(post('/api/exists', { path: typed.value }));
    if (!r) return false;
    typed.value = ''; add(r.path);
    return true;
  };
  const go = btn('', async () => {
    if (typed.value.trim() && !await addTyped()) return;
    if (!places.length) { msg('First add at least one drive or folder.'); p.querySelector('.drive').focus(); return; }
    startScan(places);
  }, 'main big');
  const boxes = drives.map(d => {
    const b = btn('', () => places.some(y => samePlace(d.path, y)) ? take(d.path) : add(d.path), 'drive'), t = el('span'), mark = el('i');
    t.append(el('b', '', !MAC ? (d.label ? d.label + ' ' : '') + '(' + bare(d.path) + ')' : driveOf(d.path) === '/' ? 'Home folder (' + d.label + ')' : d.label), el('small', '', size(d.total - d.free) + ' used of ' + size(d.total)));
    b.append(mark, t);
    return { d, b, mark };
  });
  const row1 = el('div', 'drives'), row2 = el('div', 'row'), row3 = el('div', 'row end3');
  row1.append(...boxes.map(x => x.b));
  typed.type = 'text'; typed.placeholder = 'Or type a folder, such as ' + (MAC ? '/Users/me/Pictures' : 'C:\\Photos'); typed.setAttribute('aria-label', 'Folder to add');
  typed.onkeydown = e => { if (e.key === 'Enter') addTyped(); };
  row2.append(btn('Choose folders...', pick), typed, btn('Add', addTyped));
  row3.append(go, el('span', 'path', 'Large drives can take a few hours the first time. You can stop and carry on later.'));
  p.append(sc.box, row1, row2, list, row3, backups);
  const paint = () => {
    list.textContent = ''; list.hidden = places.length < 6;
    if (!list.hidden) places.forEach(x => { const l = el('li'), b = btn('Take off the list', () => take(x)); b.setAttribute('aria-label', 'Take ' + x + ' off the search list'); l.append(el('span', '', x), b); list.append(l); });
    boxes.forEach(({ d, b, mark }) => { const on = places.some(y => samePlace(d.path, y)); b.setAttribute('aria-pressed', on); mark.textContent = on ? 'Added' : 'Add'; });
    backups.hidden = new Set(places.map(x => driveOf(x).toLowerCase())).size < 2;
    go.textContent = places.length ? 'Find copies in ' + plural(places.length, 'place') : 'Find copies';
    sc.set(places.map(x => ({ ...placeOf(x, drives), remove: () => take(x) })), pick);
  };
  paint();
}
/** The result comes first: how much was found, how far the person is, and one button to go on. */
function listReady(w, settings, drives) {
  const c = D.counts, g = el('div', 'stats'), r = el('div', 'row');
  let extra = 0, bytes = 0, spread = 0, done = 0;
  const begun = anyChoice();
  const marked = Object.values(S).filter(v => v === 'r').length;
  for (const [k, ids] of G) { const x = extras(k); extra += x.length; done += x.filter(i => S[i]).length; bytes += x.length * D.files[ids[0]][B_]; if (across(ids)) spread++; }
  const easy = quickList().length, p = !G.size ? hero(w, 'No copies found', 'Every file is there only once.')
    : begun ? hero(w, 'Welcome back', (marked ? plural(marked, 'copy is', 'copies are') + ' marked for removal. ' : '') + (done ? num(done) + ' of ' + num(extra) + ' suggestions decided. ' : '') + 'Everything is saved, and you can stop any time.')
    : !extra ? hero(w, plural(G.size, 'file has', 'files have') + ' more than one copy', spread ? 'The copies are on different drives, so the app does not suggest removing any. You can still remove the ones you don\'t need.' : 'The app does not suggest removing any of them. You can still choose yourself.')
    : hero(w, num(extra) + ' extra copies found', 'Together they take up ' + size(bytes) + '. ' + (spread ? plural(spread, 'file is', 'files are') + ' on more than one drive. ' : '') + 'Nothing has been changed.');
  const sc = scene();
  p.append(sc.box);
  sc.set(settings.locations.map(x => placeOf(x, drives)));
  if (extra) {
    if (done === extra && marked) r.append(btn('Next: remove ' + plural(marked, 'copy', 'copies'), () => setMode('sum'), 'main big'), btn('Look at your choices', () => { $('hide').checked = false; setMode(lastView); }));
    else if (begun) r.append(btn('Continue', () => setMode(lastView), 'main big'));
    else r.append(btn(allText(extra), useAll, 'main big'), btn('Let me choose', () => setMode(easy ? 'easy' : 'rows')), el('span', 'path', 'This only marks them and shows you the list. Nothing moves yet, and one copy of every file stays.'));
  } else if (G.size) r.append(marked ? btn('Next: remove ' + plural(marked, 'copy', 'copies'), () => setMode('sum'), 'main big') : btn('Choose copies', () => setMode('rows'), 'main big'));
  if (G.size && begun) r.append(btn('Clear all choices', clearAll));
  if (r.childNodes.length) p.append(r);
  const d = el('details');
  d.append(el('summary', '', 'About this search'), el('p', 'path', D.finished + ', ' + D.steps.join(', ')), g);
  g.append(stat('files looked at', num(c.files)), stat('of files', size(c.bytes)), stat('extra copies', num(extra)), stat('in extra copies', size(bytes)));
  if (spread) g.append(stat('on more than one drive', num(spread)));
  if (c.hardLinkNames) g.append(stat('extra names of one file', num(c.hardLinkNames)));
  if (c.cloudOnly) g.append(stat('cloud-only files skipped', num(c.cloudOnly)));
  if (c.links) g.append(stat('links skipped', num(c.links)));
  if (c.emptyFiles) g.append(stat('empty files ignored', num(c.emptyFiles)));
  if (c.problems) g.append(stat('left alone, see below', num(c.problems)));
  p.append(d);
  if (c.problems) {
    const q = el('details'), l = el('div', 'lines');
    q.append(el('summary', '', plural(c.problems, 'file or folder', 'files or folders') + ' could not be compared'), l);
    q.ontoggle = async () => { if (!q.open || l.childNodes.length) return; const all = await attempt(get('/api/problems')); (all || []).slice(0, 500).forEach(x => l.append(line(x.path, x.reason))); if (c.problems > 500) l.append(line('and ' + num(c.problems - 500) + ' more')); };
    d.append(q);
  }
}
async function openList() {
  if (Object.keys(S).length && !await ask('Open another list? It takes the place of the list that is open now. Save this one first if you want to keep it.', 'Open another list')) return;
  const a = await attempt(post('/api/list/open'));
  if (a && a.ok) { places = null; await load(); setMode('scan'); msg('The list is open.'); }
}
async function saveList() { await saved(); const a = await attempt(post('/api/list/save')); if (a && a.ok) msg('The list is saved.'); }
async function startScan(where) {
  if (D && !await ask('Search again? The new results take the place of the list that is open now. Your choices are kept for files that are still in the same place.', 'Search again')) return;
  await saved();
  if (await attempt(post('/api/scan/start', { locations: where }))) { places = null; scanView(); }
}

// Progress screens are built once and then only updated, so a click on Stop always counts and the squirrel never starts over.
let board = null;
const clock = s => { const m = Math.floor(s / 60); return (m >= 60 ? Math.floor(m / 60) + ':' + String(m % 60).padStart(2, '0') : m) + ':' + String(Math.floor(s % 60)).padStart(2, '0'); };
function bigBar(label) {
  const track = el('div', 'track big'), bar = el('div');
  track.append(bar); track.setAttribute('role', 'progressbar'); track.setAttribute('aria-label', label);
  return { track, set: share => { bar.style.width = share * 100 + '%'; track.setAttribute('aria-valuenow', Math.round(share * 100)); } };
}
function running(s, settings, drives) {
  if (!board || board.kind !== 'scan' || !board.box.isConnected) {
    const w = sheet(), p = el('section', 'panel hero'), title = el('h2'), text = el('p', 'lead'), sc = scene(), bar = bigBar('Search progress'), g = el('div', 'stats'), r = el('div', 'row');
    const b = board = { kind: 'scan', box: w, title, text, sc, bar, g, paused: null };
    b.hold = btn('', async () => { await attempt(post(b.paused ? '/api/scan/resume' : '/api/scan/pause')); scanView(); });
    r.append(b.hold, btn('Stop', async () => { await attempt(post('/api/scan/stop')); scanView(); }), el('span', 'path', 'Files that were already read are remembered, so you can carry on later. Nothing is changed.'));
    p.append(title, text, sc.box, bar.track, g, r); w.append(p);
    sc.set(settings.locations.map(x => placeOf(x, drives)));
  }
  const b = board, c = s.counts || { files: 0, folders: 0, bytes: 0, problems: 0 }, all = [];
  const share = s.phase === 'confirming' ? (s.bytesTotal ? s.bytesDone / s.bytesTotal : 1) : s.phase === 'comparing' ? (s.total ? s.done / s.total : 1) : 0;
  b.title.textContent = s.paused ? 'Taking a break' : { listing: 'Sniffing out every file', comparing: 'Comparing files of the same size', confirming: 'Digging deeper into likely copies', done: 'Almost there' }[s.phase] || 'Getting ready';
  b.text.textContent = 'Step ' + ({ comparing: 2, confirming: 3, done: 3 }[s.phase] || 1) + ' of 3. ' + (s.current || '');
  b.bar.set(share);
  all.push(['files found', num(c.files)], ['folders', num(c.folders)], ['of files', size(c.bytes)]);
  if (s.phase === 'comparing') all.push(['compared', num(s.done) + ' of ' + num(s.total)]);
  if (s.phase === 'confirming') all.push(['read', size(s.bytesDone) + ' of ' + size(s.bytesTotal)]);
  if (c.problems) all.push(['left alone', num(c.problems)]);
  all.push(['time', clock(s.seconds)]);
  b.g.replaceChildren(...all.map(x => stat(...x)));
  if (b.paused !== !!s.paused) { b.paused = !!s.paused; b.hold.textContent = b.paused ? 'Resume' : 'Pause'; b.hold.className = b.paused ? 'main' : ''; if (b.paused) b.sc.rest(); else b.sc.search(); }
  scanTimer = setTimeout(async () => {
    const now = await attempt(get('/api/scan'));
    if (now && !now.running) { await load(); paintTabs(); }
    if (mode === 'scan') scanView(); else watchScan();
  }, s.paused ? 1500 : 500);
}
/** Notices the end of a scan while another view is open. */
function watchScan() {
  clearTimeout(scanTimer);
  scanTimer = setTimeout(async () => {
    let s; try { s = await get('/api/scan'); } catch (e) { return; }
    if (s.running) return watchScan();
    if (s.scanId && (!D || s.scanId !== D.id)) { await load(); paintTabs(); setMode(mode); msg('The search is finished.'); }
  }, 1500);
}

// ---- Clean up: every folder that something leaves, one button, the move and the check ----
const STEPS = [
  ['Remove.', 'The copies you marked move to a folder named "OneToKeep Holding" on the same drive. It works like a recycle bin. Each one is compared, byte by byte, with the copy you keep, and goes straight back if anything is wrong.'],
  ['Look around.', 'Use your PC as normal for a while. If you miss something, "Removed files" at the top puts it back.'],
  ['Empty the holding folder.', 'Do this when you are sure. It can\'t be undone, and only then is the space free. OneToKeep never empties it by itself.'],
];
/** What waits in the holding folder until it is deleted or put back. */
let held = { files: 0, bytes: 0, full: 0, fullBytes: 0, days: 0, emptied: new Set(), delete: [], holding: [] };
async function countHeld() {
  try { const h = await get('/api/held'); held = { ...h, emptied: new Set(h.emptied.map(x => x.toLowerCase())) }; } catch (e) { return; }
  const n = held.files + held.full;
  $('back').hidden = !held.any;
  $('waits').hidden = !n; $('waits').textContent = num(n); $('waits').title = plural(n, 'file') + ' waiting in the holding folder';
}
const emptyText = () => 'Empty holding folder (' + plural(held.delete.reduce((s, x) => s + x.files, 0), 'file') + ')...';
/** Deletes every removed copy that passed its check, from all clean-ups, after one clear question. */
async function emptyHolding() {
  await countHeld();
  const n = held.delete.reduce((s, x) => s + x.files, 0), b = held.delete.reduce((s, x) => s + x.bytes, 0);
  if (!n) return msg(held.files ? 'These files still need their check first.' : 'There is nothing to delete.');
  const one = n === 1, wait = held.days ? (one ? 'It has' : 'The oldest have') + ' waited ' + plural(held.days, 'day') + '. ' : (one ? 'It was' : 'They were') + ' removed today, so look through your photos first if you are not sure. ';
  if (!await ask('Delete ' + plural(n, 'file') + ' (' + size(b) + ') from the holding folder for good? This cannot be undone.\n\n' + wait + (one ? 'It passed its check, and the copy you kept' : 'Each one passed its check, and its kept copy') + ' is ' + (held.days ? 'compared with it' : 'looked at') + ' once more right before.' + (held.days && held.bytes > 2e10 ? ' That can take hours, and you can stop at any time.' : '') + (held.files > n ? ' ' + num(held.files - n) + ' more still need their check and stay.' : '') + (held.full ? ' Full-length videos stay too. You delete those separately.' : ''), 'Delete for good')) return;
  if (await attempt(post('/api/delete/start', { runs: held.delete.map(x => ({ run: x.run, approval: x.approval })) }))) { asideUndo(); setMode('history'); await waitForMove(); }
}
/** Shown when the app opens, once removed copies have waited for 30 days. */
function reminder(w) {
  const p = panel(w, plural(held.files, 'removed copy has', 'removed copies have') + ' waited for ' + plural(held.days, 'day'), 'Did you miss anything? If not, you can empty the holding folder and free ' + size(held.bytes) + '. Nothing is ever deleted by itself.'), r = el('div', 'row');
  r.append(btn('Keep waiting', async () => { if (await attempt(post('/api/later'))) { held.remind = false; p.remove(); } }), btn('Look at them', () => setMode('history')), btn(emptyText(), emptyHolding, 'danger'));
  p.classList.add('note'); p.append(r);
}

/** The copy that stays for one that goes: on the same drive and chosen to keep, when there is one. */
const staysFor = i => {
  const g = group(i).filter(j => j !== i && S[j] !== 'r'), here = g.filter(j => near1(j, i));
  return (here.length ? here : g).sort((a, b) => (S[b] === 'k') - (S[a] === 'k') || D.files[a][R_] - D.files[b][R_])[0];
};
/** Everything marked for removal, by folder. A folder that goes completely is one entry, together with the folders inside it. */
let arranged = null; // which folder each file was listed under when the page opened, so nothing jumps to another place when one file is taken off
function goingFolders() {
  const root = new Map(), all = new Map(), was = arranged || { root: new Map(), at: new Map() };
  quickList().forEach(q => { if (q.ids.every(i => S[i] === 'r')) q.ids.forEach(i => root.set(D.files[i][F_], q.f)); });
  for (const ids of G.values()) for (const i of ids) {
    if (S[i] !== 'r') continue;
    const f = D.files[i][F_], r = was.root.get(f) ?? root.get(f) ?? f;
    if (!all.has(r)) all.set(r, { f: r, whole: true, ids: [], b: 0, folders: new Set() });
    const x = all.get(r);
    x.whole = x.whole && root.get(f) === r;
    x.ids.push(i); x.b += D.files[i][B_]; x.folders.add(f);
  }
  const names = new Intl.Collator(undefined, { numeric: true });
  for (const x of all.values()) x.ids.sort((a, b) => D.files[a][F_] - D.files[b][F_] || names.compare(D.files[a][N_], D.files[b][N_]));
  const list = [...all.values()].sort((a, b) => (was.at.get(a.f) ?? 1e9) - (was.at.get(b.f) ?? 1e9) || b.b - a.b);
  if (!arranged) arranged = { root: new Map(list.flatMap(x => [...x.folders].map(f => [f, x.f]))), at: new Map(list.map((x, i) => [x.f, i])) };
  return list;
}
function goingRow(x, only) {
  const r = el('article', 'item'), h = el('div', 'ih'), m = el('div', 'meta'), n = x.ids.length, total = [...x.folders].reduce((s, f) => s + (D.total[f] ?? 0), 0) || n, d = el('details'), l = el('div'), where = new Map(), to = movingMerges().includes(String(x.f)) ? targetOf(x.f) : null;
  x.ids.forEach(i => { const k = D.files[staysFor(i)][F_]; where.set(k, (where.get(k) || 0) + 1); });
  m.append(el('h3', '', short(D.folders[x.f])), el('div', '', plural(n, 'file') + ', ' + size(x.b) + '. ' + (x.whole ? 'Everything in this folder is also kept somewhere else.' : total > n ? to != null ? 'The other files here move to ' + short(D.folders[to]) + (D.files.some((f, i) => f[F_] === x.f && !gone.has(i) && staysInMerge(i)) ? ', except the copies you chose to leave.' : '.') : 'The other ' + (total - n === 1 ? 'file' : num(total - n) + ' files') + ' here ' + (total - n === 1 ? 'stays.' : 'stay.') : '')), el('div', 'why', D.folders[x.f]));
  h.append(placeTag(yearTag(el('span', 'xy'), [x.f]), x.f), m, btn(n === 1 ? 'Don\'t remove it' : 'Don\'t remove these', () => { const c = {}, m = {}; x.ids.forEach(i => c[i] = 'k'); x.folders.forEach(f => { if ((F[f] || {}).outcome === 'merge') m[f] = unmerged(f); }); decide(c, m); summary(true); msg('Kept. These files stay where they are.'); }));
  if (!only) h.append(btn(n === 1 ? 'Remove just this copy' : 'Remove just these ' + num(n), async e => { e.target.disabled = true; if (!await startPlan(await makePlan([...x.folders]))) summary(true); }));
  d.append(el('summary', '', n === 1 ? 'Show the file' : 'Show the files'), l);
  // A few pictures at once, and all of them when the folder is opened.
  const strip = el('div', 'strip'), fit = Math.min(6, n);
  sampleOf(x.ids, fit).forEach((i, k) => {
    const f = D.files[i], p = thumb(f[F_], f[N_]), rest = n > fit && k === fit - 1 ? n - fit + 1 : 0;
    p.title = f[N_]; p.onclick = () => rest ? d.open = true : view(groupsIn(x.ids), x.ids.indexOf(i));
    if (rest) { p.append(el('span', 'rest', '+' + num(rest))); p.setAttribute('aria-label', 'Show all ' + num(n) + ' files: ' + short(D.folders[x.f])); }
    strip.append(p);
  });
  const show = () => { strip.hidden = d.open; if (d.open) opened.add(x.f); else opened.delete(x.f); if (d.open && !l.childNodes.length) goingWall(l, x.ids, x.f, 'f' + x.f); };
  d.open = opened.has(x.f); if (d.open) show(); d.ontoggle = show;
  h.querySelectorAll('button').forEach(b => labelled(b, short(D.folders[x.f]))); d.firstChild.setAttribute('aria-label', d.firstChild.textContent + ': ' + short(D.folders[x.f]));
  r.append(h, strip, placesRow('Kept in', [...where].sort((a, b) => b[1] - a[1]), 3), d);
  return r;
}
/** Some of the files, spread over all of them. Photos and videos first, because they say the most. */
function sampleOf(ids, n) {
  const seen = ids.filter(i => ['photo', 'video'].includes(kind(D.files[i][N_]))), from = seen.length >= n ? seen : [...seen, ...ids.filter(i => !seen.includes(i))];
  return Array.from({ length: n }, (_, k) => from[seen.length >= n ? Math.floor(k * from.length / n) : k]);
}

// The files on the Clean up page, in three views. How many are shown and which folders are open stays the same when a choice changes.
const CLEAN = [['folders', 'By folder'], ['grid', 'Grid'], ['list', 'List']];
let cleanView = 'folders';
const opened = new Set(), shownNow = new Map();
const groupsIn = ids => ids.map(i => D.files[i][G_]);
/** Adds entries with a button for more. "key" remembers how many there were. */
function inParts(box, all, make, key, first, count) {
  const more = btn('', () => add(count)), end = el('div', 'row more');
  let n = 0;
  const add = k => { all.slice(n, n + k).forEach(x => box.append(make(x))); n += k; shownNow.set(key, n); end.hidden = n >= all.length; more.textContent = 'Show more (' + num(all.length - n) + ' left)'; };
  end.append(more); box.after(end); add(Math.max(first, shownNow.get(key) || 0));
}
/** Takes one file off the list. It counts as chosen to stay, like everywhere else. */
function dontRemove(i) {
  const b = labelled(btn('Don\'t remove', async () => { await toggle(i); await summary(true); msg('Kept. ' + D.files[i][N_] + ' stays where it is.'); }), D.files[i][N_] + ' in ' + short(D.folders[D.files[i][F_]]));
  b.dataset.one = i;
  return b;
}
function goingWall(parent, ids, root, key) {
  const box = el('div', 'wall');
  parent.append(box);
  inParts(box, ids, i => {
    const f = D.files[i], k = D.files[staysFor(i)], s = el('div', 'shot'), c = el('div', 'cap vc'), t = el('div'), p = picture(f[G_], () => view(groupsIn(ids), ids.indexOf(i)));
    p.setAttribute('aria-label', 'Compare ' + f[N_] + ' in ' + short(D.folders[f[F_]])); placeTag(p, f[F_], i);
    t.append(el('b', '', f[N_]), el('span', '', size(f[B_])));
    if (f[F_] !== root) t.append(el('span', '', 'In ' + short(D.folders[f[F_]])));
    t.append(el('span', '', 'Kept in ' + short(D.folders[k[F_]])));
    t.title = bare(D.folders[f[F_]]) + SEP + f[N_] + '\nKept copy: ' + bare(D.folders[k[F_]]) + SEP + k[N_];
    c.append(t, dontRemove(i)); s.append(p, c);
    return s;
  }, key, 60, 120);
}
function goingList(parent, ids) {
  const box = el('div', 'lines all');
  parent.append(box);
  inParts(box, ids, i => {
    const f = D.files[i], k = D.files[staysFor(i)], p = thumb(f[F_], f[N_]), r = line(f[N_], 'In ' + D.folders[f[F_]]), t = r.firstChild, open = () => view(groupsIn(ids), ids.indexOf(i));
    p.onclick = open; p.querySelectorAll('.play').forEach(x => x.remove());
    t.append(document.createElement('br'), el('span', '', 'Kept copy: ' + bare(D.folders[k[F_]]) + SEP + k[N_]));
    const does = el('div', 'row does');
    does.append(el('span', '', size(f[B_])), labelled(btn('Compare', open), f[N_]), dontRemove(i)); r.prepend(p); r.append(does);
    return r;
  }, 'list', 100, 200);
}
/** Everything that is marked for removal, in the view that was used last. */
function goingPart(w) {
  const all = goingFolders(), top = el('div', 'row pick'), text = el('p', 'count'), ways = el('div', 'seg'), body = el('div', 'going');
  const files = () => all.flatMap(x => x.ids);
  const draw_ = () => {
    body.textContent = '';
    [...ways.children].forEach((b, i) => b.setAttribute('aria-pressed', CLEAN[i][0] === cleanView));
    text.textContent = all.length === 1 ? 'From this folder:' : cleanView === 'folders' ? 'From ' + num(all.length) + ' folders, the largest first. For a small test, remove only one of them.' : 'From ' + num(all.length) + ' folders. Click a picture to compare its copies.';
    if (cleanView === 'grid') goingWall(body, files(), null, 'grid');
    else if (cleanView === 'list') goingList(body, files());
    else { const box = el('div'); body.append(box); inParts(box, all, x => goingRow(x, all.length === 1), 'folders', 10, 50); }
  };
  ways.setAttribute('role', 'group'); ways.setAttribute('aria-label', 'Ways to look at these files');
  CLEAN.forEach(([v, t]) => ways.append(btn(t, () => { if (v === cleanView) return; cleanView = v; look({ cleanView: v }); draw_(); })));
  top.append(text, ways); w.append(top, body); draw_();
}
/** Adds lines, 200 at a time. */
function longList(box, all, make) {
  const more = btn('', () => add());
  let n = 0;
  const add = () => { more.remove(); all.slice(n, n + 200).forEach(x => box.append(make(x))); n += 200; if (n < all.length) { more.textContent = 'Show more (' + num(all.length - n) + ' left)'; box.append(more); } };
  add();
}
// The app looks at every file before anything moves. One request at a time, because only the newest list can be started.
let planTurn = 0, planning = Promise.resolve();
function makePlan(only) {
  const turn = ++planTurn;
  return planning = planning.then(async () => { if (turn !== planTurn) return null; await saved(); return attempt(post('/api/plan', { scan: D.id, ...(only ? { only } : {}) })); });
}
async function startPlan(plan) {
  if (!plan) return false;
  if (!plan.ready && plan.trims.every(t => t.problem)) { msg('There is nothing to move. ' + ((plan.problems[0] || plan.trims[0] || {}).reason || '')); return false; }
  if (!await attempt(post('/api/move/start', { plan: plan.id }))) return false;
  asideUndo(); $('msg').hidden = true; waitForMove();
  return true;
}
async function summary(stay) {
  clearTimeout(moveTimer);
  const y = stay ? $('stream').scrollTop : 0, both = await attempt(Promise.all([get('/api/move'), countHeld()]));
  if (!both || mode !== 'sum') return;
  const [status] = both;
  if (status.running) return busyPanel(status);
  if (!stay) { shownNow.clear(); opened.clear(); arranged = null; }
  const ones = () => [...$('stream').querySelectorAll('[data-one]')], one = stay ? ones().indexOf(document.activeElement) : -1, filesAt = () => { const p = $('stream').querySelector('.pick'); return p ? p.offsetTop : 0; }, before = filesAt();
  const w = sheet();
  if (status.message) panel(w, 'The last task did not finish', status.message);
  let marked = 0, bytes = 0, open = 0, kept = 0;
  for (const [g, ids] of G) { open += openCount(g); for (const i of ids) if (S[i] === 'r') { marked++; bytes += D.files[i][B_]; } else if (S[i] === 'k' && D.files[i][R_] === EXTRA) kept++; }
  const merges = movingMerges().length, movers = merges || Object.keys(F).some(f => Object.entries(F[f].home || {}).some(([i, h]) => h >= 0 && D.files[i] && D.files[i][F_] === +f)), trims = Object.keys(T).filter(g => G.has(+g)).length, any = marked || movers || trims;
  const p = hero(w, marked ? plural(marked, 'copy', 'copies') + ' to remove' : movers ? 'Files are ready for their new folder' : any ? plural(trims, 'video') + ' ready to trim' : 'Nothing is marked for removal yet',
    any ? (marked ? (marked === 1 ? 'It takes up ' + size(bytes) + ' and moves' : 'They take up ' + size(bytes) + ' and move') + ' to a holding folder, which works like a recycle bin. One copy of every file stays. ' : '') + (merges ? plural(merges, 'folder') + ' will be merged into another folder. ' : '') + (trims ? plural(trims, 'video') + ' will be trimmed, and the full ' + (trims === 1 ? 'one goes' : 'ones go') + ' to the holding folder. ' : '')
      : 'Use the suggestions, or select Remove on the copies you don\'t need. A few are enough for a first try.');
  const r = el('div', 'row'), more = el('div');
  p.append(r);
  if (any) {
    const go = btn(marked ? 'Remove ' + plural(marked, 'copy', 'copies') : 'Start', null, 'main big'), note = el('span', 'path', 'Nothing has moved yet. Making sure that every file is still in its place...');
    go.disabled = true; r.append(go, note);
    if (bytes > 2e10) p.append(el('p', 'path', 'Every copy is compared with the one you keep. For this much, that can take hours. You can stop at any time and carry on later.'));
    const mine = [...M].filter(i => S[i] === 'r').length;
    if (mine) { const q = el('div', 'row'); q.append(el('span', 'path', 'The suggestions marked ' + (mine === marked ? 'all of them.' : num(mine) + ' of them.')), btn('Clear suggested marks', () => { const c = {}; M.forEach(i => c[i] = ''); decide(c); summary(); msg('Cleared. What you chose by hand is still there.'); })); p.append(q); }
    makePlan().then(plan => {
      if (!go.isConnected) return;
      if (!plan) { note.textContent = 'The list could not be checked.'; r.append(btn('Try again', () => summary())); return; }
      readyToGo(plan, go, note, more);
    });
  } else {
    if (open) r.append(btn(allText(open), useAll, 'main big'));
    r.append(btn('Choose copies', () => setMode(lastView), open ? '' : 'main big'));
  }
  if (any && kept) p.append(el('p', 'path', plural(kept, 'suggested copy stays', 'suggested copies stay') + ', because of what you chose.'));
  if (any && open) p.append(el('p', 'path', num(open) + (open === 1 ? ' suggestion is' : ' suggestions are') + ' not decided yet. Those copies are not removed, and you can go on with them later.'));
  if (marked) goingPart(w);
  w.append(more);
  const homeless = homelessCount();
  if (homeless) {
    const n = panel(w, plural(homeless, 'file') + ' you are keeping ' + (homeless === 1 ? 'is' : 'are') + ' still in a temporary folder', 'All of their copies are in folders such as "New folder" or "Downloads". Don\'t empty those folders yourself, because that would remove the only copy.'), q = el('div', 'row');
    q.append(btn('Choose their folders', () => setMode('home'))); n.classList.add('note'); n.append(q);
  }
  if (held.files + held.full) {
    const n = panel(w, plural(held.files + held.full, 'file') + ' waiting in the holding folder', size(held.bytes + held.fullBytes) + ' is still in use there. The space is free once you empty it.'), q = el('div', 'row');
    q.append(btn('Look at them', () => setMode('history'))); if (held.delete.length) q.append(btn(emptyText(), emptyHolding)); n.classList.add('note'); n.append(q);
  }
  const m = el('details', 'panel again'), steps = el('ol', 'steps');
  STEPS.forEach(([a, b]) => { const l = el('li'); l.append(el('b', '', a + ' '), b); steps.append(l); });
  m.append(el('summary', '', 'How removing works'), steps, el('p', 'path', 'Folders that end up empty are removed too. If you trim a video, the full one also waits in the holding folder.')); w.append(m);
  if (y) $('stream').scrollTop = y + (before && filesAt() ? filesAt() - before : 0); // the text above the files can get longer or shorter
  if (one >= 0) { const l = ones(); if (l.length) focusOn(l[Math.min(one, l.length - 1)]); }
}
const cap = s => s.charAt(0).toUpperCase() + s.slice(1);
/** Everything was looked at: the button works now, and says exactly what it will do. */
function readyToGo(plan, go, note, more) {
  const cuts = plan.trims.filter(t => !t.problem), poor = plan.trims.filter(t => t.problem), extra = plan.ready - plan.places;
  if (plan.ready + cuts.length) {
    go.textContent = cap([extra ? 'remove ' + plural(extra, 'copy', 'copies') : '', plan.places ? 'move ' + plural(plan.places, 'file') : '', cuts.length ? 'trim ' + plural(cuts.length, 'video') : ''].filter(Boolean).join(', '));
    note.textContent = 'Nothing has moved yet. You can put everything back later, and nothing is deleted for good.';
    go.disabled = false; go.onclick = async () => { go.disabled = true; if (!await startPlan(plan)) summary(); };
  } else { go.hidden = true; note.textContent = 'There is nothing to move.' + (plan.problems.length + poor.length ? ' The reasons are at the end of this page.' : ''); }
  const lines = (title, all, make) => { if (!all.length) return; const l = el('div', 'lines'), p = panel(more, title + ' (' + num(all.length) + ')'); longList(l, all, make); p.append(l); };
  lines('Files that get a new place', plan.placed, m => line(m.from, 'Goes to: ' + m.to));
  lines('Videos to trim', cuts, t => line(t.path, 'Keeps ' + part(t) + ' of ' + clockAt(t.length) + '. From ' + size(t.size) + ' to ' + size(t.newSize)));
  lines('Videos that can\'t be trimmed', poor, t => line(t.path, t.problem));
  lines('Left alone', plan.problems, x => line(x.from, x.reason));
}
const TASKS = { move: 'Moving files', check: 'Checking every file against the copy that stayed', trim: 'Trimming videos', delete: 'Deleting files that passed the check', restore: 'Putting files back' };
const shareOf = q => q ? q.bytesTotal ? q.bytesDone / q.bytesTotal : q.done / Math.max(1, q.total) : 0;
function busyPanel(s) {
  const q = s.progress;
  if (!board || board.kind !== s.kind || !board.box.isConnected) {
    const w = sheet(), p = hero(w, TASKS[s.kind] || 'Working', ''), bar = bigBar(TASKS[s.kind] || 'Working'), r = el('div', 'row'), helper = el('div', 'track2');
    helper.setAttribute('aria-hidden', 'true'); helper.append(el('div', 'sq ' + (s.kind === 'check' ? 'dig on' : s.kind === 'delete' ? 'rest' : 'carry')));
    r.append(btn('Stop', () => attempt(post('/api/move/stop'))), el('span', 'path', s.kind === 'check' || s.kind === 'move' || s.kind === 'trim' ? 'You can stop and carry on later. Nothing is deleted.' : 'You can stop at any time.'));
    p.append(helper, bar.track, r);
    board = { kind: s.kind, box: w, text: p.querySelector('.lead'), bar };
  }
  board.text.textContent = q ? num(q.done) + ' of ' + num(q.total) + (q.bytesTotal ? ', ' + size(q.bytesDone) + ' of ' + size(q.bytesTotal) : '') + '. ' + q.current : 'Starting';
  board.bar.set(shareOf(q));
  clearTimeout(moveTimer);
  moveTimer = setTimeout(waitForMove, 400);
}
/** Follows a task to its end, also one that was finished before this could ask. */
async function waitForMove() {
  clearTimeout(moveTimer);
  const s = await attempt(get('/api/move'));
  if (!s) { moveTimer = setTimeout(waitForMove, 3000); return; }
  if (s.running) {
    if (mode === 'sum' || mode === 'history') busyPanel(s);
    else { $('sv').textContent = ({ move: 'Moving ', check: 'Checking ', trim: 'Trimming ', delete: 'Deleting ', restore: 'Returning ' }[s.kind] || '') + Math.round(shareOf(s.progress) * 100) + '%'; moveTimer = setTimeout(waitForMove, 1000); }
    return;
  }
  $('sv').textContent = '';
  await load(); paintTabs(); await countHeld();
  justDone = s.message ? null : s.result;
  setMode(mode === 'sum' ? 'history' : mode);
  if (s.message) msg(s.message); else if (s.result && mode !== 'history') msg(tell(s.result));
}
function tell(r) {
  const out = [], m = r.move, c = r.check, d = r.delete, b = r.restore, t = r.trim;
  if (m && (m.moved || m.skipped || !t)) out.push(plural(m.moved, 'file') + ' moved' + (m.skipped ? ', ' + num(m.skipped) + ' left alone' : ''));
  if (t) out.push(plural(t.trimmed, 'video') + ' trimmed, ' + size(t.saved) + ' smaller' + (t.problems.length ? '. ' + num(t.problems.length) + ' not trimmed: ' + t.problems[0].reason : ''));
  if (c) {
    if (c.confirmed) out.push(plural(c.confirmed, 'file') + ' passed the check');
    if (c.putBack) out.push(num(c.putBack) + ' went back, because no identical copy was found');
    if (c.waiting) out.push(num(c.waiting) + ' could not be checked yet');
    if (c.foldersRemoved) out.push(plural(c.foldersRemoved, 'empty folder') + ' removed');
  }
  if (d) out.push(plural(d.deleted, 'file') + ' deleted, ' + size(d.bytes) + ' freed' + (d.problems.length ? '. ' + num(d.problems.length) + ' not deleted: ' + d.problems[0].reason : ''));
  if (b) out.push(plural(b.restored, 'file') + ' put back' + (b.renamed ? ', ' + num(b.renamed) + ' under a new name because something else was in the way' : '') + (b.problems.length ? '. ' + num(b.problems.length) + ' could not be put back: ' + b.problems[0].reason : ''));
  if ([m, c, d, t].some(x => x && x.stopped)) out.push('Stopped before the end');
  return out.join('. ').replace(/\.+$/, '') + '.';
}

// ---- Removed files: every clean-up, the proof, the way back, and deleting last ----
let justDone = null; // what the last task did, shown at the top until the person goes somewhere else
/** The result of the last task or the state of the holding folder, with the few things that make sense next. */
function historyTop(w, shown, start) {
  const r = justDone, c = r && r.check, n = c ? c.confirmed : 0, word = r && [r.move, r.check, r.delete, r.trim].some(x => x && x.stopped) ? 'Stopped. ' : 'Done. ', q = el('div', 'row');
  const title = r && r.move && n ? word + plural(n, 'copy', 'copies') + ' removed' : r && r.move && r.move.moved && !c.waiting && !c.putBack ? word + plural(r.move.moved, 'file') + ' moved' : r && r.delete ? word + plural(r.delete.deleted, 'file') + ' deleted' : r && r.restore ? word + plural(r.restore.restored, 'file') + ' put back' : held.files ? plural(held.files, 'removed copy is', 'removed copies are') + ' waiting' : 'The holding folder is empty';
  const p = hero(w, title, held.files ? (shown.some(x => x.places) ? 'Nothing is deleted yet. The removed copies are' : 'The copies you kept are still where they were. The removed ones are') + ' in the holding folder, and ' + size(held.bytes) + ' becomes free when you empty it.' : held.full ? 'Only full-length originals of trimmed videos are waiting.' : 'Every clean-up stays listed here.');
  if (r && word + tell(r) !== title + '.') p.append(el('p', 'path', tell(r)));
  let marked = 0, open = 0;
  for (const ids of G.values()) for (const i of ids) if (S[i] === 'r') marked++; else if (!S[i] && D.files[i][R_] === EXTRA) open++;
  if (r && marked) q.append(btn('Remove the other ' + plural(marked, 'copy', 'copies'), () => setMode('sum'), 'main'));
  else if (r && open) q.append(btn('Go on choosing', () => setMode(lastView), 'main'));
  const run = r && r.move && shown.find(x => x.id === r.move.runId);
  if (run && run.canUndo) q.append(putBack(run, start));
  q.append(...openHolding(held.holding));
  if (held.delete.length) q.append(btn(emptyText(), emptyHolding));
  if (q.childNodes.length) p.append(q);
}
/** One button for each holding folder. There is one on every drive that something was removed from. */
const openHolding = folders => folders.map(f => { const b = btn(folders.length > 1 ? 'Open ' + (MAC ? driveOf(f).split(SEP).pop() || 'startup disk' : f.slice(0, 2)) + ' in ' + FINDER : 'Open in ' + FINDER, () => attempt(post('/api/holding/open', { path: f }))); b.title = f + '. To put something back, use this page, so that it goes to its old place.'; return b; });
const putBack = (run, start) => { const n = run.held + run.places + run.fullVideos, t = n > 1 ? 'Put these ' + num(n) + ' back' : 'Put it back'; return btn(t, async () => { if (await ask('Put everything from this clean-up back where it was?', t)) start('/api/restore', { run: run.id, items: null }); }); };
async function history_() {
  clearTimeout(moveTimer);
  const both = await attempt(Promise.all([get('/api/history'), get('/api/move'), countHeld()]));
  if (!both || mode !== 'history') return;
  const [runs, status] = both, shown = runs.filter(r => r.items.length || r.skipped.length);
  if (status.running) return busyPanel(status);
  const w = sheet();
  if (!shown.length) { hero(w, 'Nothing has been moved yet', 'Every clean-up will be listed here, with a button to put the files back.'); return; }
  const start = async (url, body) => { if (await attempt(post(url, body))) { asideUndo(); waitForMove(); } };
  historyTop(w, shown, start);
  shown.forEach(run => {
    const p = panel(w, 'Clean-up of ' + run.started), g = el('div', 'stats'), r = el('div', 'row'), open = run.held - run.isChecked;
    if (run.held) p.append(el('p', '', open ? plural(open, 'file') + ' in the holding folder still ' + (open === 1 ? 'needs' : 'need') + ' the check against the copy that stayed.' : plural(run.held, 'copy is', 'copies are') + ' removed and ' + (run.held === 1 ? 'waits' : 'wait') + ' in the holding folder. The ' + (run.held === 1 ? 'copy' : 'copies') + ' you kept ' + (run.held === 1 ? 'was' : 'were') + ' compared with ' + (run.held === 1 ? 'it and is' : 'them and are') + ' identical.'));
    if (open) g.append(stat('in the holding folder, ' + size(run.heldBytes), num(run.held)), stat('of them passed the check', num(run.isChecked)));
    if (run.fullVideos) { p.append(el('p', '', plural(run.fullVideos, 'full-length video') + (run.fullVideos === 1 ? ' waits' : ' wait') + ' in the holding folder. The trimmed ' + (run.fullVideos === 1 ? 'one is' : 'ones are') + ' in place.')); g.append(stat('full-length videos, ' + size(run.fullBytes), num(run.fullVideos))); }
    if (run.fullDeleted) g.append(stat('full-length videos deleted', num(run.fullDeleted)));
    if (run.places) g.append(stat('moved to a new folder', num(run.places)));
    if (run.folders) g.append(stat(run.folders === 1 ? 'empty folder removed' : 'empty folders removed', num(run.folders)));
    if (run.deleted) g.append(stat('deleted, ' + size(run.deletedBytes) + ' freed', num(run.deleted)));
    if (run.restored) g.append(stat('put back', num(run.restored)));
    if (run.skippedCount) g.append(stat('left alone', num(run.skippedCount)));
    if (open) r.append(btn('Check ' + plural(open, 'file'), () => start('/api/check/start', { run: run.id }), 'main'));
    const over = (run.deleted || run.fullDeleted) && !run.held && !run.fullVideos && !run.places; // all of it was deleted
    const onTop = justDone && justDone.move && justDone.move.runId === run.id; // its button is already at the top
    if (run.canUndo && !over && !onTop) r.append(putBack(run, start));
    if (r.childNodes.length) p.append(r);
    if (g.childNodes.length) p.append(g);
    const d = el('details'), l = el('div', 'lines');
    d.append(el('summary', '', 'Show the files'), l);
    d.ontoggle = () => {
      if (!d.open || l.childNodes.length) return;
      run.items.forEach(i => l.append(line(i.from, itemText(i), i.state === 'Held' && i.kind !== 'Folder' ? labelled(btn('Put back', () => start('/api/restore', { run: run.id, items: [i.number] })), i.from) : null)));
      if (run.itemCount > run.items.length) l.append(line('and ' + num(run.itemCount - run.items.length) + ' more'));
      run.skipped.forEach(i => l.append(line(i.path, 'Left alone: ' + i.reason)));
    };
    p.append(d);
    if (run.holding.length) { const h = el('div', 'row'); h.append(el('span', 'path', 'Holding folder: ' + run.holding.join(', ')), ...(onTop ? [] : openHolding(run.holding))); p.append(h); }
    if (run.fullVideos) {
      const z = el('div', 'later'), q = el('div', 'row');
      q.append(btn('Delete ' + plural(run.fullVideos, 'full-length video') + '...', async () => {
        if (await ask('Delete ' + plural(run.fullVideos, 'full-length video') + ' (' + size(run.fullBytes) + ') for good? This cannot be undone.\n\nThe parts you cut away are not saved anywhere else on this list. The trimmed ' + (run.fullVideos === 1 ? 'video stays' : 'videos stay') + '.', 'Delete for good')) start('/api/delete/start', { runs: [{ run: run.id, approval: run.fullApproval }] });
      }, 'danger'));
      z.append(el('h4', '', 'Trimmed videos: watch them first'), el('p', 'path', 'The parts you cut away are only in these full-length videos. Deleting them makes the trims final and saves ' + size(run.fullSaved) + '.'), q); p.append(z);
    }
  });
}
function itemText(i) {
  const folder = i.kind === 'Folder';
  if (i.state === 'Restored') return 'Put back' + (i.restoredTo !== i.from ? ' as ' + i.restoredTo : '');
  if (i.kind === 'FullVideo') return i.state === 'Deleted' ? 'Trimmed. The full-length video was deleted' : 'Trimmed. The full-length video is in ' + i.held;
  if (i.state === 'Deleted') return 'Deleted. Kept copy: ' + i.keptCopy;
  if (i.state === 'Missing') return folder ? 'Removed' : 'No longer there';
  if (i.state === 'Unclear') return 'Unclear. Plug in the drive and start the app again.';
  if (folder) return 'Empty folder, removed';
  if (i.kind === 'Place') return 'Moved to ' + i.held;
  return (i.kind === 'Leftover' ? 'Left over in an empty folder. ' : i.isChecked ? 'Passed the check. Kept copy: ' + i.keptCopy + '. ' : 'Not checked yet. ') + 'In ' + i.held;
}

// ---- Suggestion rules: every change is saved right away ----
async function rules() {
  const s = await attempt(get('/api/settings'));
  if (!s || mode !== 'rules') return;
  const w = sheet(), lines = t => t.value.split('\n');
  const save = async () => {
    const done = await attempt(post('/api/settings', { ...s, preferredFolders: lines(preferred), temporaryWords: lines(words), otherDrivesAreBackups: backups.checked, useListSuggestions: own ? own.checked : s.useListSuggestions, skipFolderNames: lines(skip), skipSystemFolders: system.checked }));
    if (done) { await load(); paintTabs(); msg('Saved. Suggestions are updated. Your choices did not change.'); }
  };
  const area = (p, label, value, rows) => { const t = el('textarea'); t.rows = rows; t.value = value.join('\n'); t.setAttribute('aria-label', label); t.spellcheck = false; t.onchange = save; p.append(t); return t; };
  const check = (p, label, value) => { const l = el('label', 'line'), c = el('input'); c.type = 'checkbox'; c.checked = value; c.onchange = save; l.append(c, ' ' + label); p.append(l); return c; };
  let own = null;
  hero(w, 'Suggestion rules', 'These decide which copy is suggested. They never change what you already chose, and every change here is saved right away.');
  if (D && D.imported) own = check(panel(w, 'This list came with suggestions', 'They were worked out when the list was made. Untick this to use the rules below instead.'), 'Use the suggestions that came with this list', s.useListSuggestions);
  const p1 = panel(w, 'Folders to keep', 'Copies in these folders are suggested for keeping. One folder per line, the most important first.'), preferred = area(p1, 'Folders to keep', s.preferredFolders, 4);
  const p2 = panel(w, 'Words for temporary folders', 'A copy in a folder with one of these words in its path is the first one suggested for removal. One word or phrase per line.'), words = area(p2, 'Words for temporary folders', s.temporaryWords, 6);
  const p3 = panel(w, 'Backups', 'Copies on another drive are usually a backup, so one copy on each drive gets the label "suggested backup" and not a suggestion to remove it. You always see it, and can remove it yourself.'), backups = check(p3, 'Treat copies on different drives as backups', s.otherDrivesAreBackups);
  const p4 = panel(w, 'Skip while searching', 'Folders with these names are not looked into. One name per line. Used from the next search.'), skip = area(p4, 'Folder names to skip', s.skipFolderNames, 5), system = check(p4, MAC ? 'Skip macOS, programs and hidden folders (recommended)' : 'Skip Windows, program folders and system files (recommended)', s.skipSystemFolders);
}

// ---- Light or dark ----
const ICON = {
  sun: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" aria-hidden="true"><circle cx="12" cy="12" r="4.2"/><path d="M12 2.5v2.2M12 19.3v2.2M2.5 12h2.2M19.3 12h2.2M5.3 5.3l1.5 1.5M17.2 17.2l1.5 1.5M5.3 18.7l1.5-1.5M17.2 6.8l1.5-1.5"/></svg>',
  moon: '<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round" aria-hidden="true"><path d="M20 14.2A8.3 8.3 0 0 1 9.8 4a8.3 8.3 0 1 0 10.2 10.2z"/></svg>',
};
const look = change => post('/api/look', change).catch(() => { });
function themeLabel() { const l = document.documentElement.classList.contains('light'), b = $('theme'); b.innerHTML = l ? ICON.moon : ICON.sun; b.append(l ? 'Dark mode' : 'Light mode'); }
$('theme').onclick = () => { look({ theme: document.documentElement.classList.toggle('light') ? 'light' : 'dark' }); themeLabel(); };
themeLabel();

// ---- Views ----
const VIEWS = {
  scan: scanView, rows: stream, gallery: stream, folders: () => { list(); detail(); }, easy: quickView, home: homeView, sum: summary, history: history_, rules,
};
const CHOOSE = ['easy', 'folders', 'rows', 'gallery', 'home'], NEEDS_SCAN = [...CHOOSE, 'sum'];
/** Three steps at the top. The views of the same copies sit together under step 2. */
function paintTabs() {
  const step = mode === 'scan' ? 'scan' : mode === 'sum' ? 'sum' : CHOOSE.includes(mode) ? 'choose' : '';
  document.querySelectorAll('#tabs button').forEach(b => { b.setAttribute('aria-pressed', b.dataset.v === step); b.disabled = !D && b.dataset.v !== 'scan'; b.title = b.disabled ? 'Find copies first, or open a list' : ''; });
  document.querySelectorAll('#views [data-v], #morebox [data-v]').forEach(b => b.setAttribute('aria-pressed', b.dataset.v === mode));
  const other = document.querySelector('#morebox [data-v="' + mode + '"]');
  $('more').setAttribute('aria-pressed', !!other); $('more').textContent = other ? other.firstChild.textContent : 'More';
  $('back').setAttribute('aria-pressed', mode === 'history'); $('views').hidden = step !== 'choose'; $('saveList').disabled = !D;
  counts();
}
function refresh() {
  if (mode === 'folders') { list(); detail(); }
  else if (mode === 'sum') summary(true);
  else if (mode === 'easy' || mode === 'home') made.forEach(paint => paint());
  else if (mode === 'scan') scanView();
  else if (mode === 'history' || mode === 'rules') { }
  else { const same = new Set([...dirty].map(sigOf)); same.delete(''); made.forEach((paint, g) => { if (dirty.has(g) || same.has(sigOf(g))) paint(); }); }
  dirty.clear();
  if ($('xp').open) xdraw();
}
function setMode(m) {
  hush();
  if (m !== mode && peeked && firstFolder == null && !(m === 'folders' && cur && cur.f === peeked.x)) endPeek();
  remember(); shownMode = '';
  mode = !VIEWS[m] || (!D && NEEDS_SCAN.includes(m)) ? 'scan' : m;
  if (CHOOSE.includes(mode)) lastView = mode;
  if (mode !== 'history') justDone = null;
  paintTabs();
  const folders = mode === 'folders', cards = mode === 'rows' || mode === 'gallery', byFolder = mode === 'easy' || mode === 'home';
  document.querySelector('aside').hidden = $('detail').hidden = !folders;
  $('stream').hidden = folders;
  $('tools').hidden = !folders && !cards && !byFolder;
  $('types').hidden = $('sort').hidden = !cards;
  $('single').hidden = byFolder;
  if ($('both')) { $('both').disabled = $('both').hidden = byFolder; if (byFolder && $('step').value === 'both') $('step').value = ''; }
  if (eye) eye.disconnect();
  VIEWS[mode]();
}
const apply = () => { spots.delete(mode); shownMode = ''; shownList = 150; if (mode === 'folders') { $('list').scrollTop = 0; list(); } else VIEWS[mode](); };
/** Clicking the page that is already open leaves it exactly as it is. */
const open = m => { if (m !== mode || (m !== 'folders' && !$('stream').childElementCount)) setMode(m); };
document.querySelectorAll('#tabs button').forEach(b => b.onclick = () => open(b.dataset.v === 'choose' ? lastView : b.dataset.v));
document.querySelectorAll('#views [data-v], #morebox [data-v]').forEach(b => b.onclick = () => { $('morebox').hidePopover(); open(b.dataset.v); look({ view: mode }); });
$('single').addEventListener('click', () => $('morebox').hidePopover());
$('back').onclick = () => open('history');
$('next3').onclick = () => open('sum');
/** Shows the version and where the app keeps its own files, and clears the previews. */
async function about() {
  const s = await attempt(get('/api/storage'));
  if (!s) return;
  const a = await ask('OneToKeep ' + s.version + '\n\nIt keeps your list, choices and move log on this computer, in:\n' + s.folder + '\n\n' + (s.previews ? 'Previews of your photos and videos use ' + size(s.previews) + ' of that. You can delete them at any time, and they are made again when needed. Your own files and your choices stay as they are.' : 'There are no saved previews.'), 'Open that folder', s.previews ? 'Delete previews' : '');
  if (a === 'yes') attempt(post('/api/storage/open'));
  else if (a === 'rest' && await attempt(post('/api/storage/clear'))) msg('Previews deleted: ' + size(s.previews) + '.');
}
const gear = run => () => { $('gearbox').hidePopover(); run(); };
$('rules').onclick = gear(() => setMode('rules')); $('openList').onclick = gear(openList); $('saveList').onclick = gear(saveList); $('about').onclick = gear(about);
for (const [box, by] of [['gearbox', 'gear'], ['morebox', 'more']]) $(box).ontoggle = e => { if (e.newState !== 'open') return; const r = $(by).getBoundingClientRect(), b = $(box); b.style.left = Math.max(10, Math.min(by === 'gear' ? r.right - b.offsetWidth : r.left, innerWidth - b.offsetWidth - 10)) + 'px'; b.style.top = r.bottom + 8 + 'px'; };
[['', 'All'], ['photo', 'Photos'], ['video', 'Videos'], ['audio', 'Music'], ['doc', 'Documents'], ['mac', 'Mac files']].forEach(([v, t]) => {
  const b = btn(t, () => { type = v; [...$('types').children].forEach(c => c.setAttribute('aria-pressed', c === b)); apply(); });
  b.dataset.t = v; b.setAttribute('aria-pressed', v === ''); $('types').append(b);
});
let typing;
$('q').oninput = () => { clearTimeout(typing); typing = setTimeout(apply, 250); };
$('step').onchange = $('hide').onchange = $('sort').onchange = apply;

(async () => {
  let scan, settings, move;
  try { scan = await load(); [settings, move] = await Promise.all([get('/api/settings'), get('/api/move')]); }
  catch (e) { fail('OneToKeep did not answer. Close its window and start it again.'); return; }
  lastView = CHOOSE.includes(settings.view) ? settings.view : D && quickList().length ? 'easy' : 'rows';
  if (CLEAN.some(([v]) => v === settings.cleanView)) cleanView = settings.cleanView;
  if (Object.keys(S).length) $('hide').checked = true;
  await countHeld();
  setMode(move.running ? 'history' : 'scan');
  if (scan.running && mode !== 'scan') watchScan();
})();
