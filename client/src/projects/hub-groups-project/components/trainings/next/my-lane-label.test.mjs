// Юнит-тесты подписи своей дорожки в шапке группы (`my-lane-label.ts`, 08.12.2026).
// Запуск: `npm --prefix client test`.

import '../workout/ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const { myLaneLabel } = await import('./my-lane-label.ts');

const person = (isMe) => ({ user_id: 1, swimmer_id: 1, name: 'x', gender: null, answer: 'yes', is_me: isMe, claims: 1 });
const lane = (no, level, me) => ({ lane_no: no, level: level ? { id: no, rank: no, name: level } : null, people: [person(false), ...(me ? [person(true)] : [])] });
const view = (lanes, source = 'plan') => ({ source, lane_count: lanes.length, lanes, no_lane: [], names_hidden: false });

test('своя дорожка: номер и уровень строчными', () => {
  assert.equal(myLaneLabel(view([lane(1, 'Advanced', false), lane(3, 'Intermediate', true)])), '3 · intermediate');
  assert.equal(myLaneLabel(view([lane(2, null, true)])), '2', 'дорожка без уровня — только номер');
});

test('не стоит на дорожке, «вода», вида нет — подписи нет', () => {
  assert.equal(myLaneLabel(view([lane(1, 'Advanced', false)])), null);
  assert.equal(myLaneLabel(view([lane(1, null, true)], 'water')), null);
  assert.equal(myLaneLabel(null), null);
});
