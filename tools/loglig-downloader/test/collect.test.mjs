// node --test tools/loglig-downloader/test/collect.test.mjs
// Разбор ссылок на сохранённой странице соревнования loglig (та же, что в тестах сервера).
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { createRequire } from 'node:module';
import { fileURLToPath } from 'node:url';

const require = createRequire(import.meta.url);
const { collect, idFromPath, GROUPS } = require('../collect.js');

const fixture = fileURLToPath(new URL(
  '../../../server/Swimm.Tests/Fixtures/Loglig/loglig-disciplines-14668.html', import.meta.url));
const html = readFileSync(fixture, 'utf8');
const hrefs = [...html.matchAll(/href="([^"]*)"/g)].map(m => m[1].replaceAll('&amp;', '&'));
const items = collect(hrefs, 14668, 'https://loglig.com:2053');
const of = key => items.filter(i => i.group === key);

test('номер соревнования из адреса', () => {
  assert.equal(idFromPath('/LeagueTable/AthleticsDisciplines/16174'), 16174);
  assert.equal(idFromPath('/LeagueTable/Other/1'), null);
});

test('по одному файлу на верхние кнопки', () => {
  assert.equal(of('res').length, 1);
  assert.equal(of('res')[0].via, 'background'); // loglig.com:443 — другой адрес
  assert.equal(of('res')[0].filename, 'loglig/14668/res-14668.pdf');
  assert.equal(of('takanon')[0].url, 'https://loglig.com:2053/LeagueTable/ShowLeagueDoc/3185');
  assert.equal(of('takanon')[0].filename, 'loglig/14668/takanon-3185.pdf');
  assert.equal(new URL(of('sl')[0].url).searchParams.get('SelectedDate'), 'הכל');
});

test('26 дисциплин: промежуточные — POST с номером дисциплины, страницы — по одной', () => {
  for (const key of ['splits', 'results', 'heats', 'startlists']) assert.equal(of(key).length, 26, key);
  const s = of('splits')[0];
  assert.equal(s.method, 'POST');
  assert.equal(s.url, 'https://loglig.com:2053/LeagueTable/ExportSwimmingDisciplineResults?leagueId=14668&IsSplitResults=True');
  assert.equal(s.form.DisciplineCompetitionId, '79372');
  assert.equal(s.filename, 'loglig/14668/splits-14668-79372.pdf');
  assert.equal(s.via, 'fetch');
});

test('имена файлов не повторяются, группы известные', () => {
  assert.equal(new Set(items.map(i => i.filename)).size, items.length);
  const keys = new Set(GROUPS.map(g => g.key));
  assert.ok(items.every(i => keys.has(i.group)));
  assert.equal(items.length, 3 + 26 * 4);
});

test('страница без кнопок — пустой список', () => {
  assert.deepEqual(collect(['/', 'https://loglig.com', '::плохой адрес'], 1, 'https://loglig.com:2053'), []);
});
