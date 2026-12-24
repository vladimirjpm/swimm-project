// Юнит-тест поиска соревнования по адресу. Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { findSourceFromUrl } from './competition-source-lookup.ts';

const sources = [
  { kind: 'competition', id: 7 },
  { kind: 'event', id: 122, day_ids: [2059, 2060] },
  { kind: 'event', id: 7, day_ids: [70, 71] },
];
const find = (competitionId, eventId = null) => findSourceFromUrl(sources, { competitionId, eventId });

test('однодневное — само, день многодневки — всё событие', () => {
  assert.equal(find('7'), sources[0]);
  assert.equal(find('2060'), sources[1]);
});

test('eventId ищет только среди событий', () => {
  assert.equal(find(null, '7'), sources[2]);
  assert.equal(find(null, '2059'), undefined);
});

test('last — первый в списке; нет в списке или в адресе — ничего', () => {
  assert.equal(find('last'), sources[0]);
  assert.equal(find('999'), undefined);
  assert.equal(find(null), undefined);
});
