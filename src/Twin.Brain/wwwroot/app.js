'use strict';
// Twin desktop UI. Plain JavaScript, no dependencies. Everything that comes from the server is put in the page as
// text (never as HTML), so a reply or an imported text cannot inject markup.

const $ = (id) => document.getElementById(id);

/* ---------- i18n: English is the default; each language is a JSON dictionary in /i18n ---------- */
const LANGS = { en: 'English', it: 'Italiano', es: 'Español', fr: 'Français', de: 'Deutsch' };
let lang = localStorage.getItem('twin.lang');
const hadLangChoice = !!lang; // before boot stores the default
if (!LANGS[lang]) lang = 'en';
let dict = {}; let fallback = {};
const t = (key, params) => String((dict[key] ?? fallback[key] ?? key)).replace(/\{(\w+)\}/g, (m, k) => (params && k in params ? params[k] : m));
async function loadDict(l) { const r = await fetch(`/i18n/${l}.json`); if (!r.ok) throw new Error('i18n ' + l); return r.json(); }
function applyI18n() {
  document.documentElement.lang = lang;
  document.querySelectorAll('[data-i18n]').forEach((el) => { el.textContent = t(el.dataset.i18n); });
  document.querySelectorAll('[data-i18n-placeholder]').forEach((el) => { el.placeholder = t(el.dataset.i18nPlaceholder); });
  document.querySelectorAll('[data-i18n-title]').forEach((el) => { el.title = t(el.dataset.i18nTitle); });
  document.querySelectorAll('[data-i18n-aria]').forEach((el) => { el.setAttribute('aria-label', t(el.dataset.i18nAria)); });
  document.querySelectorAll('.lang-select').forEach((s) => { s.value = lang; });
}
async function setLang(l) {
  lang = LANGS[l] ? l : 'en'; localStorage.setItem('twin.lang', lang);
  dict = lang === 'en' ? fallback : await loadDict(lang).catch(() => fallback);
  applyI18n();
}
const store = () => (localStorage.getItem('twin.key') ? localStorage : sessionStorage);
const getKey = () => localStorage.getItem('twin.key') || sessionStorage.getItem('twin.key') || '';

function h(tag, attrs, ...children) {
  const el = document.createElement(tag);
  for (const [k, v] of Object.entries(attrs || {})) {
    if (k === 'class') el.className = v;
    else if (k.startsWith('on')) el.addEventListener(k.slice(2), v);
    else if (v !== false && v != null) el.setAttribute(k, v === true ? '' : v);
  }
  for (const c of children.flat()) if (c != null) el.append(c);
  return el;
}

/* For screen readers: says a text once. The chat itself is not a live region, because it changes at every word of a reply. */
function say(text) { $('said').textContent = text; }
/* When the focused button goes away the browser drops the focus: put it here, unless the user already moved on. */
function keepFocus(el) { if (document.activeElement === document.body || !document.activeElement) el.focus(); }

let toastTimer;
function toast(text, bad) {
  const t = $('toast');
  t.textContent = text; t.className = 'toast' + (bad ? ' bad' : ''); t.hidden = false; say(text);
  clearTimeout(toastTimer); toastTimer = setTimeout(() => { t.hidden = true; }, 3800);
}

class AuthError extends Error {}

async function api(path, { method = 'GET', body, raw, bytes } = {}) {
  const res = await fetch('/api' + path, {
    method,
    headers: { 'X-Twin-Key': getKey(), ...(body !== undefined ? { 'Content-Type': 'application/json' } : bytes ? { 'Content-Type': 'application/octet-stream' } : {}) },
    body: body !== undefined ? JSON.stringify(body) : bytes,
  });
  if (res.status === 429) { showLock(t('lock.throttled', { s: res.headers.get('Retry-After') || '60' })); throw new AuthError(); }
  if (res.status === 401) { showLock(t('lock.invalid')); throw new AuthError(); }
  if (!res.ok) {
    let msg = t('err.http', { status: res.status }); let data;
    try {
      const p = data = await res.json();
      msg = (p.errors && Object.values(p.errors).flat().join(' ')) || p.detail || p.title || msg;
    } catch { /* not JSON */ }
    const ref = res.status >= 500 && res.headers.get('X-Request-Id');
    throw Object.assign(new Error(ref ? msg + ' ' + t('err.ref', { id: ref }) : msg), { data });
  }
  if (raw) return res.text();
  return res.status === 204 || res.status === 202 && !res.headers.get('content-type') ? null : res.json();
}

/* ---------- lock ---------- */
function showLock(error) {
  $('app').hidden = true; $('lock').hidden = false;
  const e = $('lock-error'); e.hidden = !error; e.textContent = error || '';
  $('key').focus();
}

/* The key is typed once: it is swapped for a token of this device, which can be revoked from the Status view. */
const deviceLabel = () => {
  const ua = navigator.userAgent;
  const os = /Windows/.test(ua) ? 'Windows' : /Android/.test(ua) ? 'Android' : /iPhone|iPad/.test(ua) ? 'iOS' : /Mac/.test(ua) ? 'macOS' : /Linux/.test(ua) ? 'Linux' : 'Device';
  const browser = /Edg\//.test(ua) ? 'Edge' : /Chrome\//.test(ua) ? 'Chrome' : /Firefox\//.test(ua) ? 'Firefox' : /Safari\//.test(ua) ? 'Safari' : 'Browser';
  return `${browser} on ${os}`;
};
let currentSessionId = null;

$('lock-form').addEventListener('submit', async (ev) => {
  ev.preventDefault();
  localStorage.removeItem('twin.key'); sessionStorage.removeItem('twin.key');
  const store = $('remember').checked ? localStorage : sessionStorage;
  store.setItem('twin.key', $('key').value.trim());
  $('key').value = '';
  try {
    const session = await api('/auth/sessions', { method: 'POST', body: { label: deviceLabel() } });
    store.setItem('twin.key', session.token); // from now on this device holds a token, not the key
  } catch (e) {
    if (e instanceof AuthError) return;
    // A server without sessions: the key itself still works.
  }
  await enter();
});

$('logout').addEventListener('click', async () => {
  try { if (currentSessionId) await api(`/auth/sessions/${currentSessionId}`, { method: 'DELETE' }); } catch { /* signing out must not fail */ }
  currentSessionId = null;
  localStorage.removeItem('twin.key'); sessionStorage.removeItem('twin.key');
  conversationId = null; $('log').replaceChildren(); showLock();
});

/* The language chosen anywhere is stored in the Brain: a browser that never chose one follows it. */
async function adoptServerLanguage() {
  if (hadLangChoice) return;
  try {
    const { language } = await api('/settings/language');
    if (LANGS[language] && language !== lang) { await setLang(language); applyI18n(); }
  } catch { /* the browser's own default stays */ }
}
async function enter() {
  try {
    await api('/persona/'); // any authenticated call proves the key
    currentSessionId = (await api('/auth/sessions').catch(() => ({}))).current || null;
  } catch (e) {
    if (!(e instanceof AuthError)) showLock(t('lock.down', { msg: e.message }));
    return;
  }
  await adoptServerLanguage();
  $('lock').hidden = true; $('app').hidden = false;
  show('chat'); renderEmptyChat(); refreshReviewCount(); pingHealth(); loadHistoryList(); setUpMic(); pollReminders();
  if ('Notification' in window && Notification.permission === 'default') Notification.requestPermission();
  if (conversationId) openConversation(conversationId);
}

