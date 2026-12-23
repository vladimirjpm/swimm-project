// «Входящие» Azure (docs/plans/azure-inbox-plan.md): разбор ссылки доступа, адрес файла, поиск папки соревнования
// в ответе «список». Чистые функции; работают в фоновой части расширения (importScripts) и в node (тест).
(function (root) {
  'use strict';

  const HOST = 'swimhubinbox.blob.core.windows.net';
  const COUNTRY = 'ISR/';

  /** Ссылка SAS на контейнер → адрес контейнера и строка подписи. Чужой адрес — ошибка. */
  function sasParts(sasUrl) {
    let u;
    try { u = new URL(String(sasUrl || '').trim()); } catch { throw new Error('ссылка доступа не разобралась'); }
    if (u.protocol !== 'https:' || u.hostname !== HOST) throw new Error('ссылка доступа не от ' + HOST);
    const container = u.pathname.replace(/^\/+|\/+$/g, '');
    if (!container || container.includes('/')) throw new Error('в ссылке доступа нет контейнера');
    if (!u.searchParams.get('sig')) throw new Error('в ссылке доступа нет подписи');
    return { base: u.origin + '/' + container, query: u.search.slice(1) };
  }

  /** Адрес файла в контейнере по пути вида ISR/папка/файл.pdf. */
  function blobUrl(sasUrl, path) {
    const p = sasParts(sasUrl);
    return p.base + '/' + path.split('/').map(encodeURIComponent).join('/') + '?' + p.query;
  }

  /** Адрес запроса «папки страны», marker — продолжение длинного списка. */
  function listUrl(sasUrl, marker) {
    const p = sasParts(sasUrl);
    return p.base + '?restype=container&comp=list&prefix=' + encodeURIComponent(COUNTRY) + '&delimiter=%2F'
      + (marker ? '&marker=' + encodeURIComponent(marker) : '') + '&' + p.query;
  }

  const unescapeXml = s => s.replace(/&lt;/g, '<').replace(/&gt;/g, '>').replace(/&quot;/g, '"')
    .replace(/&apos;/g, "'").replace(/&amp;/g, '&');

  /** Из ответа «список»: папки (с «/» в конце) и метка продолжения. */
  function parseList(xml) {
    const folders = [...xml.matchAll(/<BlobPrefix>\s*<Name>([^<]*)<\/Name>/g)].map(m => unescapeXml(m[1]));
    const next = /<NextMarker>([^<]+)<\/NextMarker>/.exec(xml);
    return { folders, marker: next ? unescapeXml(next[1]) : '' };
  }

  /** Папка соревнования по номеру loglig в её имени (…_loglig16174_…); служебные («_…») не берём. */
  function pickFolder(folders, logligId) {
    const rx = new RegExp('(^|_)loglig' + Number(logligId) + '(_|$)', 'i');
    return folders.find(f => {
      const name = f.slice(COUNTRY.length).replace(/\/$/, '');
      return f.startsWith(COUNTRY) && !name.startsWith('_') && rx.test(name);
    }) || null;
  }

  const api = { HOST, sasParts, blobUrl, listUrl, parseList, pickFolder };
  if (typeof module !== 'undefined' && module.exports) module.exports = api;
  else root.LogligInbox = api;
})(globalThis);
