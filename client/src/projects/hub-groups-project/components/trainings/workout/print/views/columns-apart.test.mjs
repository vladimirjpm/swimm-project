// Тесты вида columns-apart (хендофф 14.12, §7): страницы берутся из `numbers-pages.ts` без своей копии, заглушка
// главных — узкая колонка со стрелкой всегда вправо, полоса возврата — LTR и только когда есть номер.
// Разметку (tsx) без React не рисуем — читаем исходники. Запуск: `npm --prefix client test`.

import '../../ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
const { numbersPages } = await import('./numbers-pages.ts');
const { toSheetModel } = await import('../print-sheet-model.ts');

const read = (name) => fs.readFileSync(new URL(name, import.meta.url), 'utf8');
const set = (title, main = false) => ({
  title, repeat: 1, level_ids: null, ...(main ? { main: true } : {}),
  lines: [{ reps: 1, distance: 100, text: 'free', intensity: null, per_level: null }],
});
const pages = (sets) =>
  numbersPages(toSheetModel({ workout: { sets }, levelId: null, level: { rank: 2, name: 'I' }, groupName: 'G' }), 'numbers-main-apart');

test('вид берёт страницы у numbersPages(..., "numbers-main-apart"), без заглушки-плейсхолдера', () => {
  const src = read('./columns-main-apart-view.tsx');
  assert.match(src, /numbersPages\(model, 'numbers-main-apart'\)/);
  assert.doesNotMatch(src, /placeholder/i);
  assert.match(src, /label="Columns apart"/);
});

test('номер полосы возврата: первый обычный сет после последнего главного; после главных ничего — null', () => {
  const [, back] = pages([set('a'), set('m', true), set('n', true), set('b'), set('c')]);
  assert.equal(back.pageMark, '2 / 2');
  assert.equal(back.backNextNo, 4);
  const [, last] = pages([set('a'), set('m', true)]);
  assert.equal(last.backNextNo, null, 'после главных ничего нет — полосы нет');
});

test('заглушка: узкая колонка flex 0 0 auto, стрелка только вправо; полоса — LTR, без номера не рисуется', () => {
  const stub = read('./columns-stub.tsx');
  assert.match(stub, /flex="0 0 auto"/);
  assert.match(stub, /className="is-stub"/);
  assert.match(stub, /<PrintArrow dir="right" \/>/);
  assert.equal((stub.match(/<PrintArrow dir="left" \/>/g) ?? []).length, 1, 'влево — только стрелка полосы возврата');
  assert.match(stub, /className="wprc-foot" dir="ltr"/);
  assert.match(stub, /nextNo == null \? null/);
  const css = read('./columns-sheet.css');
  assert.match(css, /\.wprc-col\.is-stub\s*\{\s*flex:\s*0 0 auto;/);
  assert.match(css, /\.wprc-stub\s*\{[^}]*direction:\s*ltr;/);
});
