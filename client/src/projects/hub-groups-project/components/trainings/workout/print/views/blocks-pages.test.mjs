// Юнит-тесты листа вида `blocks` (хендофф 14.12, §5): один лист со всеми сетами, колонки текста строки.
// Запуск: `npm --prefix client test`.

import '../../ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const { blocksPages, blocksTextSpan, blocksTextClass } = await import('./blocks-pages.ts');
const { toSheetModel } = await import('../print-sheet-model.ts');

const line = (reps, distance, text, sendOff = null) => ({
  reps, distance, text, intensity: null, per_level: sendOff ? { 37: { send_off: sendOff, reps: null } } : null,
});
const set = (title, lines, main = false) => ({ title, repeat: 1, level_ids: null, lines, ...(main ? { main: true } : {}) });
const model = (sets) =>
  toSheetModel({ workout: { note: null, sets }, levelId: 37, level: { rank: 2, name: 'Intermediate' }, groupName: 'G' });

test('blocksPages: один лист со всеми сетами по порядку, главный — на своём месте, без метки страницы и полос', () => {
  const m = model([
    set(null, [line(1, 200, 'free')]),
    set('מרכזי', [line(4, 100, 'חתירה', 'rest :20')], true),
    set(null, [line(1, 100, 'easy')]),
  ]);
  const pages = blocksPages(m);
  assert.equal(pages.length, 1);
  const [p] = pages;
  assert.deepEqual(p.items.map((it) => (it.kind === 'cube' ? it.cube.no : 'stub')), [1, 2, 3]);
  assert.equal(p.items[1].cube.main, true);
  assert.equal(p.pageMark, null);
  assert.equal(p.nextMainNo, null);
  assert.equal(p.backNextNo, null);
  assert.deepEqual(p.legend.map((l) => l.sign), ['R'], 'подпись — только то, что есть на листе');
});

test('blocksPages: без сетов — один пустой лист (вид доступен всегда)', () => {
  const pages = blocksPages(model([]));
  assert.equal(pages.length, 1);
  assert.deepEqual(pages[0].items, []);
});

test('blocksTextSpan / blocksTextClass: без времени — до конца строки; без дистанции — с начала строки', () => {
  assert.deepEqual(blocksTextSpan({ head: '4×100', time: 'R:0:20' }), { wide: false, toEnd: false });
  assert.deepEqual(blocksTextSpan({ head: '200', time: '' }), { wide: false, toEnd: true });
  assert.deepEqual(blocksTextSpan({ head: '', time: '@1:45' }), { wide: true, toEnd: false });
  assert.deepEqual(blocksTextSpan({ head: '', time: '' }), { wide: true, toEnd: true });
  assert.equal(blocksTextClass({ head: '4×100', time: 'R:0:20' }), 'wpb-text');
  assert.equal(blocksTextClass({ head: '200', time: '' }), 'wpb-text is-to-end');
  assert.equal(blocksTextClass({ head: '', time: '' }), 'wpb-text is-wide is-to-end');
});

test('blocksTextSpan на модели: строка без времени у уровня и пояснение без дистанции', () => {
  const m = model([set(null, [line(1, 200, 'free'), line(1, null, 'zinukim'), line(4, 50, 'kick', ':30')])]);
  const spans = m.cubes[0].lines.map(blocksTextSpan);
  assert.deepEqual(spans, [{ wide: false, toEnd: true }, { wide: true, toEnd: true }, { wide: false, toEnd: false }]);
});
