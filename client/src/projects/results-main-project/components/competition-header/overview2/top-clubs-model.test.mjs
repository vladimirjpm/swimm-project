// Юнит-тест чемпиона карточки Top clubs.
// Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { championClub, hasClubPoints } from './top-clubs-model.ts';

test('очков нет ни у кого — чемпиона нет', () => {
  const clubs = [{ club: 'A', points: 0 }, { club: 'B', points: 0 }];
  assert.equal(hasClubPoints(clubs), false);
  assert.equal(championClub(clubs), null);
});

test('очки есть — чемпион первый в зачёте', () => {
  const clubs = [{ club: 'A', points: 12 }, { club: 'B', points: 0 }];
  assert.equal(hasClubPoints(clubs), true);
  assert.equal(championClub(clubs), clubs[0]);
});

test('пустой зачёт — чемпиона нет', () => {
  assert.equal(championClub([]), null);
});
