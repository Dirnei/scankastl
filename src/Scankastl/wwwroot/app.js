import { texts } from './texts.js';

const $ = id => document.getElementById(id);
const DAY = 86_400_000;
const SOON = 7; // Days before removal from which the date is highlighted.
const SILENCE = 40_000; // The station sends something at least every 15 seconds.

let state = null; // The last full state, kept up to date by events.
let connected = false;
let clockOffset = 0;
let viewed = null; // Id of the document in the dialog.
let language = pickLanguage();
let t = texts[language];

function pickLanguage() {
  const saved = localStorage.getItem('language');
  if (saved in texts) return saved;
  return navigator.languages.map(l => l.slice(0, 2)).find(l => l in texts) ?? 'en';
}

/** Creates an element. Text is never read as HTML, because names can contain anything. */
function el(tag, attributes = {}, ...children) {
  const element = document.createElement(tag);
  for (const [name, value] of Object.entries(attributes)) if (value != null) element.setAttribute(name, value);
  element.append(...children.filter(c => c != null));
  return element;
}

/** Changes text only if it differs, so that screen readers do not repeat it. */
function put(id, text) {
  if ($(id).textContent !== text) $(id).textContent = text;
}

const now = () => Date.now() + clockOffset;
const documentUrl = d => `api/documents/${d.id}`;
const pageUrl = (d, page) => `${documentUrl(d)}/pages/${page}`;
const isBusy = d => d.state === 'Open' || d.state === 'Processing';
const find = id => state?.documents.find(d => d.id === id);

// The scanner

function describe() {
  const { mode, problem, detail, paused } = state.station;
  const sheets = find(state.open.id)?.sheets ?? 0;
  if (mode === 'Disconnected') return ['off', t.off, t.offText];
  if (problem === 'Jam') return ['alert', t.jam, t.jamText];
  if (problem === 'UnknownState') return ['alert', t.unknown, t.unknownText];
  if (mode === 'Scanning') return ['', t.scanning(sheets + 1)];
  if (mode === 'Settling') return ['', t.detected];
  if (problem === 'SheetFailed') return ['alert', t.failed, t.failedText];
  if (problem === 'StorageLow') return ['alert', t.storage, t.storageText];
  if (problem === 'UnsupportedSetting') return ['alert', t.setting, t.settingText(detail)];
  if (paused) return ['paused', t.paused];
  if (mode === 'WaitingForEmpty') return ['paused', t.waiting, t.waitingText];
  if (state.open.id) return ['', t.next];
  return ['', t.ready];
}

function drawStation() {
  const [tone, title, text = ''] = connected ? describe() : ['off', state ? t.stale : t.connecting, state ? t.staleText : ''];
  $('stage').dataset.tone = tone;
  put('title', title);
  put('text', text);
  const mode = connected ? state.station.mode : '';
  $('device').className = 'device' +
    ({ Settling: ' loaded', Scanning: ' scanning', Attention: ' loaded', WaitingForEmpty: ' loaded' }[mode] ?? '');
  $('pause').hidden = !connected || mode === 'Disconnected';
  if (connected) {
    put('pause', state.station.paused ? t.resume : t.pause);
    $('pause').className = state.station.paused ? '' : 'quiet';
  }
  drawCurrent();
}

function drawCurrent() {
  const document = find(state?.open.id);
  $('current').hidden = !document || !connected;
  if ($('current').hidden) return;
  put('sheets', t.current(document.sheets));
  put('finish', t.finish);
  const urls = document.pages.slice(-4).map(p => pageUrl(document, p));
  if ($('pile').dataset.pages !== urls.join()) {
    $('pile').dataset.pages = urls.join();
    $('pile').replaceChildren(...urls.map(src => el('img', { src, alt: '' })));
  }
  drawTime();
}

function drawTime() {
  if ($('current').hidden) return;
  const { closesAt } = state.open;
  $('time').hidden = $('finish').hidden = !closesAt;
  const seconds = Math.max(0, Math.ceil((Date.parse(closesAt) - now()) / 1000));
  put('count', closesAt ? t.closesIn(seconds) : t.adding);
  if (closesAt) $('bar').style.width = Math.min(100, seconds / state.groupingSeconds * 100) + '%';
}

// Documents

function removal(d) {
  if (!d.removeAt) return null; // The operator turned automatic removal off.
  // The clocks differ by a moment, which must not turn exactly 30 days into 31.
  const days = Math.ceil((Date.parse(d.removeAt) - now()) / DAY - 0.001);
  return el('span', { class: days <= SOON ? 'warn' : null }, days <= 1 ? t.deletedToday : t.deletedIn(days));
}

