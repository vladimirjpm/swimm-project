// Юнит-тесты замера листа вида `blocks` без браузера (хендофф 14.12, §5, §8): допуск последней строки,
// проверка высоты и подгонка на поддельном листе, у которого высота сетов и ширина слов зависят от шрифта.
// Запуск: `npm --prefix client test`.

import '../ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const { blocksSlack, blocksHeightFits, fitBlocksSheet, sameBlocksFits, BLOCKS_BODY_ATTR } = await import('./blocks-fit-measure.ts');
const { NUM_BELOW_ATTR, NUM_DIST_ATTR, NUM_LINE_ATTR, NUM_SET_ATTR, NUM_TEXT_ATTR } = await import('./numbers-fit-measure.ts');
const { FIT_AREA_ATTR, FIT_BOX_ATTR, FIT_X_ATTR } = await import('./sheet-fit-measure.ts');
const { F_FLOOR, F_MAX } = await import('./print-fit.ts');

/** Высота одной строки текста у поддельных строк — 10 px. */
const LH = () => 10;

test('blocksSlack: max(3px, .12f) — на мелком шрифте 3 px, на крупном 12% шрифта', () => {
  assert.equal(blocksSlack(10.7), 3);
  assert.equal(blocksSlack(25), 3);
  assert.equal(blocksSlack(40), 4.8);
  assert.equal(blocksSlack(96), 11.52);
});

test('blocksHeightFits: сумма сетов ≤ тела (+0.5 на округление); выступ за тело — не больше допуска', () => {
  assert.equal(blocksHeightFits({ sets: 900, body: 900, bodyScroll: 900 }, 40), true);
  assert.equal(blocksHeightFits({ sets: 900.4, body: 900, bodyScroll: 900 }, 40), true, 'полпикселя — округление');
  assert.equal(blocksHeightFits({ sets: 901, body: 900, bodyScroll: 900 }, 40), false, 'сумма сетов выше тела');
  assert.equal(blocksHeightFits({ sets: 899, body: 900, bodyScroll: 904.8 }, 40), true, 'выступ 4.8 = .12·40');
  assert.equal(blocksHeightFits({ sets: 899, body: 900, bodyScroll: 905 }, 40), false, 'выступ больше допуска');
  assert.equal(blocksHeightFits({ sets: 899, body: 900, bodyScroll: 903 }, 12), true, 'на мелком шрифте допуск 3 px');
  assert.equal(blocksHeightFits({ sets: 899, body: 900, bodyScroll: 904 }, 12), false);
});

/**
 * Поддельная строка: `textLines(below)` — сколько строк займёт текст (рядом / под блоком), `wordW` —
 * ширина самого длинного слова против колонки 100 px (рядом) / 300 px (под).
 */
function fakeLine(key, { textLines = () => 1, wordW = 50 } = {}) {
  const attrs = new Map([[NUM_LINE_ATTR, key]]);
  const below = () => attrs.has(NUM_BELOW_ATTR);
  const text = {
    getBoundingClientRect: () => ({ height: 10 * textLines(below()) }),
    get scrollWidth() { return wordW; },
    get clientWidth() { return below() ? 300 : 100; },
  };
  const distEl = { getBoundingClientRect: () => ({ height: 10 }) };
  return {
    getAttribute: (n) => attrs.get(n) ?? null,
    setAttribute: (n, v) => attrs.set(n, v),
    removeAttribute: (n) => attrs.delete(n),
    querySelector: (sel) => (sel === `[${NUM_TEXT_ATTR}]` ? text : sel === `[${NUM_DIST_ATTR}]` ? distEl : null),
    isBelow: below,
  };
}

/**
 * Поддельный лист: тело 900 px; два сета, высота каждого — perPx·f (+ 2·f, когда строка ушла под блок —
 * она стала двумя рядами); строка уходит под блок при f > `belowFrom`; выступ за тело `overhang(f)`;
 * ширина слова `wordAt(f)` против 300 px; правый край сета `setRightAt(f)` против области 0…718.
 */
