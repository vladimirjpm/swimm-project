// Юнит-тест выбора зачёта «All · Youth · Adults» (таб Clubs и карточка Top clubs).
// Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import {
  divisionLines, divisionPointsOf, effectiveDivision, readDivisionParam, topByGender, withDivisionParam,
} from './club-division-model.ts';

const DIVISIONS = {
  youth: [{ club: 'A', men: 10, women: 30, points: 40 }, { club: 'B', men: 20, women: 0, points: 20 }],
  adult: [{ club: 'B', men: 5, women: 5, points: 12 }],
};

test('?division= читается и пишется, чужие значения не принимаются', () => {
  assert.equal(readDivisionParam('?tab=clubs&division=adult'), 'adult');
  assert.equal(readDivisionParam('?division=masters'), null);
  assert.equal(readDivisionParam('?tab=clubs'), null);

  const set = withDivisionParam('https://x.test/competitions/5?tab=clubs&day=2', 'youth');
  assert.equal(new URL(set).searchParams.get('division'), 'youth');
  assert.equal(new URL(set).searchParams.get('day'), '2');
  assert.equal(new URL(withDivisionParam(set, null)).searchParams.has('division'), false);
});

test('без двух зачётов — всегда общий; с ними по умолчанию «All»', () => {
  assert.equal(effectiveDivision(null, 'adult'), 'both');
  assert.equal(effectiveDivision(undefined, null), 'both');
  assert.equal(effectiveDivision(DIVISIONS, null), 'both');
  assert.equal(effectiveDivision(DIVISIONS, 'adult'), 'adult');
  assert.equal(effectiveDivision(DIVISIONS, 'both'), 'both');
});

test('таблица выбранного зачёта; Both — общий зачёт (null)', () => {
  assert.equal(divisionLines(DIVISIONS, 'youth'), DIVISIONS.youth);
  assert.equal(divisionLines(DIVISIONS, 'adult'), DIVISIONS.adult);
  assert.equal(divisionLines(DIVISIONS, 'both'), null);
  assert.equal(divisionLines(null, 'youth'), null);
});

test('очки строки по зачёту; у строки без разбивки в зачёте — ноль, в Both — общие', () => {
  const row = { club_points_youth: 0, club_points_adult: 22 };
  assert.equal(divisionPointsOf(row, 'youth', 22), 0);
  assert.equal(divisionPointsOf(row, 'adult', 22), 22);
  assert.equal(divisionPointsOf(row, 'both', 22), 22);
  assert.equal(divisionPointsOf({}, 'adult', 5), 0);
});

test('топ по полу: по очкам этого пола, нули отброшены', () => {
  assert.deepEqual(topByGender(DIVISIONS.youth, 'men', 3).map((l) => l.club), ['B', 'A']);
  assert.deepEqual(topByGender(DIVISIONS.youth, 'women', 3).map((l) => l.club), ['A']);
});
