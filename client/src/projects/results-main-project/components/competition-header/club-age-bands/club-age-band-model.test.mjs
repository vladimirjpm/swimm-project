// Юнит-тест выбора возрастной категории таба Clubs.
// Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import {
  effectiveBand, inBand, isBandWithoutPoints, readBandParam, showsPointsBadge, withBandParam,
} from './club-age-band-model.ts';

const BANDS = [{ key: 'results-youth-team' }, { key: 'results-masters' }];

const RUS = [{ key: '10-11', has_points: false }, { key: '12-13', has_points: true }];

test('бейдж очков — только если в ряду есть и категории без очков', () => {
  assert.equal(showsPointsBadge(RUS), true);
  assert.equal(showsPointsBadge(BANDS), false);
  assert.equal(showsPointsBadge([RUS[0]]), false);
});

test('категория без очков узнаётся по has_points, «All» — нет', () => {
  assert.equal(isBandWithoutPoints(RUS, '10-11'), true);
  assert.equal(isBandWithoutPoints(RUS, '12-13'), false);
  assert.equal(isBandWithoutPoints(RUS, null), false);
  assert.equal(isBandWithoutPoints(BANDS, 'results-masters'), false);
});

test('?band= читается и пишется, остальные параметры на месте', () => {
  assert.equal(readBandParam('?tab=clubs&band=results-masters'), 'results-masters');
  assert.equal(readBandParam('?tab=clubs'), null);
  assert.equal(readBandParam('?band=%20'), null);

  const set = withBandParam('https://x.test/competitions/5?tab=clubs&day=2', 'results-youth-team');
  assert.equal(new URL(set).searchParams.get('band'), 'results-youth-team');
  assert.equal(new URL(set).searchParams.get('day'), '2');
  assert.equal(new URL(withBandParam(set, null)).searchParams.has('band'), false);
});

test('категория без кнопки в этой выборке — это «All»', () => {
  assert.equal(effectiveBand(BANDS, 'results-masters'), 'results-masters');
  assert.equal(effectiveBand(BANDS, 'results-kids-team'), null);
  assert.equal(effectiveBand([], 'results-masters'), null);
  assert.equal(effectiveBand(undefined, 'results-masters'), null);
  assert.equal(effectiveBand(BANDS, null), null);
});

test('строка в категории — по age_band сервера; «All» берёт и строки без категории', () => {
  assert.equal(inBand({ age_band: 'results-masters' }, 'results-masters'), true);
  assert.equal(inBand({ age_band: 'results-youth-team' }, 'results-masters'), false);
  assert.equal(inBand({ age_band: null }, 'results-masters'), false);
  assert.equal(inBand({ age_band: null }, null), true);
  assert.equal(inBand({}, null), true);
});