function dayName(date) {
  const start = d => new Date(d.getFullYear(), d.getMonth(), d.getDate());
  const today = new Date(now());
  const days = Math.round((start(today) - start(date)) / DAY);
  if (days === 0) return t.today;
  if (days === 1) return t.yesterday;
  return date.toLocaleDateString(language, {
    day: 'numeric', month: 'long', year: date.getFullYear() === today.getFullYear() ? undefined : 'numeric'
  });
}

function drawDocument(d) {
  const time = new Date(d.createdAt).toLocaleTimeString(language, { hour: '2-digit', minute: '2-digit' });
  const size = isBusy(d) || !d.pages.length ? t.sheets(d.sheets) : t.pages(d.pages.length);
  return el('li', { class: 'doc' },
    el('button', { class: 'thumb', 'data-open': d.id, 'data-focus': 'thumb' + d.id, 'aria-label': t.open(d.name) },
      d.pages.length ? el('img', { src: pageUrl(d, d.pages[0]), alt: '', loading: 'lazy' }) : null),
    el('div', {},
      el('button', { class: 'name', 'data-open': d.id, 'data-focus': 'name' + d.id }, d.name),
      el('div', { class: 'meta' },
        el('span', {}, `${time}, ${size}`),
        isBusy(d) ? null : removal(d),
        d.partlyProcessed && d.state === 'Ready' ? el('span', { class: 'warn' }, t.partly) : null,
        d.state === 'Failed' ? el('span', { class: 'warn' }, t.broken) : null)),
    isBusy(d) ? el('span', { class: 'busy' }, t.busy)
      : d.state === 'Failed' ? el('button', { 'data-retry': d.id, 'data-focus': 'action' + d.id }, t.retry)
      : el('a', { class: 'button get', href: `${documentUrl(d)}/pdf`, download: '', 'data-focus': 'action' + d.id }, t.download));
}

function drawList() {
  if (!state) return;
  const shown = state.documents.filter(d => d.id !== state.open.id);
  const focused = document.activeElement?.dataset.focus;
  const parts = [];
  let day = null;
  for (const d of shown) {
    const name = dayName(new Date(d.createdAt));
    if (name !== day) parts.push(el('h2', {}, day = name), el('ul'));
    parts.at(-1).append(drawDocument(d));
  }
  if (!shown.length) parts.push(el('div', { class: 'none' }, el('h2', {}, t.none)));
  $('list').replaceChildren(...parts);
  if (focused) $('list').querySelector(`[data-focus="${focused}"]`)?.focus({ preventScroll: true });
}

// One document

function openDialog(id) {
  if (!find(id)) return;
  viewed = id;
  $('name').value = find(id).name;
  $('pages').dataset.pages = '';
  $('pages').scrollTop = 0;
  drawDialog();
  $('dialog').showModal();
  $('close').focus(); // Not the name, which would open a phone's keyboard.
}

function drawDialog() {
  const d = find(viewed);
  if (!d) return;
  if (document.activeElement !== $('name')) $('name').value = d.name;
  $('download').hidden = d.state !== 'Ready';
  $('download').href = `${documentUrl(d)}/pdf`;
  put('question', t.sure(d.name));
  if ($('pages').dataset.pages !== d.pages.join() + language) {
    $('pages').dataset.pages = d.pages.join() + language;
    $('pages').replaceChildren(...d.pages.map((p, i) => el('img', { src: pageUrl(d, p), alt: t.page(i + 1), loading: 'lazy' })));
  }
}

async function rename() {
  const d = find(viewed);
  if (!d) return;
  const name = $('name').value.trim();
  if (name === d.name) return;
  if (!name) {
    $('name').value = d.name;
    say(t.needsName);
    return;
  }
  if (await send('PUT', `${documentUrl(d)}/name`, { name })) say(t.renamed);
  else if (viewed === d.id) $('name').value = find(d.id)?.name ?? '';
}

// Messages and requests

let sayTimer;
function say(text) {
  // A dialog covers everything outside of it, so it has a message area of its own.
  const [target, other] = $('dialog').open ? [$('said-dialog'), $('said')] : [$('said'), $('said-dialog')];
  other.hidden = true;
  target.textContent = text;
  target.hidden = false;
  clearTimeout(sayTimer);
  sayTimer = setTimeout(() => target.hidden = true, 4000);
}

