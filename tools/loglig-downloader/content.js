// Панель на странице соревнования loglig: что качать, сколько файлов, параметры, кнопка, ход очереди.
// Правила (docs/loglig-429.md): запросы строго по одному, пауза между ними, на первом 429 — стоп и
// никаких запросов до срока «закрыто до»; дневной потолок.
(async () => {
  'use strict';
  const C = globalThis.LogligCollect;
  const logligId = C && C.idFromPath(location.pathname);
  if (!logligId || document.getElementById('lld-panel')) return;

  const MIN_PAUSE_SEC = 5;        // меньше не даём
  const JITTER = 0.2;             // к паузе добавляется случайные 0–20%
  const FALLBACK_BLOCK_MIN = 180; // 429 без Retry-After
  const MAX_BLOCK_DAYS = 14;      // потолок срока из Retry-After
  const ERRORS_IN_ROW_STOP = 3;
  const BLOCK_PAGE_RX = /גישה אוטומטית חסומה|יותר מדי בקשות/;

  const DEFAULTS = {
    pauseSec: 60,
    dayCap: 60,
    saveDisk: true,  // класть в Загрузки
    upload: false,   // класть во «Входящие» Azure
    groups: Object.fromEntries(C.GROUPS.map(g => [g.key, g.on])),
  };

  // ── Память расширения ──────────────────────────────────────────────────────────────────────────
  const saved = await chrome.storage.local.get(['settings', 'done', 'day', 'blockedUntil', 'lastRequestAt', 'sasUrl']);
  let sasUrl = saved.sasUrl || '';   // ссылка доступа к «Входящим»; живёт только в памяти расширения
  let compFolder = null;             // папка соревнования во «Входящих», ищется перед стартом
  const settings = Object.assign({}, DEFAULTS, saved.settings || {});
  settings.groups = Object.assign({}, DEFAULTS.groups, (saved.settings && saved.settings.groups) || {});
  let blockedUntil = saved.blockedUntil || 0;
  let lastRequestAt = saved.lastRequestAt || 0;
  let day = saved.day || { date: '', count: 0 };
  const doneKey = String(logligId);
  let done = (saved.done && saved.done[doneKey]) || {}; // имя файла → 'saved' | 'empty'

  const today = () => new Date().toLocaleDateString('sv-SE'); // ГГГГ-ММ-ДД по местному времени
  function rollDay() { if (day.date !== today()) day = { date: today(), count: 0 }; }
  rollDay();

  async function saveDone() {
    const cur = (await chrome.storage.local.get('done')).done || {};
    cur[doneKey] = done;
    await chrome.storage.local.set({ done: cur });
  }

  // ── Список файлов ──────────────────────────────────────────────────────────────────────────────
  const hrefs = [...document.querySelectorAll('a[href]')].map(a => a.getAttribute('href'));
  const all = C.collect(hrefs, logligId, location.origin);
  const selected = () => all.filter(i => settings.groups[i.group]);
  const remaining = () => selected().filter(i => !done[i.filename]);

  // ── Разметка ───────────────────────────────────────────────────────────────────────────────────
  const el = (tag, cls, text) => {
    const n = document.createElement(tag);
    if (cls) n.className = cls;
    if (text !== undefined) n.textContent = text;
    return n;
  };
  const panel = el('div'); panel.id = 'lld-panel';
  const head = el('div', 'lld-head');
  const headTitle = el('span', '', 'Скачать файлы · ' + logligId);
  const headCount = el('span');
  head.append(headTitle, headCount);
  const body = el('div', 'lld-body');
  panel.append(head, body);
  head.addEventListener('click', () => panel.classList.toggle('lld-closed'));

  const groupBoxes = {};
  for (const g of C.GROUPS) {
    const n = all.filter(i => i.group === g.key).length;
    const row = el('label', n ? '' : 'lld-off');
    const box = el('input'); box.type = 'checkbox';
    box.checked = !!settings.groups[g.key] && n > 0; box.disabled = n === 0;
    box.addEventListener('change', () => { settings.groups[g.key] = box.checked; saveSettings(); refresh(); });
    row.append(box, el('span', '', g.label), el('span', 'lld-n', String(n)));
    body.append(row);
    groupBoxes[g.key] = box;
  }

  const total = el('div', 'lld-total');
  const totalMain = el('span'); const totalSub = el('small');
  total.append(totalMain, totalSub);
  body.append(total);

  const params = el('div', 'lld-params');
  const pauseIn = numberInput(settings.pauseSec, MIN_PAUSE_SEC, 3600);
  const capIn = numberInput(settings.dayCap, 1, 1000);
  params.append(el('span', '', 'Пауза между файлами, сек'), pauseIn, el('span', '', 'Потолок запросов в день'), capIn);
  body.append(params);
  pauseIn.addEventListener('change', () => { settings.pauseSec = clamp(pauseIn, MIN_PAUSE_SEC, 3600); saveSettings(); refresh(); });
  capIn.addEventListener('change', () => { settings.dayCap = clamp(capIn, 1, 1000); saveSettings(); refresh(); });

  // Куда класть: диск и/или «Входящие» Azure.
  const diskRow = el('label'); const diskBox = el('input'); diskBox.type = 'checkbox'; diskBox.checked = !!settings.saveDisk;
  diskRow.append(diskBox, el('span', '', 'Сохранять в Загрузки/loglig/' + logligId + '/'));
  const upRow = el('label'); const upBox = el('input'); upBox.type = 'checkbox'; upBox.checked = !!settings.upload;
  upRow.append(upBox, el('span', '', 'Класть во «Входящие» Azure'));
  const sasIn = el('input', 'lld-sas'); sasIn.type = 'password'; sasIn.placeholder = 'ссылка доступа (SAS) к контейнеру inbox';
  sasIn.value = sasUrl; sasIn.autocomplete = 'off';
  const folderLine = el('div', 'lld-folder');
  body.append(diskRow, upRow, sasIn, folderLine);
  diskBox.addEventListener('change', () => { settings.saveDisk = diskBox.checked; saveSettings(); refresh(); });
  upBox.addEventListener('change', () => { settings.upload = upBox.checked; saveSettings(); refresh(); });
  sasIn.addEventListener('change', () => {
    sasUrl = sasIn.value.trim(); compFolder = null; folderLine.textContent = '';
    chrome.storage.local.set({ sasUrl }); refresh();
  });

  const buttons = el('div', 'lld-buttons');
  const goBtn = el('button', 'lld-go', 'Скачать');
  const stopBtn = el('button', '', 'Стоп');
  buttons.append(goBtn, stopBtn);
  body.append(buttons);

  const status = el('div', 'lld-status');
  const bar = el('div', 'lld-bar'); const barFill = el('div'); bar.append(barFill);
  const log = el('ul', 'lld-log');
  const resetBtn = el('button', 'lld-link', 'Забыть скачанное по этому соревнованию');
  body.append(status, bar, log, resetBtn);
  document.body.append(panel);

  function numberInput(value, min, max) {
    const i = el('input'); i.type = 'number'; i.min = min; i.max = max; i.value = value; return i;
  }
  function clamp(input, min, max) {
    const v = Math.min(max, Math.max(min, Math.round(Number(input.value) || min)));
    input.value = v; return v;
  }
  function saveSettings() { chrome.storage.local.set({ settings }); }

  // ── Состояние очереди ──────────────────────────────────────────────────────────────────────────
  let running = false;
  let stopAsked = false;
  let runTotal = 0, runDone = 0;

  const fmtTime = ms => new Date(ms).toLocaleString('ru-RU', { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
  function fmtDuration(sec) {
    sec = Math.max(0, Math.round(sec));
    const h = Math.floor(sec / 3600), m = Math.floor((sec % 3600) / 60), s = sec % 60;
    return h ? `${h} ч ${m} мин` : m ? `${m} мин ${s} с` : `${s} с`;
  }
  function setStatus(text, bad) { status.textContent = text; status.classList.toggle('lld-bad', !!bad); }
  function addLog(text, bad) {
    const li = el('li', bad ? 'lld-bad' : '', new Date().toLocaleTimeString('ru-RU') + ' · ' + text);
    log.prepend(li);
  }

  function refresh() {
    rollDay();
    const sel = selected(), left = remaining();
    const have = sel.length - left.length;
    totalMain.textContent = `Всего файлов: ${sel.length}`;
    const eta = left.length ? ` · займёт ≈ ${fmtDuration(left.length * settings.pauseSec * (1 + JITTER / 2))}` : '';
    totalSub.textContent = `уже скачано ${have}, осталось ${left.length}${eta} · сегодня запросов ${day.count} из ${settings.dayCap}`;
    headCount.textContent = running ? `${runDone} / ${runTotal}` : `${left.length} файлов`;
    barFill.style.width = runTotal ? Math.round(100 * runDone / runTotal) + '%' : '0';

    const blocked = Date.now() < blockedUntil;
    const capHit = day.count >= settings.dayCap;
    const noTarget = !settings.saveDisk && !settings.upload;
    const noSas = settings.upload && !sasUrl;
    goBtn.disabled = running || blocked || capHit || left.length === 0 || noTarget || noSas;
    stopBtn.disabled = !running;
    for (const g of C.GROUPS) groupBoxes[g.key].disabled = running || !all.some(i => i.group === g.key);
    pauseIn.disabled = capIn.disabled = resetBtn.disabled = diskBox.disabled = upBox.disabled = sasIn.disabled = running;
    sasIn.style.display = settings.upload ? '' : 'none';
    folderLine.style.display = settings.upload ? '' : 'none';
    if (running) return;
    if (noTarget) setStatus('Не выбрано, куда класть файлы', true);
    else if (noSas) setStatus('Вставьте ссылку доступа к «Входящим»', true);
    else if (blocked) setStatus(`loglig закрыл доступ до ${fmtTime(blockedUntil)} — запросов не шлём`, true);
    else if (capHit) setStatus('Дневной потолок выбран — продолжить можно завтра', true);
    else if (!sel.length) setStatus('Ничего не выбрано');
    else if (!left.length) setStatus('Всё выбранное уже скачано');
    else if (!status.textContent || /куда класть|ссылку доступа|Ничего не выбрано|уже скачано/.test(status.textContent)) {
      setStatus('Готово к скачиванию');
    }
  }

  // Ждём до нужного времени, раз в секунду показываем остаток; false — нажали «Стоп».
  async function waitUntil(ts, label) {
    while (Date.now() < ts) {
      if (stopAsked) return false;
      setStatus(`${label} · следующий через ${fmtDuration((ts - Date.now()) / 1000)}`);
      await new Promise(r => setTimeout(r, Math.min(1000, ts - Date.now())));
      chrome.storage.local.set({ runningAt: Date.now() });
    }
    return !stopAsked;
  }

  const send = msg => new Promise(resolve => {
    try {
      chrome.runtime.sendMessage(msg, r => resolve(r || { ok: false, error: chrome.runtime.lastError?.message || 'нет ответа' }));
    } catch (e) { resolve({ ok: false, error: String(e.message || e) }); }
  });

  const toDataUrl = blob => new Promise((resolve, reject) => {
    const fr = new FileReader();
    fr.onload = () => resolve(fr.result); fr.onerror = () => reject(fr.error);
    fr.readAsDataURL(blob);
  });

  function extOf(contentType) {
    const t = (contentType || '').toLowerCase();
    if (t.includes('pdf')) return 'pdf';
    if (t.includes('wordprocessingml')) return 'docx';
    if (t.includes('msword')) return 'doc';
    if (t.includes('html')) return 'html';
    return 'bin';
  }

  function bytesOfDataUrl(dataUrl) {
    const bin = atob(dataUrl.slice(dataUrl.indexOf(',') + 1));
    const bytes = new Uint8Array(bin.length);
    for (let i = 0; i < bin.length; i++) bytes[i] = bin.charCodeAt(i);
    return bytes.buffer;
  }

  // Один запрос к loglig. Итог: ok (buf, type, isPdf) | empty | blocked | forbidden | error.
  async function fetchItem(item) {
    let code, retryAfter, type, buf;
    if (item.via === 'background') {
      // Другой адрес (loglig.com:443): запрос делает фоновая часть.
      const r = await send({ type: 'fetch', url: item.url });
      if (!r.ok) return { status: 'error', text: r.error };
      code = r.status; retryAfter = r.retryAfter; type = r.contentType;
      if (r.dataUrl) buf = bytesOfDataUrl(r.dataUrl);
    } else {
      const init = { credentials: 'include' };
      if (item.method === 'POST') { init.method = 'POST'; init.body = new URLSearchParams(item.form); }
      let resp;
      try { resp = await fetch(item.url, init); } catch (e) { return { status: 'error', text: String(e.message || e) }; }
      code = resp.status; retryAfter = Number(resp.headers.get('Retry-After')) || 0;
      type = resp.headers.get('Content-Type') || '';
      if (resp.ok) buf = await resp.arrayBuffer();
    }
    if (code === 429) return { status: 'blocked', retryAfter };
    if (code === 403) return { status: 'forbidden' };
    if (code < 200 || code > 299 || !buf) return { status: 'error', text: 'HTTP ' + code };
    if (buf.byteLength === 0) return { status: 'empty' };

    const b = new Uint8Array(buf, 0, Math.min(4, buf.byteLength));
    const isPdf = b[0] === 0x25 && b[1] === 0x50 && b[2] === 0x44 && b[3] === 0x46; // %PDF
    if (!isPdf) {
      // Страница отказа может прийти и с кодом 200 — сохранять её как файл нельзя.
      if (buf.byteLength < 300000 && BLOCK_PAGE_RX.test(new TextDecoder().decode(buf))) return { status: 'blocked', retryAfter: 0 };
      if (item.expect === 'pdf') return { status: 'empty' };
    }
    return { status: 'ok', buf, isPdf, type: isPdf ? 'application/pdf' : (type.split(';')[0] || 'application/octet-stream') };
  }

  // Положить полученный файл на диск и/или во «Входящие». Возвращает, куда легло, и ошибки.
  async function store(item, r, inboxPath) {
    const fixExt = name => (item.expect === 'any' && !r.isPdf) ? name.replace(/\.pdf$/, '.' + extOf(r.type)) : name;
    const dataUrl = await toDataUrl(new Blob([r.buf], { type: r.type }));
    const where = [], errors = [];
    if (settings.saveDisk) {
      const s = await send({ type: 'download', url: dataUrl, filename: fixExt(item.filename) });
      if (s.ok) where.push('диск'); else errors.push('диск: ' + s.error);
    }
    if (inboxPath) {
      const u = await send({ type: 'upload', sasUrl, path: fixExt(inboxPath), dataUrl, contentType: r.type });
      if (u.ok) where.push('Azure'); else errors.push(u.error);
    }
    return { where, errors };
  }

  // Перед стартом: один запрос к Azure — есть ли папка этого соревнования.
  async function findCompFolder() {
    const r = await send({ type: 'findFolder', sasUrl, logligId });
    if (!r.ok) { setStatus(r.error, true); return false; }
    compFolder = r.folder;
    folderLine.textContent = compFolder
      ? 'Папка: inbox/' + compFolder
      : 'Папки соревнования во «Входящих» нет — туда уйдут только страницы результатов (ISR/_pages/)';
    return true;
  }

  async function run() {
    // Очередь одна на браузер: вторая вкладка не стартует, пока первая отмечается.
    const other = (await chrome.storage.local.get('runningAt')).runningAt || 0;
    if (Date.now() - other < 60000) { setStatus('Очередь уже идёт в другой вкладке', true); return; }

    if (settings.upload && !(await findCompFolder())) return;

    running = true; stopAsked = false;
    const queue = remaining();
    runTotal = queue.length; runDone = 0;
    let errorsInRow = 0, stopText = '', stopBad = false;
    refresh();

    for (const item of queue) {
      const name = item.filename.split('/').pop();
      rollDay();
      if (day.count >= settings.dayCap) { stopText = 'Дневной потолок выбран — продолжить можно завтра'; stopBad = true; break; }

      // Класть некуда (диск выключен, папки соревнования нет) — запрос к loglig не тратим.
      const inboxPath = settings.upload ? C.inboxPath(item, compFolder) : null;
      if (!settings.saveDisk && !inboxPath) {
        addLog(`${name}: пропущен — папки соревнования во «Входящих» нет`, true);
        runDone++; refresh();
        continue;
      }

      const pauseMs = settings.pauseSec * 1000 * (1 + Math.random() * JITTER);
      lastRequestAt = (await chrome.storage.local.get('lastRequestAt')).lastRequestAt || lastRequestAt;
      if (!(await waitUntil(lastRequestAt + pauseMs, `${runDone} / ${runTotal}`))) { stopText = 'Остановлено'; break; }

      setStatus(`${runDone + 1} / ${runTotal} · качаю ${name}`);
      lastRequestAt = Date.now(); day.count++;
      await chrome.storage.local.set({ lastRequestAt, day, runningAt: Date.now() });
      const r = await fetchItem(item);

      if (r.status === 'blocked') {
        const sec = r.retryAfter > 0 ? Math.min(r.retryAfter, MAX_BLOCK_DAYS * 86400) : FALLBACK_BLOCK_MIN * 60;
        blockedUntil = Date.now() + sec * 1000;
        await chrome.storage.local.set({ blockedUntil });
        addLog(`${name}: отказ 429` + (r.retryAfter ? `, Retry-After ${r.retryAfter} с` : ', срок не назван'), true);
        stopText = `loglig закрыл доступ до ${fmtTime(blockedUntil)} — запросов не шлём`; stopBad = true;
        break;
      }
      if (r.status === 'forbidden') {
        addLog(`${name}: отказ 403`, true);
        stopText = 'loglig ответил 403 — остановлено'; stopBad = true;
        break;
      }
      if (r.status === 'error') {
        addLog(`${name}: ${r.text}`, true);
        if (++errorsInRow >= ERRORS_IN_ROW_STOP) { stopText = `${ERRORS_IN_ROW_STOP} ошибки подряд — остановлено`; stopBad = true; break; }
      } else if (r.status === 'empty') {
        errorsInRow = 0;
        done[item.filename] = 'empty';
        await saveDone();
        addLog(`${name}: файла нет`);
      } else {
        // Запрос к loglig удался. Легло хоть куда-то — второй раз не качаем; сбой одного места — в журнал.
        errorsInRow = 0;
        const s = await store(item, r, inboxPath);
        for (const e of s.errors) addLog(`${name}: не легло — ${e}`, true);
        if (s.where.length) {
          done[item.filename] = 'saved';
          await saveDone();
          addLog(`${name}: ${s.where.join(' + ')} (${Math.round(r.buf.byteLength / 1024)} КБ)`);
        } else if (s.errors.some(e => e.startsWith('Azure'))) {
          stopText = 'Azure не принял файл — остановлено'; stopBad = true;
          break;
        }
      }
      runDone++;
      refresh();
    }

    running = false;
    await chrome.storage.local.set({ runningAt: 0 });
    setStatus(stopText || `Готово: ${runDone} из ${runTotal}`, stopBad);
    refresh();
  }

  goBtn.addEventListener('click', () => { if (!running) run(); });
  stopBtn.addEventListener('click', () => { stopAsked = true; setStatus('Останавливаю…'); });
  resetBtn.addEventListener('click', async () => {
    if (running) return;
    done = {}; await saveDone(); status.textContent = ''; refresh();
  });
  window.addEventListener('beforeunload', () => { if (running) chrome.storage.local.set({ runningAt: 0 }); });

  refresh();
})();