async function pingHealth() {
  try {
    const r = await fetch('/health', { cache: 'no-store' });
    setStatus(r.ok, r.ok ? 'health.ok' : 'health.problem');
  } catch { setStatus(false, 'health.down'); }
}
let statusKey = null;
function setStatus(ok, key) { $('dot').className = 'dot ' + (ok ? 'ok' : 'bad'); statusKey = key; $('status-text').textContent = t(key); }
setInterval(() => { if (!$('app').hidden) pingHealth(); }, 30000);

/* Reminders: the Brain hands each due reminder to this channel once. */
async function pollReminders() {
  try {
    const due = await api('/reminders/claim', { method: 'POST', body: { channel: 'desktop' } });
    for (const r of due) {
      const when = new Date(r.dueAt).toLocaleString(lang, { dateStyle: 'short', timeStyle: 'short' });
      const text = '⏰ ' + (r.late ? when + ' · ' : '') + r.text;
      const bubble = addMsg('twin', text); toast(text);
      // The same snooze as under a Telegram reminder: the same text again, later.
      const row = h('div', { class: 'row' }, [[10, 'rem.snooze10'], [60, 'rem.snooze60']].map(([minutes, key]) => h('button', { class: 'btn ghost small', onclick: async (ev) => {
        ev.target.disabled = true;
        try { await api(`/reminders/${r.id}/snooze`, { method: 'POST', body: { minutes } }); toast(t('rem.snoozed', { n: minutes })); row.remove(); loadReminders(); }
        catch (e) { ev.target.disabled = false; if (!(e instanceof AuthError)) toast(e.message, true); }
      } }, t(key))));
      bubble.append(row);
      if ('Notification' in window && Notification.permission === 'granted') new Notification('Twin', { body: r.text });
    }
  } catch { /* the next poll tries again */ }
}
setInterval(() => { if (!$('app').hidden) pollReminders(); }, 30000);

/* ---------- navigation ---------- */
function show(view) {
  document.querySelectorAll('.nav').forEach((b) => {
    b.classList.toggle('active', b.dataset.view === view);
    if (b.dataset.view === view) b.setAttribute('aria-current', 'page'); else b.removeAttribute('aria-current');
  });
  document.querySelectorAll('.view').forEach((v) => { v.hidden = v.id !== 'view-' + view; });
  if (view === 'import') loadMailForm();
  if (view === 'review') loadCandidates();
  if (view === 'memory') { loadFacts(true); loadEpisodes(); }
  if (view === 'persona') { loadPersona(); loadTtestScores(); }
  if (view === 'activity') loadActivity();
  if (view === 'status') { loadStatus(); loadUsage(); loadDevices(); loadAccounts(); loadReminders(); loadDocuments(); loadAutonomy(); }
}
document.querySelectorAll('.nav').forEach((b) => b.addEventListener('click', () => show(b.dataset.view)));

/* ---------- chat ---------- */
let conversationId = sessionStorage.getItem('twin.conv');
let busy = false;

