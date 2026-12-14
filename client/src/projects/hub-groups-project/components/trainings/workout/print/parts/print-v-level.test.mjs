// Юнит-тесты цвета уровней V на листе печати (хендофф 14.12 §3, §9): уровень → класс `is-vN`.
// Запуск: `npm --prefix client test`.

import '../../ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const { vLevelClass } = await import('./print-v-level.ts');
const { toSheetModel } = await import('../print-sheet-model.ts');

const LEVEL = { rank: 2, name: 'Intermediate' };
const line = (text, intensity) => ({ reps: 1, distance: 50, text, intensity, per_level: null });
const model = (lines) => toSheetModel({
  workout: { sets: [{ title: 'a', repeat: 1, level_ids: null, lines }] },
  levelId: null, level: LEVEL, groupName: 'g',
});

test('V1…V5 → класс своего уровня', () => {
  for (const n of [1, 2, 3, 4, 5]) assert.equal(vLevelClass(`V${n}`), `is-v${n}`);
});

test('уровень вне 1–5 и не-V («V0», «V7», «V10», «Sprint») → базовый is-v', () => {
  for (const label of ['V0', 'V7', 'V10', 'V', 'Sprint', '']) assert.equal(vLevelClass(label), 'is-v', label);
});

test('intensity «1-4V» → четыре чипа с уровнями 1, 2, 3, 4', () => {
  const [l] = model([line('x', '1-4V')]).cubes[0].lines;
  assert.deepEqual(l.rich.chips.map(vLevelClass), ['is-v1', 'is-v2', 'is-v3', 'is-v4']);
});

test('intensity «0V» → базовый цвет; «sprint» → базовый цвет', () => {
  const [a, b] = model([line('x', '0V'), line('x', 'sprint')]).cubes[0].lines;
  assert.deepEqual(a.rich.chips.map(vLevelClass), ['is-v']);
  assert.deepEqual(b.rich.chips.map(vLevelClass), ['is-v']);
});

test('текст «1-3V» → «1-» + чип уровня 3; «4V» → чип 4; чипы поля intensity при этом не добавляются', () => {
  const [a, b] = model([line('חתירה 1-3V', '1-2V'), line('4V', null)]).cubes[0].lines;
  const levels = (l) => l.rich.parts.filter((p) => p.kind === 'level');
  assert.deepEqual(levels(a).map((p) => [p.prefix, vLevelClass(p.label)]), [['1-', 'is-v3']]);
  assert.equal(a.rich.chips, null);
  assert.deepEqual(levels(b).map((p) => [p.prefix, vLevelClass(p.label)]), [['', 'is-v4']]);
});
