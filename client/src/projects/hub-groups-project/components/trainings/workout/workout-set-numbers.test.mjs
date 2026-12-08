// Юнит-тесты номеров сетов по параллельным блокам (`workout-set-numbers.ts`; решение Влада 08.12.2026).
// Фикстуры — архив листов тренера `docs/workouts/sheets/`: 08.12 — три колонки по уровням, 06.12 —
// общее начало и три параллельных главных. Запуск: `npm --prefix client test`.

import './ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
const { workoutSetNumbers, setsAreParallel } = await import('./workout-set-numbers.ts');
const { workoutForLevel } = await import('./workout-for-level.ts');
const { toSheetModel } = await import('./print/print-sheet-model.ts');

const sheet = (name) => JSON.parse(readFileSync(new URL(`../../../../../../../docs/workouts/sheets/${name}.json`, import.meta.url), 'utf8'));
const ADV = 37, INT = 38, DEV = 39, BEG = 36;
const set = (levelIds, extra = {}) => ({ title: null, repeat: 1, level_ids: levelIds, lines: [{ reps: 1, distance: 100, text: 'x', intensity: null, per_level: null }], ...extra });

test('лист 08.12: три колонки по уровням — семь блоков, у каждого уровня номера 1…7', () => {
  const full = sheet('2026-12-08-2000');
  assert.deepEqual(workoutSetNumbers(full.sets), [1, 1, 1, 2, 2, 2, 3, 3, 4, 4, 4, 5, 5, 5, 6, 6, 6, 7, 7]);
  for (const level of [ADV, INT, DEV, BEG]) {
    assert.deepEqual(toSheetModel({ workout: full, levelId: level, level: null, groupName: 'g' }).cubes.map((c) => c.no), [1, 2, 3, 4, 5, 6, 7], `уровень ${level}`);
  }
  // Разминка и заминка без названия — «Set 1» и «Set 7» у всех уровней.
  for (const level of [ADV, INT, DEV, BEG]) {
    const titles = workoutForLevel(full, level).sets.map((s) => s.title);
    assert.equal(titles[0], 'Set 1', `уровень ${level}`);
    assert.equal(titles.at(-1), 'Set 7', `уровень ${level}`);
  }
});

test('лист 06.12: два общих сета и три параллельных главных — 1, 2, 3, 3, 3', () => {
  assert.deepEqual(workoutSetNumbers(sheet('2026-12-06-2000').sets), [1, 2, 3, 3, 3]);
});

test('общая тренировка: сет «для всех» всегда свой номер, пропуск оставляет дырку', () => {
  assert.deepEqual(workoutSetNumbers([set(null), set([ADV]), set(null)]), [1, 2, 3]);
  assert.deepEqual(workoutSetNumbers([set(null), set(null), set(null)]), [1, 2, 3]);
  assert.deepEqual(workoutSetNumbers([]), []);
});

test('номер — сразу после последнего сета той же дорожки; у одного уровня номера растут', () => {
  // Второй сет ADV — следующий номер; первый сет DEV ни с кем не пересекается — он первый.
  assert.deepEqual(workoutSetNumbers([set([ADV]), set([INT]), set([ADV]), set([DEV])]), [1, 1, 2, 1]);
  // [ADV, INT] пересекается с [INT] — разные номера.
  assert.deepEqual(workoutSetNumbers([set([ADV, INT]), set([INT]), set([DEV, BEG])]), [1, 2, 1]);
  // Лист колонками ПОДРЯД (вся колонка ADV, потом вся INT) нумеруется так же, как вперемешку.
  assert.deepEqual(workoutSetNumbers([set([ADV]), set([ADV]), set([ADV]), set([INT]), set([INT]), set([INT])]), [1, 2, 3, 1, 2, 3]);
  assert.deepEqual(workoutSetNumbers([set([ADV]), set([INT]), set([ADV]), set([INT]), set(null)]), [1, 1, 2, 2, 3]);
  assert.equal(setsAreParallel(set([ADV]), set(null)), false, 'сет для всех ни с кем не параллелен');
});

test('потоки: сеты разных потоков параллельны, сет «всем потокам» — нет', () => {
  const race = set(null, { stream: 'race' });
  const regular = set(null, { stream: 'regular' });
  assert.equal(setsAreParallel(race, regular), true);
  assert.equal(setsAreParallel(race, set(null)), false);
  assert.deepEqual(workoutSetNumbers([set(null), race, regular, race, regular]), [1, 2, 2, 3, 3]);
  // Лист 01.12: сначала все сеты заплывов, потом все сеты обычной тренировки — оба потока с единицы.
  assert.deepEqual(workoutSetNumbers([race, race, regular, regular, regular]), [1, 2, 1, 2, 3]);
});