function renderEmptyChat() {
  $('delete-chat').hidden = !conversationId;
  if ($('log').children.length) return;
  $('log').append(h('div', { class: 'empty' }, h('img', { src: '/icon.svg', alt: '' }), h('p', {}, t('chat.tagline')), h('p', { class: 'hint' }, t('chat.hint'))));
}
/* Web addresses in an answer can be opened. The address itself is what is shown, so a link cannot pretend to be another one. */
function withLinks(text) {
  return text.split(/(https?:\/\/[^\s<>"'`*]*[^\s<>"'`*.,;:!?)\]])/).map((part, i) => i % 2 ? h('a', { href: part, target: '_blank', rel: 'noopener noreferrer' }, part) : part);
}
function addMsg(who, text, extra) {
  $('log').querySelector('.empty')?.remove();
  const m = h('div', { class: 'msg ' + who + (extra ? ' ' + extra : '') }, who === 'twin' ? withLinks(text) : text);
  $('log').append(m); $('log').scrollTop = $('log').scrollHeight; return m;
}

/* "Correct" under a reply: the user's rewrite is kept locally; repeated habits become suggestions in Persona. */
function addCorrectable(box, original) {
  const link = h('button', { class: 'btn ghost small corr', onclick: () => {
    const area = h('textarea', { class: 'field', rows: 3 }, original);
    const row = h('div', { class: 'row' },
      h('button', { class: 'btn primary small', onclick: async () => {
        try {
          const r = await api('/persona/corrections', { method: 'POST', body: { original, edited: area.value } });
          toast(!r.recorded ? t('corr.off') : r.newSuggestions ? t('corr.suggested') : t('corr.saved'));
          area.remove(); row.remove(); link.hidden = false; keepFocus(link);
        } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
      } }, t('corr.save')),
      h('button', { class: 'btn ghost small', onclick: () => { area.remove(); row.remove(); link.hidden = false; keepFocus(link); } }, t('action.cancel')));
    link.hidden = true; box.append(area, row); area.focus();
  } }, t('corr.edit'));
  box.append(h('div', {}, link));
}

const TITLES = new Set(['forget', 'restore_memory', 'remember', 'send_email', 'reply_email', 'draft_reply', 'create_draft', 'create_event', 'move_event', 'cancel_event', 'create_task', 'complete_task', 'update_task', 'schedule_reminder', 'cancel_reminder']);
function addAction(a) {
  const card = h('div', { class: 'action', tabindex: '-1' });
  const pretty = a.summary || (() => { try { return JSON.stringify(JSON.parse(a.inputJson), null, 2); } catch { return a.inputJson; } })();
  const finish = (label) => { card.classList.add('done'); card.querySelector('.row').replaceChildren(h('span', { class: 'hint' }, label)); say(label); keepFocus(card); };
  const resolve = async (confirm) => {
    card.querySelectorAll('button').forEach((b) => { b.disabled = true; });
    try {
      const r = await api(`/actions/${a.id}/${confirm ? 'confirm' : 'reject'}`, { method: 'POST' });
      finish(t(confirm ? 'action.confirmed' : 'action.rejected')); handleResponse(r);
    } catch (e) { if (!(e instanceof AuthError)) { toast(e.message, true); finish(t('action.stale')); } }
  };
  const title = TITLES.has(a.tool) ? t('action.title.' + a.tool) : t('action.title', { tool: a.tool });
  card.append(
    h('h4', {}, title), h('pre', { class: a.summary ? 'plain' : '' }, pretty),
    h('div', { class: 'row' }, h('button', { class: 'btn primary small', onclick: () => resolve(true) }, t('action.confirm')), h('button', { class: 'btn ghost small', onclick: () => resolve(false) }, t('action.cancel'))));
  $('log').append(card); $('log').scrollTop = $('log').scrollHeight;
  return title + '\n' + pretty;
}

function handleResponse(r) {
  if (!r) return;
  conversationId = r.conversationId; sessionStorage.setItem('twin.conv', conversationId); $('delete-chat').hidden = false;
  if (r.reply) addCorrectable(addMsg('twin', r.reply), r.reply);
  const asked = (r.pendingActions || []).map(addAction);
  if (r.reply || asked.length) say([r.reply, ...asked].filter(Boolean).join('\n'));
}

/* Reads the server-sent events of /chat/stream; calls onEvent(type, data) for each one. */
async function chatStream(body, signal, onEvent) {
  const res = await fetch('/api/chat/stream', { method: 'POST', signal, headers: { 'X-Twin-Key': getKey(), 'Content-Type': 'application/json' }, body: JSON.stringify(body) });
  if (res.status === 429) { showLock(t('lock.throttled', { s: res.headers.get('Retry-After') || '60' })); throw new AuthError(); }
  if (res.status === 401) { showLock(t('lock.invalid')); throw new AuthError(); }
  if (!res.ok) {
    let msg = t('err.http', { status: res.status });
    try { const p = await res.json(); msg = (p.errors && Object.values(p.errors).flat().join(' ')) || p.detail || p.title || msg; } catch { /* not JSON */ }
    throw new Error(msg);
  }
  const reader = res.body.getReader(); const decoder = new TextDecoder(); let buffer = '';
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    buffer += decoder.decode(value, { stream: true });
    let end;
    while ((end = buffer.indexOf('\n\n')) >= 0) {
      const frame = buffer.slice(0, end); buffer = buffer.slice(end + 2);
      const type = /^event: (.+)$/m.exec(frame)?.[1]; const data = /^data: (.+)$/m.exec(frame)?.[1];
      if (type) onEvent(type, data ? JSON.parse(data) : {});
    }
  }
}

/* A picture to send with the next message: made smaller here, so a photo from a phone is quick to send and to read. */
const PICTURE_SIDE = 1600;
let picture = null;
function setPicture(url) {
  picture = url; $('picture').hidden = !url;
  if (url) $('picture-shown').src = url; else $('picture-shown').removeAttribute('src');
}
async function choosePicture(file) {
  if (!file) return;
  try {
    const bitmap = await createImageBitmap(file);
    const scale = Math.min(1, PICTURE_SIDE / Math.max(bitmap.width, bitmap.height));
    const canvas = h('canvas'); canvas.width = Math.max(1, Math.round(bitmap.width * scale)); canvas.height = Math.max(1, Math.round(bitmap.height * scale));
    const pen = canvas.getContext('2d'); pen.fillStyle = '#fff'; pen.fillRect(0, 0, canvas.width, canvas.height); // JPEG has no transparency
    pen.drawImage(bitmap, 0, 0, canvas.width, canvas.height); bitmap.close();
    setPicture(canvas.toDataURL('image/jpeg', 0.88)); say(t('chat.picture.added')); $('input').focus();
  } catch { toast(t('chat.picture.bad'), true); }
}
$('picture-add').addEventListener('click', () => $('picture-file').click());
$('picture-file').addEventListener('change', (ev) => { const file = ev.target.files[0]; ev.target.value = ''; choosePicture(file); });
$('picture-remove').addEventListener('click', () => { setPicture(null); $('input').focus(); });
$('input').addEventListener('paste', (ev) => {
  const file = [...(ev.clipboardData?.files || [])].find((f) => f.type.startsWith('image/'));
  if (file) { ev.preventDefault(); choosePicture(file); }
});

/* The microphone: what is said is written down by the Brain and put in the message box, to be read before it is sent. */
let recorder = null;
async function setUpMic() {
  if (!navigator.mediaDevices?.getUserMedia || !window.MediaRecorder) return; // no microphone outside https or localhost
  try {
    const voice = await api('/voice');
    $('mic').hidden = !voice.enabled; $('mic').dataset.max = voice.maxSeconds;
  } catch { /* chat works without it */ }
}
async function record() {
  const mic = $('mic');
  if (recorder) { recorder.stop(); return; }
  mic.disabled = true; // until the browser has asked for the microphone
  let stream;
  try { stream = await navigator.mediaDevices.getUserMedia({ audio: true }); } catch { mic.disabled = false; toast(t('chat.mic.denied'), true); return; }
  const parts = [];
  recorder = new MediaRecorder(stream);
  const limit = setTimeout(() => recorder?.stop(), mic.dataset.max * 1000);
  recorder.addEventListener('dataavailable', (ev) => parts.push(ev.data));
  recorder.addEventListener('stop', async () => {
    clearTimeout(limit); stream.getTracks().forEach((track) => track.stop()); recorder = null;
    mic.setAttribute('aria-pressed', 'false'); mic.disabled = true; toast(t('chat.mic.writing'));
    try {
      const { text } = await api('/voice?language=' + lang, { method: 'POST', bytes: new Blob(parts) });
      if (text) { const input = $('input'); input.value = (input.value.trimEnd() + ' ' + text).trim(); autoGrow(); say(text); input.focus(); }
      else toast(t('chat.mic.nothing'), true);
    } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
    mic.disabled = false;
  });
  recorder.start();
  mic.disabled = false; mic.setAttribute('aria-pressed', 'true'); toast(t('chat.mic.on'));
}
$('mic').addEventListener('click', record);

let turnAbort = null;
function setBusy(on) {
  busy = on; const b = $('send');
  b.textContent = t(on ? 'chat.stop' : 'chat.send'); b.type = on ? 'button' : 'submit'; b.classList.toggle('ghost', on);
}
$('send').addEventListener('click', () => { if (busy && turnAbort) turnAbort.abort(); });

$('composer').addEventListener('submit', async (ev) => {
  ev.preventDefault();
  const text = $('input').value.trim();
  if ((!text && !picture) || busy) return;
  const image = picture; setPicture(null);
  closeSearch(); setBusy(true); $('input').value = ''; autoGrow();
  const mine = addMsg('me', text); if (image) mine.prepend(h('img', { src: image, alt: t('chat.picture') }));
  say(t('chat.thinking'));
  const typing = addMsg('twin', t('chat.thinking'), 'typing');
  turnAbort = new AbortController();
  let finished = false;
  let live = ''; // the answer as it is being written; the final reply replaces it
  try {
    await chatStream({ conversationId, message: text, channel: 'desktop', image: image?.split(',')[1] }, turnAbort.signal, (type, data) => {
      if (type === 'text') { live += data.text; typing.classList.remove('typing'); typing.textContent = live; $('log').scrollTop = $('log').scrollHeight; }
      else if (type === 'tool_started') { live = ''; typing.classList.add('typing'); typing.textContent = t('chat.tool', { tool: data.tool }); }
      else if (type === 'done') { finished = true; typing.remove(); handleResponse(data); }
      else if (type === 'error') { finished = true; toast(data.message, true); }
    });
    if (!finished) toast(t('chat.interrupted'), true);
  } catch (e) {
    if (e.name === 'AbortError') { addMsg('twin', t('chat.stopped'), 'hint'); say(t('chat.stopped')); }
    else if (!(e instanceof AuthError)) toast(e.message, true);
  }
  typing.remove(); turnAbort = null; loadHistoryList(); setBusy(false); $('input').focus(); refreshReviewCount();
});
function autoGrow() { const t = $('input'); t.style.height = 'auto'; t.style.height = Math.min(t.scrollHeight, 180) + 'px'; }
$('input').addEventListener('input', autoGrow);
$('input').addEventListener('keydown', (e) => { if (e.key === 'Enter' && !e.shiftKey) { e.preventDefault(); $('composer').requestSubmit(); } });
async function loadHistoryList() {
  try {
    const list = await api('/conversations');
    const sel = $('history'); sel.replaceChildren(h('option', { value: '' }, t('chat.history.ph')));
    for (const c of list) sel.append(h('option', { value: c.id }, new Date(c.updatedAt).toLocaleDateString(lang) + ' · ' + c.title));
  } catch { /* the history list is optional */ }
}
async function openConversation(id) {
  try {
    const messages = await api(`/conversations/${id}/messages`);
    conversationId = id; sessionStorage.setItem('twin.conv', id);
    $('log').replaceChildren();
    for (const m of messages) addMsg(m.role === 'user' ? 'me' : 'twin', m.text);
    renderEmptyChat();
  } catch (e) {
    if (e instanceof AuthError) return;
    newChat(); // gone: start clean
  }
}
function newChat() { conversationId = null; sessionStorage.removeItem('twin.conv'); $('log').replaceChildren(); renderEmptyChat(); }
$('history').addEventListener('change', (ev) => { if (ev.target.value) { closeSearch(); openConversation(ev.target.value); } });
$('new-chat').addEventListener('click', () => { closeSearch(); newChat(); });

/* Search in past conversations: the results take the place of the chat until one is opened or the box is emptied. */
let searchTimer; let searchRequest = 0;
function closeSearch() { clearTimeout(searchTimer); searchRequest++; $('history-q').value = ''; $('history-found').hidden = true; $('log').hidden = false; }
async function searchHistory() {
  const text = $('history-q').value.trim(); const request = ++searchRequest;
  if (text.length < 2) { $('history-found').hidden = true; $('log').hidden = false; return; }
  try {
    const found = await api('/conversations/search', { method: 'POST', body: { text } });
    if (request !== searchRequest) return; // the words changed while this search was running
    $('history-found').replaceChildren(...(found.length ? found.map((c) => h('button', { class: 'glass card found', type: 'button', onclick: async () => { closeSearch(); await openConversation(c.id); $('input').focus(); } },
      h('strong', {}, c.title), h('div', { class: 'meta' }, new Date(c.at).toLocaleDateString(lang)), h('div', {}, c.snippet))) : [h('p', { class: 'lead' }, t('chat.search.none'))]));
    say(found.length ? found.map((c) => c.title).join('\n') : t('chat.search.none'));
    $('history-found').hidden = false; $('log').hidden = true;
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
}
$('history-q').addEventListener('input', () => { clearTimeout(searchTimer); searchTimer = setTimeout(searchHistory, 300); });
$('history-q').addEventListener('keydown', (e) => { if (e.key === 'Escape') { e.preventDefault(); closeSearch(); } });
$('delete-chat').addEventListener('click', async () => {
  if (!conversationId || turnAbort || !confirm(t('chat.confirm_delete'))) return;
  try { await api('/conversations/' + conversationId, { method: 'DELETE' }); newChat(); toast(t('chat.deleted')); loadHistoryList(); }
  catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
});

/* ---------- review queue ---------- */
async function refreshReviewCount() {
  try {
    const list = await api('/memory/candidates?take=100');
    const b = $('review-count'); b.hidden = !list.length; b.textContent = list.length;
  } catch { /* the badge is optional */ }
}

async function loadCandidates() {
  const box = $('candidates'); box.replaceChildren();
  let list;
  try { list = await api('/memory/candidates?take=50'); } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); return; }
  $('review-count').hidden = !list.length; $('review-count').textContent = list.length;
  if (!list.length) { box.append(h('p', { class: 'lead' }, t('review.empty'))); return; }
  for (const c of list) {
    const text = h('textarea', { rows: 2, 'aria-label': t('review.text.aria') }); text.value = c.text;
    const card = h('div', { class: 'glass card', tabindex: '-1' }, text,
      h('div', { class: 'meta' }, [c.sourceRef, c.excerpt && '“' + c.excerpt + '”'].filter(Boolean).join('  ·  ')),
      h('div', { class: 'row' },
        h('button', { class: 'btn primary small', onclick: () => review(c.id, true, text.value, card) }, t('review.accept')),
        h('button', { class: 'btn ghost small', onclick: () => review(c.id, false, '', card) }, t('review.discard'))));
    box.append(card);
  }
}
async function review(id, accept, text, card) {
  card.querySelectorAll('button').forEach((b) => { b.disabled = true; });
  try {
    await api(`/memory/candidates/${id}/${accept ? 'accept' : 'reject'}`, { method: 'POST', body: accept ? { text } : undefined });
    const next = card.nextElementSibling || card.previousElementSibling || $('reload-review');
    card.remove(); keepFocus(next); toast(t(accept ? 'review.accepted' : 'review.discarded')); refreshReviewCount();
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); card.querySelectorAll('button').forEach((b) => { b.disabled = false; }); }
}
$('reload-review').addEventListener('click', loadCandidates);

