// Юнит-тест лидеров карточки Top clubs.
// Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { clubLeaders, hasClubPoints } from './top-clubs-model.ts';

const club = (name, points, gold = 0, silver = 0, bronze = 0) => ({ club: name, points, gold, silver, bronze });

test('очки есть — чемпион первый в зачёте, медали не важны', () => {
  const clubs = [club('A', 12), club('B', 0, 5)];
  assert.equal(hasClubPoints(clubs), true);
  assert.deepEqual(clubLeaders(clubs, true), { by: 'points', clubs: [clubs[0]] });
  assert.deepEqual(clubLeaders(clubs, false), { by: 'points', clubs: [clubs[0]] });
});

test('очков нет — первый по медалям', () => {
  const clubs = [club('A', 0, 2, 1, 1), club('B', 0, 2, 1, 0), club('C', 0)];
  assert.deepEqual(clubLeaders(clubs, true), { by: 'medals', clubs: [clubs[0]] });
});

test('очков нет, медали равны — оба клуба', () => {
  const clubs = [club('A', 0, 2, 1, 1), club('B', 0, 2, 1, 1), club('C', 0, 2)];
  assert.deepEqual(clubLeaders(clubs, true), { by: 'medals', clubs: [clubs[0], clubs[1]] });
});

test('очков нет, равных больше трёх — лидера нет', () => {
  assert.equal(clubLeaders(['A', 'B', 'C', 'D'].map((n) => club(n, 0, 1)), true), null);
});

test('очков нет: без золота, без награждения, пустой список — лидера нет', () => {
  assert.equal(clubLeaders([club('A', 0, 0, 1)], true), null);
  assert.equal(clubLeaders([club('A', 0, 3)], false), null);
  assert.equal(clubLeaders([], true), null);
});
