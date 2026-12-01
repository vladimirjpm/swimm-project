// Юнит-тесты блока «Races» участника (потоки занятия, этап 3). Запуск: `npm --prefix client test`.

import '../workout/ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const { canToggleRacing, myCell, raceRows, raceStatus } = await import('./race-view.ts');

const cell = (heat_no, lane_no, name, is_me = false) => ({ heat_no, lane_no, swimmer_id: name ? lane_no * 10 + heat_no : null, name, is_me });
const race = (cells) => ({ key: 's1', title: 'תחרויות', heats: 2, lanes: [3, 4], cells });
const me = { user_id: 7, swimmer_id: 33, name: 'A', gender: null, answer: 'yes', is_me: true, claims: 1 };
/** Вид по дорожкам: зритель на дорожке `myLane` (null — без дорожки, 'none' — его нет вовсе), заплывы на 3–4. */
const view = (myLane, cells) => ({
  source: 'plan', lane_count: 4, names_hidden: false,
  lanes: [1, 2, 3, 4].map((lane_no) => ({ lane_no, level: null, people: lane_no === myLane ? [me] : [] })),
  no_lane: myLane === null ? [me] : [],
  races: [race(cells)],
});
const rsvp = (over = {}) => ({
  session_id: '2026-12-01-2000', date: '2026-12-01', start: '20:00', yes: 5, maybe: 0, no: 0, total: 6,
  mine: { answer: 'yes', set_by_coach: false }, is_member: true, can_manage: false, can_answer: true, people: null,
  has_races: true,
  lane_view: { source: 'plan', lane_count: 4, lanes: [], no_lane: [], names_hidden: false, races: [race([cell(2, 3, 'A', true), cell(1, 4, 'B')])] },
  ...over,
});

test('своя клетка и строки сетки: последний заплыв сверху, пустая клетка — null', () => {
  const r = race([cell(2, 3, 'A', true), cell(1, 4, 'B')]);
  assert.equal(myCell([r]).cell.name, 'A');
  assert.equal(myCell([race([cell(1, 4, 'B')])]), null);
  assert.equal(myCell(null), null);
  assert.deepEqual(raceRows(r).map((row) => [row.heatNo, row.cells.map((c) => c?.name ?? null)]), [
    [2, ['A', null]],
    [1, [null, 'B']],
  ]);
});

test('идущий без клетки: «No heat yet» — только без дорожки или на дорожке заплывов; на обычной — одна сетка', () => {
  const others = [cell(1, 4, 'B')];
  // Тренер оставил его на обычной дорожке (01.12 так плыли пятеро): «ждёшь заплыва» ему не пишем.
  assert.equal(raceStatus(rsvp({ lane_view: view(1, others) })), 'grid');
  assert.equal(canToggleRacing(rsvp({ lane_view: view(1, others) })), false, 'отказываться не от чего');
  // В плане без дорожки (Unassigned) — клетку даст тренер.
  assert.equal(raceStatus(rsvp({ lane_view: view(null, others) })), 'waiting');
  assert.equal(canToggleRacing(rsvp({ lane_view: view(null, others) })), true);
  // Идёт, а в виде по дорожкам его нет вовсе — тоже без дорожки.
  assert.equal(raceStatus(rsvp({ lane_view: view('none', others) })), 'waiting');
  // На дорожке заплывов без клетки (расстановка списком, сокращённые заплывы).
  assert.equal(raceStatus(rsvp({ lane_view: view(3, others) })), 'waiting');
  assert.equal(canToggleRacing(rsvp({ lane_view: view(3, others) })), true);
  // Прошедшее занятие — то же правило; кнопки там нет (окно ответа закрыто).
  assert.equal(raceStatus(rsvp({ can_answer: false, lane_view: view(2, others) })), 'grid');
  assert.equal(raceStatus(rsvp({ can_answer: false, lane_view: view(null, others) })), 'waiting');
});

test('своя клетка главнее отказа: тренер поставил отказавшегося в заплыв — он плывёт', () => {
  const r = rsvp({ mine: { answer: 'yes', set_by_coach: false, race_opt_out: true }, lane_view: view(3, [cell(2, 3, 'A', true)]) });
  assert.equal(raceStatus(r), 'cell');
  assert.equal(canToggleRacing(r), true, '«Not racing» снова уведёт его из клетки');
  // Отказавшийся на обычной дорожке — «Race after all» на месте.
  const out = rsvp({ mine: { answer: 'yes', set_by_coach: false, race_opt_out: true }, lane_view: view(1, [cell(1, 4, 'B')]) });
  assert.equal(raceStatus(out), 'opted-out');
  assert.equal(canToggleRacing(out), true);
});

test('что показать участнику: клетка, отказ, ожидание клетки, только сетка, ничего', () => {
  assert.equal(raceStatus(rsvp()), 'cell');

  const waiting = rsvp();
  waiting.lane_view.races = [race([cell(1, 4, 'B')])];
  assert.equal(raceStatus(waiting), 'waiting', 'идёт, а дорожки и клетки нет');

  const optedOut = rsvp({ mine: { answer: 'yes', set_by_coach: false, race_opt_out: true } });
  optedOut.lane_view.races = [race([cell(1, 4, 'B')])];
  assert.equal(raceStatus(optedOut), 'opted-out');
  optedOut.lane_view.races = null;
  assert.equal(raceStatus(optedOut), 'opted-out', 'сетка опустела — отменить отказ всё равно можно');

  const notComing = rsvp({ mine: { answer: 'no', set_by_coach: false, race_opt_out: true } });
  notComing.lane_view.races = [race([cell(1, 4, 'B')])];
  assert.equal(raceStatus(notComing), 'grid', '«Can’t come» — только сетка, без личной строки');
  assert.equal(raceStatus(rsvp({ mine: null, lane_view: { ...rsvp().lane_view, races: [race([cell(1, 4, 'B')])] } })), 'grid');

  // Поток «заплывы» без единой клетки сервер не отдаёт — экран как до этапа 3.
  assert.equal(raceStatus(rsvp({ lane_view: { ...rsvp().lane_view, races: null } })), 'hidden');
  assert.equal(raceStatus(rsvp({ lane_view: null })), 'hidden');
  // Прошедшее без ответа: зритель стоит в клетке по плану.
  assert.equal(raceStatus(rsvp({ mine: null })), 'cell');
});

test('кнопка «Not racing»: только участнику, идущему, пока окно ответа открыто', () => {
  assert.equal(canToggleRacing(rsvp()), true);
  assert.equal(canToggleRacing(rsvp({ mine: { answer: 'maybe', set_by_coach: false } })), true);
  assert.equal(canToggleRacing(rsvp({ mine: { answer: 'no', set_by_coach: false } })), false);
  assert.equal(canToggleRacing(rsvp({ mine: null })), false);
  assert.equal(canToggleRacing(rsvp({ can_answer: false })), false, 'занятие началось');
  assert.equal(canToggleRacing(rsvp({ is_member: false })), false, 'тренер в режиме «View»');
});