function fakeSheet({ perPx, belowFrom = Infinity, overhang = () => 0, wordAt = () => 50, setRightAt = () => 718 }) {
  const box = { style: { fontSize: '' }, get f() { return parseFloat(this.style.fontSize); }, scrollWidth: 700 };
  const area = { clientWidth: 718, getBoundingClientRect: () => ({ height: 1046.5, left: 0, right: 718 }) };
  const line = fakeLine('1.0', { textLines: (b) => (b ? 1 : box.f > belowFrom ? 3 : 1) });
  const setHeight = () => perPx * box.f + (line.isBelow() ? 2 * box.f : 0);
  const set = () => ({ getBoundingClientRect: () => ({ height: setHeight(), left: 0, right: setRightAt(box.f) }) });
  const body = {
    clientHeight: 900,
    clientWidth: 718,
    scrollWidth: 718,
    get scrollHeight() { return Math.max(900, 2 * setHeight()) + overhang(box.f); },
  };
  const word = { get scrollWidth() { return wordAt(box.f); }, clientWidth: 300 };
  const all = { [NUM_LINE_ATTR]: [line], [FIT_X_ATTR]: [word], [NUM_SET_ATTR]: [set(), set()] };
  const one = { [FIT_AREA_ATTR]: area, [FIT_BOX_ATTR]: box, [BLOCKS_BODY_ATTR]: body };
  return {
    querySelector: (sel) => one[sel.slice(1, -1)] ?? null,
    querySelectorAll: (sel) => all[sel.slice(1, -1)] ?? [],
  };
}

test('fitBlocksSheet: наибольший размер по сумме высот сетов; строки «под» — при ВЫБРАННОМ размере', () => {
  // 2 сета по 10·f, под блоком +2·f каждый: 2·12·f ≤ 900 → f ≤ 37.5 → 37.2 (шаг 0.5 от 10.7)
  const r = fitBlocksSheet(fakeSheet({ perPx: 10, belowFrom: 20 }), LH);
  assert.equal(r.size, 37.2);
  assert.equal(r.overflow, false);
  assert.deepEqual(r.below, ['1.0']);
  const small = fitBlocksSheet(fakeSheet({ perPx: 30, belowFrom: 20 }), LH);
  assert.ok(small.size < 20, String(small.size));
  assert.deepEqual(small.below, [], 'мелкий шрифт — текст рядом с блоком');
});

test('fitBlocksSheet: выступ последней строки в пределах max(3px, .12f) не срезает размер, больше — срезает', () => {
  const base = fitBlocksSheet(fakeSheet({ perPx: 10 }), LH).size; // 45: 2·10·45.2 = 904 > 900
  assert.equal(base, 44.7);
  assert.equal(fitBlocksSheet(fakeSheet({ perPx: 10, overhang: (f) => 0.12 * f }), LH).size, base);
  assert.equal(fitBlocksSheet(fakeSheet({ perPx: 10, overhang: () => 3 }), LH).size, base);
  const over = fitBlocksSheet(fakeSheet({ perPx: 10, overhang: (f) => (f > 30 ? 0.2 * f : 0) }), LH);
  assert.ok(over.size <= 30, String(over.size));
});

test('fitBlocksSheet: слово шире колонки и под блоком, сет за краем области — шрифт меньше; огромный — пол с overflow', () => {
  const word = fitBlocksSheet(fakeSheet({ perPx: 1, wordAt: (f) => f * 10 }), LH);
  assert.ok(word.size <= 30 && word.size > 29, String(word.size));
  const edge = fitBlocksSheet(fakeSheet({ perPx: 1, setRightAt: (f) => (f > 60 ? 718.7 : 718.3) }), LH);
  assert.equal(edge.size, 59.7);
  assert.equal(fitBlocksSheet(fakeSheet({ perPx: 1 }), LH).size, F_MAX);
  const huge = fitBlocksSheet(fakeSheet({ perPx: 1000 }), LH);
  assert.equal(huge.size, F_FLOOR);
  assert.equal(huge.overflow, true);
  assert.equal(fitBlocksSheet({ querySelector: () => null, querySelectorAll: () => [] }), null);
});

test('sameBlocksFits: тот же размер, overflow и строки «под» — тот же итог', () => {
  const a = [{ size: 40, overflow: false, below: ['1.0'] }];
  assert.equal(sameBlocksFits(a, [{ size: 40, overflow: false, below: ['1.0'] }]), true);
  assert.equal(sameBlocksFits(a, [{ size: 40.5, overflow: false, below: ['1.0'] }]), false);
  assert.equal(sameBlocksFits(a, [{ size: 40, overflow: false, below: [] }]), false);
  assert.equal(sameBlocksFits(a, null), false);
  assert.equal(sameBlocksFits(null, null), true);
});
