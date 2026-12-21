// Юнит-тест подписи шкалы клубных очков («30-28-26 … top 24 · relays ×2»).
// Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { clubPointsScaleLabel, unofficialScaleNote } from './club-points-scale-model.ts';

// Шкала 30pt.24pl.2025.01 — как она лежит в PointRulesClubs (Id 1).
const ISR = {
  version: '30pt.24pl.2025.01',
  description: 'Israeli swimming club points system starting Jan 2025',
  default_points: 0,
  max_scoring_place: 24,
  relay_multiplier: 2,
  points_by_place: [30, 28, 26, 24, 23, 22, 21, 20, 19, 18, 16, 15, 14, 13, 12, 11, 10, 9, 8, 7, 5, 3, 2, 1]
    .map((points, i) => ({ place: i + 1, points })),
};

test('шкала из данных правила: три первых значения, число мест, эстафеты', () => {
  assert.equal(clubPointsScaleLabel([ISR]), '30-28-26 … top 24 · relays ×2');
});

test('порядок мест берётся по месту, а не по порядку в ответе', () => {
  const shuffled = { ...ISR, points_by_place: [...ISR.points_by_place].reverse() };
  assert.equal(clubPointsScaleLabel([shuffled]), '30-28-26 … top 24 · relays ×2');
});

test('без верхней границы — число мест по шкале; множитель 1 не пишется', () => {
  const rule = { ...ISR, max_scoring_place: null, relay_multiplier: 1,
    points_by_place: [{ place: 1, points: 3 }, { place: 2, points: 2 }, { place: 3, points: 1 }] };
  assert.equal(clubPointsScaleLabel([rule]), '3-2-1 top 3');
});

test('шкалы нет — очки за каждый заплыв', () => {
  const rule = { ...ISR, points_by_place: [], default_points: 1 };
  assert.equal(clubPointsScaleLabel([rule]), '1 pts per swim · relays ×2');
});

test('правил нет — подписи нет; несколько — честное «N scales»', () => {
  assert.equal(clubPointsScaleLabel([]), null);
  assert.equal(clubPointsScaleLabel(undefined), null);
  assert.equal(clubPointsScaleLabel([ISR, { ...ISR, version: 'x' }]), '2 scales');
});

test('пояснение Unofficial — из описания правила', () => {
  assert.equal(unofficialScaleNote([ISR]),
    'Unofficial — scored by our default scale (Israeli swimming club points system starting Jan 2025).');
  assert.equal(unofficialScaleNote([{ ...ISR, description: null }]),
    'Unofficial — scored by our default scale (30pt.24pl.2025.01).');
  assert.equal(unofficialScaleNote([ISR, ISR]), null);
});

// Способ зачёта задаёт правило страны (Россия: сумма очков пловцов из протокола).
const RUS = {
  version: 'rus.swimmer-points', description: null, default_points: 0, max_scoring_place: null,
  relay_multiplier: 1, points_by_place: [], method: 'swimmer-points',
  note: 'Unofficial standings: simply the sum of the swimmers\' points printed in the protocol.',
};

test('сумма очков пловцов: подпись способа вместо шкалы, пояснение — из правила', () => {
  assert.equal(clubPointsScaleLabel([RUS]), 'sum of swimmers\' points');
  assert.equal(unofficialScaleNote([RUS]), RUS.note);
});
