// Юнит-тесты веса колонки вида `columns` (хендофф 14.12 §6, §9). Запуск: `npm --prefix client test`.

import '../../ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const { columnWeight, columnFlex, COLUMN_TEXT_CAP } = await import('./columns-weight.ts');

const lines = (...texts) => texts.map((text) => ({ text }));
const close = (a, b) => assert.ok(Math.abs(a - b) < 1e-9, `${a} ≠ ${b}`);

test('columnWeight: 1 строка без текста → 1 (§9)', () => {
  assert.equal(columnWeight(lines('')), 1);
});

test('columnWeight: 5 строк и 200 знаков → 1 + 0.88 + 1 = 2.88 (§9)', () => {
  close(columnWeight(lines('a'.repeat(40), 'b'.repeat(40), 'c'.repeat(40), 'd'.repeat(40), 'e'.repeat(40))), 2.88);
});

test('columnWeight: знаки суммируются по строкам и упираются в 160', () => {
  close(columnWeight(lines('a'.repeat(80))), 1.5);
  close(columnWeight(lines('a'.repeat(COLUMN_TEXT_CAP))), 2);
  close(columnWeight(lines('a'.repeat(COLUMN_TEXT_CAP + 1))), 2);
  close(columnWeight(lines('a'.repeat(100), 'b'.repeat(100))), 1 + 0.22 + 1);
});

test('columnWeight: сет без строк — как одна пустая строка (1), а не меньше', () => {
  assert.equal(columnWeight([]), 1);
});

test('columnWeight: веса колонок макета 26.11 (flex в columns-2026-11-26-intermediate.html)', () => {
  close(Math.round(columnWeight(lines('50 חתירה + 50 גב')) * 100) / 100, 1.1);
  close(Math.round(columnWeight(lines('כלב קטן', 'כלב גדול', 'ידיים רפויות', 'חתירה ארוך')) * 100) / 100, 1.89);
  close(Math.round(columnWeight(lines('חתירה', 'חתירה 1-3V, 1-1V', '1-4V, 1-1V', '1 חזק ללא נשימה, 1 קל על הגב')) * 100) / 100, 2.03);
});

test('columnFlex: «<weight> 1 0»', () => {
  assert.equal(columnFlex(1.5), '1.5 1 0');
});