async function send(method, url, body) {
  try {
    const response = await fetch(url, {
      method,
      headers: body && { 'Content-Type': 'application/json' },
      body: body && JSON.stringify(body)
    });
    if (response.ok) return true;
    say(response.status === 404 ? t.gone : t.error);
  } catch {
    say(t.error);
  }
  return false;
}

// Changes from the station

const apply = {
  station: value => {
    state.station = value;
    drawStation();
  },
  current: value => {
    state.open = value;
    drawStation();
    drawList();
  },
  document: value => {
    const index = state.documents.findIndex(d => d.id === value.id);
    const before = state.documents[index];
    if (before) state.documents[index] = value;
    else state.documents.unshift(value);
    if (before && isBusy(before) && value.state === 'Ready') say(t.isReady(value.name));
    drawStation();
    drawList();
    if (viewed === value.id) drawDialog();
  },
  removed: ({ id }) => {
    state.documents = state.documents.filter(d => d.id !== id);
    if (viewed === id) {
      $('dialog').close();
      say(t.deleted);
    }
    drawStation();
    drawList();
  }
};

let events;
let lastSign;
function connect() {
  events?.close();
  lastSign = Date.now();
  const source = events = new EventSource('api/events');
  let waiting = []; // Changes that arrive while the full state is loading.

  source.addEventListener('ready', async () => {
    lastSign = Date.now();
    waiting = [];
    try {
      const response = await fetch('api/state', { cache: 'no-store' });
      if (!response.ok) throw new Error(response.statusText);
      const loaded = await response.json();
      if (source !== events) return;
      state = loaded;
    } catch {
      if (source === events) lose(); // The timer below connects again.
      return;
    }
    clockOffset = Date.parse(state.now) - Date.now();
    connected = true;
    const missed = waiting;
    waiting = null;
    for (const [type, value] of missed) apply[type](value);
    if (viewed && !find(viewed)) {
      $('dialog').close();
      say(t.gone);
    }
    drawAll();
  });
  source.addEventListener('ping', () => lastSign = Date.now());
  for (const type of Object.keys(apply)) {
    source.addEventListener(type, e => {
      lastSign = Date.now();
      const value = JSON.parse(e.data);
      if (waiting) waiting.push([type, value]);
      else apply[type](value);
    });
  }
  source.onerror = () => {
    if (source === events) lose();
  };
}

function lose() {
  events.close();
  events = null;
  connected = false;
  drawStation();
}

setInterval(() => {
  if (events && Date.now() - lastSign > SILENCE) lose();
  if (!events) connect();
}, 2000);
setInterval(drawTime, 250);
setInterval(drawList, 60_000); // Days and removal dates move on.

// Start and controls

function drawAll() {
  document.documentElement.lang = language;
  document.title = t.title;
  put('language', t.otherLanguage);
  $('language').lang = language === 'de' ? 'en' : 'de';
  $('name').setAttribute('aria-label', t.name);
  for (const [id, text] of Object.entries({ close: t.close, download: t.downloadPdf, delete: t.delete })) {
    $(id).setAttribute('aria-label', text);
    $(id).title = text;
  }
  put('confirm', t.confirm);
  put('cancel', t.cancel);
  put('warning', t.warning);
  $('dialog').setAttribute('aria-label', t.document);
  drawStation();
  drawList();
  drawDialog();
}

$('language').onclick = () => {
  language = language === 'de' ? 'en' : 'de';
  t = texts[language];
  localStorage.setItem('language', language);
  drawAll();
};
$('pause').onclick = () => send('PUT', 'api/paused', { paused: !state.station.paused });
$('finish').onclick = () => send('POST', 'api/finish');
$('list').onclick = e => {
  const { open, retry } = e.target.closest('button')?.dataset ?? {};
  if (open) openDialog(open);
  if (retry) send('POST', `api/documents/${retry}/retry`);
};
$('name').onchange = rename;
$('name').onkeydown = e => {
  if (e.key === 'Enter') e.target.blur();
};
$('close').onclick = () => $('dialog').close();
$('dialog').onclose = () => {
  viewed = null;
  $('sure').close();
};
$('delete').onclick = () => {
  $('sure').showModal();
  $('cancel').focus();
};
$('cancel').onclick = () => $('sure').close();
$('confirm').onclick = () => {
  $('sure').close();
  // The document's dialog closes when the station reports the removal.
  send('DELETE', documentUrl(find(viewed)));
};

drawAll();
connect();
