// Юнит-тесты листов вида `blocks-main-apart` (хендофф 14.12, §7): разбиение то же, что у `numbers-main-apart`.
// Запуск: `npm --prefix client test`.

import '../../ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const { blocksApartPages } = await import('./blocks-apart-pages.ts');
const { numbersPages } = await import('./numbers-pages.ts');
const { toSheetModel } = await import('../print-sheet-model.ts');

const line = (reps, distance, text, sendOff = null) => ({
  reps, distance, text, intensity: null, per_level: sendOff ? { 37: { send_off: sendOff, reps: null } } : null,
});
const set = (title, lines, main = false) => ({ title, repeat: 1, level_ids: null, lines, ...(main ? { main: true } : {}) });
const model = (sets) =>
  toSheetModel({ workout: { note: 'note', sets }, levelId: 37, level: { rank: 2, name: 'Intermediate' }, groupName: 'G' });
const shape = (p) => p.items.map((it) => (it.kind === 'cube' ? it.cube.no : `stub${it.nos.join('')}`));

test('blocksApartPages: страница 1 — все сеты, главные группой — одна заглушка; страница 2 — только главные, «Next» после них', () => {
  const m = model([
    set(null, [line(1, 200, 'free')]),
    set('main', [line(4, 100, 'row', 'rest :20')], true),
    set('main 2', [line(2, 100, 'row')], true),
    set(null, [line(1, 100, 'easy')]),
  ]);
  const [p1, p2] = blocksApartPages(m);
  assert.deepEqual(shape(p1), [1, 'stub23', 4]);
  assert.equal(p1.pageMark, '1 / 2');
  assert.equal(p1.backNextNo, null);
  assert.equal(p1.note, 'note');
  assert.deepEqual(shape(p2), [2, 3]);
  assert.equal(p2.pageMark, '2 / 2');
  assert.equal(p2.backNextNo, 4);
  assert.equal(p2.note, null);
  // подпись «R = …» — по сетам своей страницы: на странице 1 времени нет, на странице 2 — отдых
  assert.deepEqual(p1.legend, []);
  assert.deepEqual(p2.legend.map((l) => l.sign), ['R']);
  assert.deepEqual(blocksApartPages(m), numbersPages(m, 'numbers-main-apart'));
});

test('blocksApartPages: главный–обычный–главный — две заглушки на своих местах', () => {
  const m = model([set('a', [line(1, 100, 'x')], true), set(null, [line(1, 50, 'y')]), set('b', [line(1, 200, 'z')], true)]);
  assert.deepEqual(shape(blocksApartPages(m)[0]), ['stub1', 2, 'stub3']);
});

test('blocksApartPages: после главных ничего нет — полосы возврата нет; нет главного или обычного — вид недоступен', () => {
  const tail = model([set(null, [line(1, 200, 'free')]), set('main', [line(1, 400, 'row')], true)]);
  assert.equal(blocksApartPages(tail)[1].backNextNo, null);
  assert.deepEqual(blocksApartPages(model([set(null, [line(1, 200, 'free')])])), []);
  assert.deepEqual(blocksApartPages(model([set('main', [line(1, 200, 'free')], true)])), []);
});
