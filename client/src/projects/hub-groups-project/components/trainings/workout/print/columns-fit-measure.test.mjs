// Юнит-тесты замера вида `columns` без браузера (хендофф 14.12 §8): поддельные колонки, у которых высота
// шапки и пунктов и ширина слов растут вместе со шрифтом. Запуск: `npm --prefix client test`.

import '../ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const { columnNeed, columnsFitNow, fitColumnsSheet, overhang, COL_ATTR, COL_BODY_ATTR, COL_FILL_ATTR } = await import('./columns-fit-measure.ts');
const { FIT_AREA_ATTR, FIT_BOX_ATTR, FIT_X_ATTR } = await import('./sheet-fit-measure.ts');
const { F_FLOOR, F_MAX } = await import('./print-fit.ts');

/** Поля и промежуток растянутой части у поддельных колонок: 4 + 6 px, промежуток 2 px. */
const FILL = () => ({ paddingTop: 4, paddingBottom: 6, rowGap: 2 });

/** Элемент с атрибутами `attrs`; свойства переносятся с геттерами как есть (спред вызвал бы геттер сразу). */
const el = (attrs, props) =>
  Object.defineProperties({ hasAttribute: (n) => attrs.includes(n) }, Object.getOwnPropertyDescriptors(props));

/**
 * Поддельная колонка высотой `height`: шапка `head(f)` px и пункты `items[i](f)` px; `scrollHeight` —
 * то, что браузер показал бы при overflow: hidden (содержимое, округлённое вверх, не меньше колонки).
 */
function fakeColumn(fOf, { height = 500, head = (f) => f * 1.5, items = [(f) => f * 2] } = {}) {
  const headEl = el([], { getBoundingClientRect: () => ({ height: head(fOf()) }) });
  const itemEls = items.map((h) => ({ getBoundingClientRect: () => ({ height: h(fOf()) }) }));
  const fill = el([COL_FILL_ATTR], { children: itemEls });
  const col = el([COL_ATTR], {
    children: [headEl, fill],
    clientHeight: height,
    get scrollHeight() { return Math.max(height, Math.ceil(columnNeed(col, FILL))); },
  });
  return col;
}

/** Поддельный лист: ряд колонок `cols(fOf)` и элементы FIT_X `xs(fOf)`; ряд шире тела — `rowWiderAt(f)`. */
function fakeSheet({ cols, xs = () => [], rowWiderAt = () => false }) {
  const box = { style: { fontSize: '' } };
  const fOf = () => parseFloat(box.style.fontSize);
  const columns = cols(fOf);
  const xEls = xs(fOf);
  const body = {
    clientWidth: 1046,
    get scrollWidth() { return rowWiderAt(fOf()) ? 1050 : 1046; },
    querySelectorAll: (sel) => (sel === `[${COL_ATTR}]` ? columns : sel === `[${FIT_X_ATTR}]` ? xEls : []),
  };
  const area = {};
  const sheet = {
    querySelector: (sel) => (sel === `[${FIT_AREA_ATTR}]` ? area : sel === `[${FIT_BOX_ATTR}]` ? box : sel === `[${COL_BODY_ATTR}]` ? body : null),
    querySelectorAll: () => [],
  };
  return { sheet, box, columns };
}

test('overhang: max(3px, .12f)', () => {
  assert.equal(overhang(10), 3);
  assert.equal(overhang(25), 3);
  assert.equal(overhang(50), 6);
});

test('columnNeed: шапка целиком + поля + пункты + промежутки между пунктами (растяжку не считаем)', () => {
  const col = fakeColumn(() => 10, { head: () => 30, items: [() => 40, () => 50, () => 60] });
  assert.equal(columnNeed(col, FILL), 30 + 4 + 6 + 2 * 2 + 40 + 50 + 60);
});

test('fitColumnsSheet: размер решает самая тесная колонка', () => {
  // свободная: 1.5f + 10 + 2f = 3.5f + 10 ≤ 500 → f ≤ 140 (выше потолка)
  // тесная: 1.5f + 10 + 3·4f + 2·2 = 13.5f + 14 ≤ 500 → f ≤ 36
  const { sheet } = fakeSheet({
    cols: (fOf) => [
      fakeColumn(fOf),
      fakeColumn(fOf, { items: [(f) => f * 4, (f) => f * 4, (f) => f * 4] }),
    ],
  });
  const r = fitColumnsSheet(sheet, FILL);
  assert.equal(r.overflow, false);
  assert.equal(r.size, 35.7); // шаг 0.5 от 10.7: 35.7 ≤ 36, 36.2 — нет
  const loose = fakeSheet({ cols: (fOf) => [fakeColumn(fOf)] });
  assert.equal(fitColumnsSheet(loose.sheet, FILL).size, F_MAX, 'одна короткая колонка — потолок 72 pt');
});

test('columnsFitNow: шапка, дистанция или текст шире колонки — не влезло; ряд шире тела — не влезло', () => {
  const word = (fOf) => [{ clientWidth: 200, get scrollWidth() { return fOf() * 8; } }];
  const { sheet } = fakeSheet({ cols: (fOf) => [fakeColumn(fOf)], xs: word });
  const r = fitColumnsSheet(sheet, FILL);
  assert.ok(r.size <= 25 && r.size > 24, `слово 8f ≤ 200 → f ≤ 25, вышло ${r.size}`);
  const row = fakeSheet({ cols: (fOf) => [fakeColumn(fOf)], rowWiderAt: (f) => f > 40 });
  assert.ok(fitColumnsSheet(row.sheet, FILL).size <= 40);
});

test('columnsFitNow: выступ последней строки — до max(3px, .12f) по scrollHeight; сумма содержимого — без допуска', () => {
  const base = { cols: (fOf) => [fakeColumn(fOf, { height: 100, head: () => 30, items: [() => 60] })] };
  const set = (s, f) => { s.box.style.fontSize = `${f}px`; return columnsFitNow(s.sheet, f, FILL); };
  // 30 + 10 + 60 = 100 ≤ 100.5 — влезло
  assert.equal(set(fakeSheet(base), 20), true);
  // scrollHeight на 4 px больше колонки при сумме в пределах: на 20 px шрифта допуск 3 — нет, на 40 (4.8) — да
  const over = (h) => {
    const s = fakeSheet(base);
    Object.defineProperty(s.columns[0], 'scrollHeight', { get: () => h });
    return s;
  };
  assert.equal(set(over(104), 20), false);
  assert.equal(set(over(104), 40), true);
  // сумма содержимого на 1 px больше колонки — не влезло при любом допуске
  const tight = fakeSheet({ cols: (fOf) => [fakeColumn(fOf, { height: 100, head: () => 31, items: [() => 60] })] });
  assert.equal(set(tight, 40), false);
});

test('fitColumnsSheet: не влезло и на полу — пол с overflow; нет разметки — null', () => {
  const huge = fakeSheet({ cols: (fOf) => [fakeColumn(fOf, { items: [(f) => f * 100] })] });
  const r = fitColumnsSheet(huge.sheet, FILL);
  assert.equal(r.size, F_FLOOR);
  assert.equal(r.overflow, true);
  assert.equal(fitColumnsSheet({ querySelector: () => null, querySelectorAll: () => [] }, FILL), null);
});