/* ---------- memory ---------- */
async function findDuplicates() {
  const box = $('memory-dups-box'); box.replaceChildren(); box.hidden = false;
  let groups;
  try { groups = await api('/memory/duplicates'); } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); return; }
  if (!groups.length) { box.append(h('p', { class: 'lead' }, t('dups.none'))); return; }
  box.append(h('p', { class: 'lead' }, t('dups.lead', { n: groups.length })));
  for (const g of groups) {
    const card = h('div', { class: 'glass card' });
    let keep = g.suggestedKeep;
    const radios = g.facts.map((f) => h('label', { class: 'check dup' },
      h('input', { type: 'radio', name: 'keep-' + g.suggestedKeep, ...(f.id === keep ? { checked: true } : {}), onchange: () => { keep = f.id; } }),
      h('span', {}, f.text)));
    card.append(...radios, h('div', { class: 'row' },
      h('button', { class: 'btn primary small', onclick: async (ev) => {
        ev.target.disabled = true;
        try {
          const r = await api('/memory/duplicates/merge', { method: 'POST', body: { keepId: keep, forgetIds: g.facts.map((f) => f.id) } });
          card.replaceChildren(h('p', { class: 'hint' }, t('dups.done', { n: r.forgotten }))); loadFacts(true);
        } catch (e) { ev.target.disabled = false; if (!(e instanceof AuthError)) toast(e.message, true); }
      } }, t('dups.merge')),
      h('button', { class: 'btn ghost small', onclick: () => card.remove() }, t('dups.skip'))));
    box.append(card);
  }
}
$('memory-dups').addEventListener('click', findDuplicates);
/* The whole memory as a Markdown file: fetched with the key, then saved from a temporary link. */
$('memory-export').addEventListener('click', async () => {
  try {
    const text = await api('/memory/export', { raw: true });
    const url = URL.createObjectURL(new Blob([text], { type: 'text/markdown' }));
    const a = h('a', { href: url, download: 'twin-memory.md' }); document.body.append(a); a.click(); a.remove(); URL.revokeObjectURL(url);
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
});

let factsShown = 0;
async function loadFacts(reset) {
  const list = $('memory-list');
  if (reset) { list.replaceChildren(); factsShown = 0; }
  let page;
  try {
    const q = encodeURIComponent($('memory-q').value.trim());
    page = await api(`/memory/facts?take=30&skip=${factsShown}&forgotten=${$('memory-forgotten').checked}` + (q ? '&q=' + q : ''));
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); return; }
  for (const f of page.items) list.append(factCard(f));
  factsShown += page.items.length;
  $('memory-count').textContent = page.total ? t('memory.count', { shown: factsShown, total: page.total }) : t('memory.empty');
  $('memory-more').hidden = factsShown >= page.total;
}
function factCard(f) {
  const text = h('textarea', { rows: 2, 'aria-label': t('review.text.aria'), disabled: f.forgotten }); text.value = f.text;
  const card = h('div', { class: 'glass card' + (f.forgotten ? ' done' : '') }, text,
    h('div', { class: 'meta' }, [t('memory.source.' + f.source.toLowerCase()), new Date(f.createdAt).toLocaleDateString(lang), !f.hasVector && t('memory.novector'), f.validUntil && t(new Date(f.validUntil) > new Date() ? 'memory.until' : 'memory.expired', { d: new Date(new Date(f.validUntil).getTime() - 1).toLocaleDateString(lang) })].filter(Boolean).join('  ·  ')));
  const buttons = h('div', { class: 'row' });
  const act = async (fn, done) => {
    card.querySelectorAll('button').forEach((b) => { b.disabled = true; });
    try { await fn(); toast(t(done)); await loadFacts(true); keepFocus($('memory-count')); } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); card.querySelectorAll('button').forEach((b) => { b.disabled = false; }); }
  };
  if (f.forgotten) buttons.append(h('button', { class: 'btn ghost small', onclick: () => act(() => api(`/memory/facts/${f.id}/restore`, { method: 'POST' }), 'memory.restored') }, t('memory.restore')));
  else buttons.append(
    h('button', { class: 'btn primary small', onclick: () => act(() => api(`/memory/facts/${f.id}`, { method: 'PUT', body: { text: text.value } }), 'memory.saved') }, t('memory.save')),
    h('button', { class: 'btn danger small', onclick: () => act(() => api(`/memory/facts/${f.id}`, { method: 'DELETE' }), 'memory.forgotten') }, t('memory.forget')),
    h('button', { class: 'btn ghost small', onclick: async (ev) => {
      const old = card.querySelector('.history'); if (old) { old.remove(); return; }
      try {
        const versions = await api(`/memory/facts/${f.id}/history`);
        const box = h('div', { class: 'history' }, versions.length
          ? versions.map((v) => h('div', { class: 'meta' }, t('memory.was', { text: v.text, d: v.replacedAt ? new Date(v.replacedAt).toLocaleDateString(lang) : '?' })))
          : h('div', { class: 'meta' }, t('memory.nohistory')));
        card.append(box);
      } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
    } }, t('memory.history')));
  card.append(buttons);
  return card;
}
$('reload-memory').addEventListener('click', () => loadFacts(true));
$('memory-more').addEventListener('click', () => loadFacts(false));
$('memory-forgotten').addEventListener('change', () => loadFacts(true));
let memoryTimer;
$('memory-q').addEventListener('input', () => { clearTimeout(memoryTimer); memoryTimer = setTimeout(() => loadFacts(true), 300); });

