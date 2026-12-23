// node --test tools/loglig-downloader/test/
// «Входящие» Azure: ссылка доступа, адреса, поиск папки соревнования, имена файлов в папке.
import test from 'node:test';
import assert from 'node:assert/strict';
import { createRequire } from 'node:module';

const require = createRequire(import.meta.url);
const { sasParts, blobUrl, listUrl, parseList, pickFolder } = require('../inbox.js');
const { collect, inboxPath } = require('../collect.js');

const SAS = 'https://swimhubinbox.blob.core.windows.net/inbox?spr=https&sv=2026-04-06&si=p&sr=c&sig=abc%2Bdef%3D';

test('ссылка доступа: контейнер и подпись как есть', () => {
  const p = sasParts('  ' + SAS + ' ');
  assert.equal(p.base, 'https://swimhubinbox.blob.core.windows.net/inbox');
  assert.equal(p.query, 'spr=https&sv=2026-04-06&si=p&sr=c&sig=abc%2Bdef%3D');
});

test('ссылка доступа: чужой адрес, http, без подписи, без контейнера — отказ', () => {
  assert.throws(() => sasParts('https://evil.example/inbox?sig=1'));
  assert.throws(() => sasParts('https://swimhubinbox.blob.core.windows.net.evil.example/inbox?sig=1'));
  assert.throws(() => sasParts('http://swimhubinbox.blob.core.windows.net/inbox?sig=1'));
  assert.throws(() => sasParts('https://swimhubinbox.blob.core.windows.net/inbox?sv=1'));
  assert.throws(() => sasParts('https://swimhubinbox.blob.core.windows.net/?sig=1'));
  assert.throws(() => sasParts(''));
});

test('адрес файла: иврит и пробелы в папке кодируются, «/» остаётся', () => {
  const u = blobUrl(SAS, 'ISR/20261222_comp16923_loglig16174_ארנה א/takanon.pdf');
  assert.ok(u.startsWith('https://swimhubinbox.blob.core.windows.net/inbox/ISR/20261222_comp16923_loglig16174_%D7%90'));
  assert.ok(u.includes('%20'));
  assert.ok(u.endsWith('/takanon.pdf?spr=https&sv=2026-04-06&si=p&sr=c&sig=abc%2Bdef%3D'));
});

test('список папок: адрес запроса и разбор ответа', () => {
  assert.ok(listUrl(SAS, '').includes('?restype=container&comp=list&prefix=ISR%2F&delimiter=%2F&spr=https'));
  assert.ok(listUrl(SAS, 'a b').includes('&marker=a%20b&'));
  const xml = '<EnumerationResults><Blobs><Blob><Name>ISR/_readme.txt</Name></Blob>'
    + '<BlobPrefix><Name>ISR/_cards/</Name></BlobPrefix>'
    + '<BlobPrefix><Name>ISR/20261210_comp16929_loglig16322_a &amp; b/</Name></BlobPrefix>'
    + '</Blobs><NextMarker>m1</NextMarker></EnumerationResults>';
  assert.deepEqual(parseList(xml), { folders: ['ISR/_cards/', 'ISR/20261210_comp16929_loglig16322_a & b/'], marker: 'm1' });
  assert.equal(parseList('<EnumerationResults><Blobs /><NextMarker /></EnumerationResults>').marker, '');
});

test('папка соревнования — по номеру loglig целиком', () => {
  const folders = ['ISR/_loglig16174_x/', 'ISR/20261222_comp16923_loglig161740_x/',
    'ISR/20261222_comp16923_loglig16174_ארנה/', 'ISR/20261210_comp16929_loglig16322/'];
  assert.equal(pickFolder(folders, 16174), 'ISR/20261222_comp16923_loglig16174_ארנה/');
  assert.equal(pickFolder(folders, 16322), 'ISR/20261210_comp16929_loglig16322/');
  assert.equal(pickFolder(folders, 1617), null);
});

test('имена во «Входящих»: то, что сайт узнаёт, и служебные с «_»', () => {
  const items = collect([
    'https://loglig.com/Leagues/ExportSwimmingCompetitionResults?competitionId=9',
    '/LeagueTable/ShowLeagueDoc/5', '/LeagueTable/GenerateSwimmingAllStartList?competitionId=9',
    '/LeagueTable/AthleticsDisciplineResults/77?isModal=True', '/LeagueTable/AthleticsDisciplineResultsByHeat/77?isModal=True',
    '/LeagueTable/StartList/77?isModal=True'], 9, 'https://loglig.com:2053');
  const folder = 'ISR/20261222_comp1_loglig9_x/';
  assert.deepEqual(items.map(i => inboxPath(i, folder)), [
    folder + 'results.pdf', folder + 'takanon.pdf', folder + 'start-list.pdf', folder + '_splits-77.pdf',
    'ISR/_pages/event-77.html', folder + '_heats-77.html', folder + '_startlist-77.html']);
  // Папки нет: в папку соревнования класть некуда, страницы результатов — есть куда.
  assert.deepEqual(items.map(i => inboxPath(i, null)), [null, null, null, null, 'ISR/_pages/event-77.html', null, null]);
});
