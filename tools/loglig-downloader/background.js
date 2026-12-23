// Фоновая часть: то, что страница сама сделать не может.
//  download   — сохранить готовое содержимое (data:-адрес) штатным загрузчиком Chrome;
//  fetch      — получить файл с другого адреса (PDF результатов на loglig.com:443), со статусом и Retry-After;
//  findFolder — найти папку соревнования во «Входящих» Azure по номеру loglig;
//  upload     — положить файл во «Входящие».
importScripts('inbox.js');
const Inbox = globalThis.LogligInbox;

const waiting = new Map(); // id загрузки → ответ странице

chrome.runtime.onMessage.addListener((msg, _sender, sendResponse) => {
  if (!msg) return false;
  if (msg.type === 'download') { download(msg, sendResponse); return true; }
  const job = msg.type === 'fetch' ? fetchFile(msg)
    : msg.type === 'findFolder' ? findFolder(msg)
    : msg.type === 'upload' ? upload(msg)
    : null;
  if (!job) return false;
  job.then(sendResponse, e => sendResponse({ ok: false, error: String((e && e.message) || e) }));
  return true; // ответ придёт позже
});

function download(msg, sendResponse) {
  chrome.downloads.download(
    { url: msg.url, filename: msg.filename, conflictAction: 'overwrite', saveAs: false },
    id => {
      if (chrome.runtime.lastError || id === undefined) {
        sendResponse({ ok: false, error: chrome.runtime.lastError?.message || 'загрузка не началась' });
        return;
      }
      waiting.set(id, sendResponse);
    });
}

chrome.downloads.onChanged.addListener(delta => {
  const reply = waiting.get(delta.id);
  if (!reply || !delta.state) return;
  if (delta.state.current === 'complete') {
    waiting.delete(delta.id);
    reply({ ok: true });
  } else if (delta.state.current === 'interrupted') {
    waiting.delete(delta.id);
    reply({ ok: false, error: delta.error?.current || 'загрузка оборвалась' });
  }
});

function toDataUrl(buf, type) {
  const bytes = new Uint8Array(buf);
  let bin = '';
  for (let i = 0; i < bytes.length; i += 0x8000) bin += String.fromCharCode.apply(null, bytes.subarray(i, i + 0x8000));
  return 'data:' + (type || 'application/octet-stream') + ';base64,' + btoa(bin);
}

async function fetchFile({ url }) {
  if (new URL(url).hostname !== 'loglig.com') throw new Error('чужой адрес');
  const resp = await fetch(url, { credentials: 'include' });
  const out = {
    ok: true, status: resp.status,
    retryAfter: Number(resp.headers.get('Retry-After')) || 0,
    contentType: resp.headers.get('Content-Type') || '',
  };
  if (resp.ok) out.dataUrl = toDataUrl(await resp.arrayBuffer(), out.contentType.split(';')[0]);
  return out;
}

async function findFolder({ sasUrl, logligId }) {
  let marker = '';
  do {
    const resp = await fetch(Inbox.listUrl(sasUrl, marker));
    if (!resp.ok) return { ok: false, error: 'Azure: список папок — HTTP ' + resp.status };
    const page = Inbox.parseList(await resp.text());
    const folder = Inbox.pickFolder(page.folders, logligId);
    if (folder) return { ok: true, folder };
    marker = page.marker;
  } while (marker);
  return { ok: true, folder: null };
}

async function upload({ sasUrl, path, dataUrl, contentType }) {
  const body = await (await fetch(dataUrl)).blob();
  const resp = await fetch(Inbox.blobUrl(sasUrl, path), {
    method: 'PUT',
    headers: { 'x-ms-blob-type': 'BlockBlob', 'x-ms-blob-content-type': contentType || 'application/octet-stream' },
    body,
  });
  return resp.status === 201 ? { ok: true } : { ok: false, error: 'Azure: HTTP ' + resp.status };
}