/* ---------- import ---------- */
$('imp-kind').addEventListener('change', () => { $('imp-me-row').hidden = !['telegram', 'whatsapp'].includes($('imp-kind').value); });
$('imp-file').addEventListener('change', async (ev) => {
  const f = ev.target.files[0]; if (!f) return;
  if (f.size > 20e6) { toast(t('import.toolarge'), true); return; }
  $('imp-text').value = await f.text();
  if (!$('imp-label').value) $('imp-label').value = f.name;
});
const STATES = ['queued', 'running', 'done', 'failed', 'interrupted'];
$('import-form').addEventListener('submit', async (ev) => {
  ev.preventDefault();
  const kind = $('imp-kind').value;
  $('imp-go').disabled = true;
  try {
    const r = await api('/memory/import-jobs', { method: 'POST', body: { text: $('imp-text').value, label: $('imp-label').value || null, kind, me: $('imp-me').value || null } });
    $('imp-text').value = ''; pollImport(r.jobId);
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
  $('imp-go').disabled = false;
});
$('profiles-form').addEventListener('submit', async (ev) => {
  ev.preventDefault();
  const urls = $('prof-urls').value.split(/\s+/).filter(Boolean);
  if (!urls.length) return;
  $('prof-go').disabled = true;
  const show = (results) => $('prof-results').replaceChildren(...results.map((r) => h('li', {}, (r.ok ? '✓ ' : '✗ ') + r.url + ' — ' + r.message)));
  try {
    const r = await api('/memory/import-profiles', { method: 'POST', body: { urls } });
    show(r.results); pollImport(r.jobId);
  } catch (e) {
    if (!(e instanceof AuthError)) { if (e.data && e.data.results) show(e.data.results); else toast(e.message, true); }
  }
  $('prof-go').disabled = false;
});
/* Mail the user sent: the form is shown only when the accounts server answers and at least one account is linked. */
async function loadMailForm() {
  const form = $('mail-form'); form.hidden = true;
  let r;
  try { r = await api('/accounts'); } catch { return; }
  if (!r.available || !r.accounts.length) return;
  const select = $('mail-account'); const previous = select.value;
  select.replaceChildren(...r.accounts.map((a) => h('option', { value: a.name }, a.name + ' (' + a.provider + ')')));
  if (previous) select.value = previous;
  const day = (d) => d.toLocaleDateString('sv-SE');
  if (!$('mail-to').value) $('mail-to').value = day(new Date());
  if (!$('mail-from').value) { const d = new Date(); d.setFullYear(d.getFullYear() - 1); $('mail-from').value = day(d); }
  form.hidden = false;
}
$('mail-form').addEventListener('submit', async (ev) => {
  ev.preventDefault();
  $('mail-go').disabled = true;
  try {
    const r = await api('/memory/import-mail', { method: 'POST', body: { account: $('mail-account').value, from: $('mail-from').value, to: $('mail-to').value, max: Number($('mail-max').value) } });
    const result = $('mail-result'); result.hidden = false;
    result.textContent = t('mail.started', { used: r.used, found: r.found, skipped: r.skipped });
    pollImport(r.jobId);
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
  $('mail-go').disabled = false;
});
async function pollImport(jobId) {
  const box = $('import-status'); box.hidden = false;
  const fill = h('div', { class: 'bar-fill' }); const line = h('p', { class: 'mono' }, '…');
  box.replaceChildren(h('div', { class: 'label' }, t('import.heading')), line, h('div', { class: 'bar-track' }, fill));
  for (;;) {
    let p;
    try { p = await api('/memory/import-jobs/' + jobId); } catch { line.textContent = t('import.unavailable'); return; }
    const state = typeof p.state === 'number' ? STATES[p.state] : String(p.state).toLowerCase();
    fill.style.width = (p.chunksTotal ? Math.round(100 * p.chunksDone / p.chunksTotal) : 5) + '%';
    line.textContent = t('import.progress', { state: t('import.state.' + state), done: p.chunksDone, total: p.chunksTotal, added: p.added, duplicates: p.duplicates, refused: p.refused }) + (p.skipped ? ' · ' + t('import.skipped', { n: p.skipped }) : '') + (p.error ? ' · ' + p.error : '');
    if (state === 'done' || state === 'failed' || state === 'interrupted') { refreshReviewCount(); if (state === 'done') toast(p.added ? t('import.finished') : t('import.nothing')); return; }
    await new Promise((r) => setTimeout(r, 2500));
  }
}

/* ---------- persona ---------- */
const SECTIONS = ['voice', 'judgment', 'never', 'examples'];
let profile = { voice: [], judgment: [], never: [], examples: [] };

/* Twin test: two drafts for the same request, with and without the persona, in random order; the user picks the one that sounds like them. */
const TTEST_SCENARIOS = 8; let ttestUsed = []; let ttestDone = 0; let ttestOwn = null; const ttestUsedOwn = [];
async function loadTtestScores() {
  const box = $('ttest-scores'); box.replaceChildren();
  try {
    for (const s of await api('/persona/test/scores')) {
      box.append(h('div', { class: 'meta' }, t('ttest.score', { v: s.personaVersion, chosen: s.personaChosen, n: s.answered, pct: Math.round(s.rate * 100) })));
    }
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
}
async function ttestNext() {
  const go = $('ttest-go'); const drafts = $('ttest-drafts');
  let pool = []; for (let i = 1; i <= TTEST_SCENARIOS; i++) if (!ttestUsed.includes(i)) pool.push(i);
  if (!pool.length) { ttestUsed = []; pool = Array.from({ length: TTEST_SCENARIOS }, (_, i) => i + 1); }
  const n = pool[Math.floor(Math.random() * pool.length)]; ttestUsed.push(n);
  // Half the rounds use something the user really asked Twin (never the same one twice in a session); the rest are the fixed scenarios.
  if (!ttestOwn) { try { ttestOwn = await api('/persona/test/suggestions?take=20'); } catch { ttestOwn = []; } }
  const own = ttestOwn.filter((p) => !ttestUsedOwn.includes(p));
  let prompt = t('ttest.p' + n);
  if (own.length && Math.random() < 0.5) { prompt = own[Math.floor(Math.random() * own.length)]; ttestUsedOwn.push(prompt); }
  go.disabled = true; drafts.replaceChildren(h('p', { class: 'hint' }, t('ttest.writing'))); $('ttest-prompt').textContent = prompt;
  try {
    const round = await api('/persona/test/rounds', { method: 'POST', body: { prompt } });
    drafts.replaceChildren();
    for (const side of ['A', 'B']) {
      const text = round['draft' + side];
      const card = h('div', { class: 'glass card row' }, h('div', { class: 'grow' }, h('strong', {}, side + ' '), text),
        h('button', { class: 'btn small', onclick: async () => {
          drafts.querySelectorAll('button').forEach((x) => { x.disabled = true; });
          try {
            const r = await api('/persona/test/rounds/' + round.id + '/answer', { method: 'POST', body: { choice: side } });
            ttestDone++; toast(t(r.personaChosen ? 'ttest.persona' : 'ttest.plain'));
          } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
          $('ttest-count').textContent = t('ttest.count', { n: ttestDone });
          drafts.replaceChildren(); $('ttest-prompt').textContent = ''; go.disabled = false; go.textContent = t('ttest.next'); loadTtestScores();
        } }, t('ttest.pick')));
      drafts.append(card);
    }
  } catch (e) { drafts.replaceChildren(); $('ttest-prompt').textContent = ''; go.disabled = false; if (!(e instanceof AuthError)) toast(e.message, true); }
}
$('ttest-go').addEventListener('click', ttestNext);

async function loadPersona() {
  try {
    const p = await api('/persona/');
    profile = { voice: [], judgment: [], never: [], examples: [], ...p.profile };
    $('persona-enabled').checked = p.enabled; renderPersona(); loadSuggestions();
    const versions = await api('/persona/versions');
    const scores = new Map((await api('/persona/test/scores').catch(() => [])).map((s) => [s.personaVersion, s]));
    const box = $('persona-versions'); box.replaceChildren();
    if (!versions.length) box.append(h('p', { class: 'hint' }, t('persona.noversions')));
    for (const v of versions) {
      box.append(h('div', { class: 'glass version' }, h('span', { class: 'mono' }, 'v' + v.version),
        h('span', { class: 'grow' }, new Date(v.createdAt).toLocaleString(lang) + (v.note ? ' · ' + v.note : '')
          + (scores.has(v.version) ? ' · ' + t('ttest.vscore', { chosen: scores.get(v.version).personaChosen, n: scores.get(v.version).answered, pct: Math.round(scores.get(v.version).rate * 100) }) : '')),
        h('button', { class: 'btn ghost small', onclick: () => restore(v.version) }, t('persona.restore'))));
    }
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
}
function renderPersona() {
  const box = $('persona-sections'); box.replaceChildren();
  for (const key of SECTIONS) {
    const title = t('persona.sec.' + key);
    const list = h('div', { class: 'stack' });
    const sync = () => { profile[key] = [...list.querySelectorAll('.entry')].map((e) => ({ text: e.querySelector('input.field').value, localOnly: e.querySelector('input[type=checkbox]').checked })); };
    const add = (entry) => {
      const row = h('div', { class: 'entry' },
        h('input', { class: 'field', maxlength: 300, value: entry.text, 'aria-label': title, oninput: sync }),
        h('label', { class: 'check', title: t('persona.localonly.tip') }, h('input', { type: 'checkbox', checked: !!entry.localOnly, onchange: sync }), t('persona.localonly')),
        h('button', { class: 'btn ghost small', 'aria-label': t('persona.removerow'), onclick: () => { row.remove(); sync(); } }, '✕'));
      list.append(row);
    };
    (profile[key] || []).forEach(add);
    box.append(h('div', { class: 'glass panel' },
      h('div', { class: 'section-title' }, h('h3', {}, title), h('button', { class: 'btn ghost small', onclick: () => { add({ text: '' }); list.lastChild.querySelector('input').focus(); } }, t('persona.addrow'))), list));
  }
}
function persona(msg, bad) { const m = $('persona-msg'); m.hidden = !msg; m.textContent = msg || ''; m.style.color = bad ? 'var(--danger)' : ''; }
$('persona-save').addEventListener('click', async () => {
  const clean = Object.fromEntries(SECTIONS.map((k) => [k, (profile[k] || []).filter((e) => e.text.trim())]));
  try {
    const r = await api('/persona/', { method: 'PUT', body: { profile: clean, note: $('persona-note').value || null } });
    $('persona-note').value = ''; persona(r.changes.length ? t('persona.saved', { version: r.version, count: r.changes.length }) : t('persona.nochange', { version: r.version }));
    loadPersona();
  } catch (e) { if (!(e instanceof AuthError)) persona(e.message, true); }
});
$('style-go').addEventListener('click', async () => {
  const file = $('style-file').files[0];
  if (!file) { persona(t('style.nofile'), true); return; }
  $('style-go').disabled = true;
  try {
    const r = await api('/persona/style-from-chat', { method: 'POST', body: { text: await file.text(), me: $('style-me').value.trim() || null } });
    profile.voice = [...(profile.voice || []), ...r.lines.map((text) => ({ text, localOnly: false }))];
    renderPersona(); persona(t('style.added', { n: r.lines.length, count: r.messages }));
  } catch (e) { if (!(e instanceof AuthError)) persona(e.message, true); }
  $('style-go').disabled = false;
});
async function loadSuggestions() {
  try {
    const r = await api('/persona/suggestions');
    $('sugg-panel').hidden = !r.suggestions.length;
    const box = $('sugg-list'); box.replaceChildren();
    for (const s of r.suggestions) {
      const text = h('input', { class: 'field grow', value: s.text, maxlength: 300, 'aria-label': t('review.text.aria') });
      const decide = async (accept) => {
        try {
          if (accept) { const v = await api(`/persona/suggestions/${s.id}/accept`, { method: 'POST', body: { text: text.value } }); toast(t('sugg.accepted', { version: v.version })); }
          else { await api(`/persona/suggestions/${s.id}/reject`, { method: 'POST' }); toast(t('sugg.rejected')); }
          loadPersona();
        } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
      };
      box.append(h('div', { class: 'glass stack' },
        h('div', { class: 'hint' }, t('sugg.evidence', { n: s.count, section: t('persona.sec.' + s.section) })),
        ...s.examples.map((x) => h('div', { class: 'sub' }, '“' + x.original + '” → “' + x.edited + '”')),
        h('div', { class: 'row wrap' }, text,
          h('button', { class: 'btn primary small', onclick: () => decide(true) }, t('sugg.accept')),
          h('button', { class: 'btn ghost small', onclick: () => decide(false) }, t('sugg.reject')))));
    }
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
}
async function restore(v) { try { await api(`/persona/versions/${v}/restore`, { method: 'POST' }); toast(t('persona.restored', { version: v })); loadPersona(); } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); } }
$('persona-enabled').addEventListener('change', async (ev) => {
  try { await api('/persona/enabled', { method: 'PUT', body: { enabled: ev.target.checked } }); toast(t(ev.target.checked ? 'persona.on' : 'persona.off')); }
  catch (e) { ev.target.checked = !ev.target.checked; if (!(e instanceof AuthError)) toast(e.message, true); }
});
$('persona-export').addEventListener('click', async () => {
  try {
    const url = URL.createObjectURL(new Blob([await api('/persona/export', { raw: true })], { type: 'text/markdown' }));
    h('a', { href: url, download: 'twin-profilo.md' }).click(); setTimeout(() => URL.revokeObjectURL(url), 5000);
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
});
$('persona-delete').addEventListener('click', async () => {
  if (!confirm(t('persona.confirm_delete'))) return;
  try { await api('/persona/', { method: 'DELETE' }); toast(t('persona.deleted')); loadPersona(); } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
});

/* ---------- status ---------- */
async function loadStatus() {
  const grid = $('status-grid'); grid.replaceChildren();
  try {
    const s = await api('/status');
    const tile = (k, v, on) => grid.append(h('div', { class: 'glass tile' }, h('div', { class: 'k' }, k), h('div', { class: 'v ' + (on === undefined ? '' : on ? 'ok' : 'off') }, String(v))));
    if (s.version) tile(t('status.version'), s.version);
    tile(t('status.model'), `${s.model} · ${s.effort}`);
    tile(t('status.claude'), s.claude, s.claude.includes(' is set'));
    tile(t('status.local'), s.localModel === 'None' ? t('status.local.none') : s.localModel, s.localModel !== 'None');
    tile(t('status.embeddings'), s.embeddings && s.embeddingsHealthy === false ? t('status.degraded') : t(s.embeddings ? 'common.active' : 'common.off'), s.embeddings && s.embeddingsHealthy !== false);
    tile(t('status.extract'), s.extractFacts ? t('status.extract.' + String(s.extractionMode).toLowerCase()) : t('common.off'), s.extractFacts);
    tile(t('status.facts'), s.facts);
    tile(t('status.pending'), s.pendingCandidates);
    tile(t('status.conversations'), s.conversations);
    for (const d of s.dependencies || []) tile(d.name, `${d.ok ? t('dep.up') : t('dep.down')} · ${d.detail}`, d.ok);
    tile(t('status.alter'), s.personaEnabled ? t('status.alter.on', { version: s.personaVersion }) : t('common.off'), s.personaEnabled);
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
}
/* Tokens, estimated cost and reply times: one row for each period and model. */
function usageTable(rows, period) {
  const number = new Intl.NumberFormat(lang, { notation: 'compact', maximumFractionDigits: 1 });
  const money = new Intl.NumberFormat(lang, { style: 'currency', currency: 'USD', maximumFractionDigits: 2 });
  const seconds = (ms) => (ms / 1000).toLocaleString(lang, { maximumFractionDigits: 1 }) + ' s';
  const cost = (v) => v == null ? '–' : v > 0 && v < 0.01 ? '< ' + money.format(0.01) : money.format(v);
  const row = (tag, cells) => h('tr', {}, ...cells.map((c) => h(tag, tag === 'th' ? { scope: 'col' } : {}, c)));
  return h('div', { class: 'glass usage', tabindex: '0', role: 'region', 'aria-label': t('usage.title') }, h('table', {},
    h('thead', {}, row('th', ['period', 'model', 'replies', 'in', 'out', 'cost', 'median', 'slowest'].map((k) => t('usage.' + k)))),
    h('tbody', {}, ...rows.map((r) => row('td', [period(r.period), r.model, String(r.replies), number.format(r.inputTokens), number.format(r.outputTokens), cost(r.costUsd), seconds(r.medianMs), seconds(r.slowestMs)])))));
}
async function loadUsage() {
  try {
    const u = await api('/usage');
    const date = (text, options) => new Date(text + 'T12:00:00').toLocaleDateString(lang, options);
    $('usage-months').replaceChildren(u.months.length ? usageTable(u.months, (p) => date(p + '-01', { month: 'long', year: 'numeric' })) : h('p', { class: 'lead' }, t('usage.none')));
    $('usage-more').hidden = !u.days.length;
    $('usage-days').replaceChildren(u.days.length ? usageTable(u.days, (p) => date(p, { day: 'numeric', month: 'short' })) : '');
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
}
async function loadDevices() {
  const box = $('devices'); box.replaceChildren();
  let r;
  try { r = await api('/auth/sessions'); } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); return; }
  currentSessionId = r.current || null;
  for (const d of r.devices) {
    const mine = d.id === r.current;
    const row = h('div', { class: 'glass card row' },
      h('div', { class: 'grow' }, h('strong', {}, d.label + (mine ? ' · ' + t('devices.this') : '')),
        h('div', { class: 'meta' }, t('devices.seen', { when: new Date(d.lastSeenAt).toLocaleString(lang) }))),
      h('button', { class: 'btn ghost small', onclick: async () => {
        row.querySelectorAll('button').forEach((b) => { b.disabled = true; });
        try { await api(`/auth/sessions/${d.id}`, { method: 'DELETE' }); if (mine) { $('logout').click(); } else { loadDevices(); } }
        catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); loadDevices(); }
      } }, t(mine ? 'devices.signout' : 'devices.revoke')));
    box.append(row);
  }
  if (!r.devices.length) box.append(h('p', { class: 'lead' }, t('devices.none')));
}
/* Linked mail/calendar accounts; the Google button opens the sign-in in a new tab and the list refreshes when this tab is back. */
async function loadAccounts() {
  const box = $('accounts'); box.replaceChildren();
  let r;
  try { r = await api('/accounts'); } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); return; }
  if (!r.available) { box.append(h('p', { class: 'lead' }, t('accounts.unavailable'))); return; }
  for (const a of r.accounts) {
    box.append(h('div', { class: 'glass card row' }, h('div', { class: 'grow' }, h('strong', {}, a.name),
      h('div', { class: 'meta' }, `${a.provider} · ${a.username || ''}${a.signInExpired ? ' · ' + t('accounts.expired') : ''}`)),
      a.signInExpired ? h('button', { class: 'btn primary small', onclick: (ev) => linkGoogle(ev.currentTarget, a.name) }, t('accounts.relink')) : ''));
  }
  if (!r.accounts.length) box.append(h('p', { class: 'lead' }, t('accounts.none')));
}
async function linkGoogle(button, name) {
  button.disabled = true;
  try {
    const r = await api('/accounts/google/link', { method: 'POST', body: { name } });
    window.open(r.url, '_blank', 'noopener');
    toast(t('accounts.opened'));
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
  finally { button.disabled = false; }
}
$('account-google').addEventListener('click', () => linkGoogle($('account-google'), $('account-name').value));
window.addEventListener('focus', () => { if (!$('view-status').hidden) loadAccounts(); });
/* Upcoming reminders, each with a way to cancel it (a repeating one stops for good). */
async function loadReminders() {
  const box = $('reminders'); box.replaceChildren();
  try {
    const list = await api('/reminders');
    for (const r of list) {
      const row = h('div', { class: 'glass card row' },
        h('div', { class: 'grow' }, h('strong', {}, r.text),
          h('div', { class: 'meta' }, new Date(r.dueAt).toLocaleString(lang) + (r.repeat ? ' · ' + t('rem.repeat.' + r.repeat) : ''))),
        h('button', { class: 'btn ghost small', onclick: async () => {
          row.querySelectorAll('button').forEach((b) => { b.disabled = true; });
          try { await api('/reminders/' + r.id, { method: 'DELETE' }); } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
          loadReminders();
        } }, t('rem.cancel')));
      box.append(row);
    }
    if (!list.length) box.append(h('p', { class: 'lead' }, t('rem.none')));
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
}

/* Summaries of past conversations: what Twin recalls for questions like "what did we decide about...". Deleting one forgets it. */
async function loadEpisodes() {
  const box = $('episodes'); box.replaceChildren();
  try {
    const list = await api('/episodes');
    for (const e of list) {
      const row = h('div', { class: 'glass card row' },
        h('div', { class: 'grow' }, h('div', {}, e.summary),
          h('div', { class: 'meta' }, new Date(e.conversationStartedAt).toLocaleDateString(lang))),
        h('button', { class: 'btn ghost small', onclick: async () => {
          row.querySelectorAll('button').forEach((x) => { x.disabled = true; });
          try { await api('/episodes/' + e.id, { method: 'DELETE' }); } catch (err) { if (!(err instanceof AuthError)) toast(err.message, true); }
          loadEpisodes();
        } }, t('ep.delete')));
      box.append(row);
    }
    if (!list.length) box.append(h('p', { class: 'lead' }, t('ep.none')));
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
}

/* Documents Twin can consult: upload a Markdown or text file, delete it to remove it from recall. */
async function loadDocuments() {
  const box = $('documents'); box.replaceChildren();
  try {
    const list = await api('/documents');
    for (const d of list) {
      const row = h('div', { class: 'glass card row' },
        h('div', { class: 'grow' }, h('strong', {}, d.name),
          h('div', { class: 'meta' }, t('doc.meta', { n: d.chunkCount }) + ' · ' + new Date(d.createdAt).toLocaleString(lang))),
        h('button', { class: 'btn ghost small', onclick: async () => {
          row.querySelectorAll('button').forEach((b) => { b.disabled = true; });
          try { await api('/documents/' + d.id, { method: 'DELETE' }); } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
          loadDocuments();
        } }, t('doc.delete')));
      box.append(row);
    }
    if (!list.length) box.append(h('p', { class: 'lead' }, t('doc.none')));
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
}
$('doc-add').addEventListener('click', () => $('doc-file').click());
$('doc-file').addEventListener('change', async (ev) => {
  const file = ev.target.files[0]; ev.target.value = '';
  if (!file) return;
  const btn = $('doc-add'); btn.disabled = true;
  try {
    // Word and PDF are read by the Brain, so their bytes go as they are; text files go as text.
    let saved;
    if (/\.(docx|pdf)$/i.test(file.name)) saved = await api('/documents/file?name=' + encodeURIComponent(file.name), { method: 'POST', bytes: file });
    else await api('/documents', { method: 'POST', body: { name: file.name, text: await file.text() } });
    if (saved?.unreadPages) toast(t('doc.unread', { n: saved.unreadPages }), true); else toast(t('doc.added'));
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
  btn.disabled = false; loadDocuments();
});

/* What Twin may do on its own: tools that run unasked can be set to ask first; the digest lists what ran. */
async function loadAutonomy() {
  const box = $('autonomy'); const digest = $('digest'); box.replaceChildren(); digest.replaceChildren();
  try {
    for (const tool of (await api('/autonomy')).filter((x) => x.canSet)) {
      const check = h('input', { type: 'checkbox', 'aria-label': tool.name + ': ' + t('auto.ask') }); check.checked = tool.ask;
      // Empty: ask every time. A number: ask only until that many were confirmed.
      const first = h('input', { type: 'number', min: '1', max: '100', placeholder: t('auto.always'), title: t('auto.firstHint'), 'aria-label': tool.name + ': ' + t('auto.firstHint'), class: 'narrow' });
      first.value = tool.first ?? ''; first.disabled = !tool.ask;
      const save = async () => {
        try { await api('/autonomy/rules/' + encodeURIComponent(tool.name), { method: 'PUT', body: { ask: check.checked, first: check.checked && first.value ? Number(first.value) : null } }); first.disabled = !check.checked; }
        catch (e) { check.checked = !check.checked; first.disabled = !check.checked; if (!(e instanceof AuthError)) toast(e.message, true); }
      };
      check.addEventListener('change', save);
      first.addEventListener('change', async () => { try { await api('/autonomy/rules/' + encodeURIComponent(tool.name), { method: 'PUT', body: { ask: true, first: first.value ? Number(first.value) : null } }); } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); } });
      box.append(h('div', { class: 'glass card row' }, h('div', { class: 'grow' }, h('strong', {}, tool.name)), h('span', { class: 'meta' }, t('auto.ask')), first, check));
    }
    const done = await api('/autonomy/digest?hours=24');
    for (const d of done) {
      digest.append(h('div', { class: 'glass card' }, h('strong', {}, d.tool + (d.isError ? ' · ' + t('auto.failed') : '')),
        h('div', { class: 'meta' }, new Date(d.at).toLocaleString(lang)), d.summary ? h('div', {}, d.summary) : '', h('div', { class: 'meta' }, t('auto.undo') + ': ' + d.undo),
        (d.undoFactId || d.undoReminderId) ? h('button', { class: 'ghost', onclick: async () => { try { await api('/autonomy/undo/' + d.auditId, { method: 'POST' }); toast(t(d.undoReminderId ? 'auto.undoneReminder' : 'auto.undone')); loadAutonomy(); } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); } } }, t('auto.undoNow')) : ''));
    }
    if (!done.length) digest.append(h('p', { class: 'lead' }, t('auto.none')));
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
}
$('reload-status').addEventListener('click', () => { loadStatus(); loadUsage(); loadDevices(); loadAccounts(); loadReminders(); loadDocuments(); loadAutonomy(); });

/* ---------- activity: the audit log, read only ---------- */
let activityNext = null;
let activityRequest = 0;
async function loadActivity(more = false) {
  const box = $('activity'); const select = $('activity-tool'); const request = ++activityRequest;
  const query = new URLSearchParams({ tool: select.value, failed: $('activity-failed').checked });
  if (more && activityNext) query.set('before', activityNext);
  try {
    const page = await api('/autonomy/activity?' + query);
    if (request !== activityRequest) return; // a later choice was made while this one was loading
    const chosen = select.value;
    select.replaceChildren(h('option', { value: '' }, t('act.all')), ...page.tools.map((name) => h('option', { value: name }, name)));
    select.value = chosen;
    if (!more) box.replaceChildren();
    for (const item of page.items) {
      box.append(h('div', { class: 'glass card' }, h('strong', {}, item.tool + (item.isError ? ' · ' + t('auto.failed') : '')),
        h('div', { class: 'meta' }, new Date(item.at).toLocaleString(lang) + ' · ' + t('act.' + item.decision)), item.outcome ? h('div', {}, item.outcome) : ''));
    }
    if (!box.children.length) box.append(h('p', { class: 'lead' }, t('act.none')));
    activityNext = page.next; $('activity-more').hidden = !page.next;
  } catch (e) { if (!(e instanceof AuthError)) toast(e.message, true); }
}
$('reload-activity').addEventListener('click', () => loadActivity());
$('activity-tool').addEventListener('change', () => loadActivity());
$('activity-failed').addEventListener('change', () => loadActivity());
$('activity-more').addEventListener('click', () => loadActivity(true));

/* ---------- start ---------- */
function initLangSelects() {
  document.querySelectorAll('.lang-select').forEach((sel) => {
    for (const [code, name] of Object.entries(LANGS)) sel.append(h('option', { value: code }, name));
    sel.addEventListener('change', async () => {
      await setLang(sel.value);
      if (getKey()) api('/settings/language', { method: 'PUT', body: { language: lang } }).catch(() => { /* kept in this browser anyway */ });
      if (statusKey) $('status-text').textContent = t(statusKey);
      if (!$('app').hidden) {
        const view = document.querySelector('.nav.active')?.dataset.view || 'chat';
        if ($('log').querySelector('.empty')) { $('log').replaceChildren(); renderEmptyChat(); }
        loadHistoryList(); show(view);
      }
    });
  });
}
async function boot() {
  fallback = await loadDict('en').catch(() => ({}));
  await setLang(lang);
  initLangSelects(); applyI18n();
  if ('serviceWorker' in navigator) navigator.serviceWorker.register('/sw.js').catch(() => { /* installing as an app is optional */ });
  if (getKey()) enter(); else showLock();
}
boot();
