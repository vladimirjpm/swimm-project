// Юнит-тесты правки потоков занятия (§5.5 «Потоки занятия», этап 2). Запуск: `npm --prefix client test`.

import './ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const {
  addStream, laneOwner, MAX_STREAMS, removeStream, renameStream, setStream, setStreamLabel, setsInStream, streamLabel, toggleStreamLane,
} = await import('./workout-streams.ts');
const { laneMeters } = await import('./workout-totals.ts');

const set = (title, stream) => ({ title, repeat: 1, level_ids: null, ...(stream ? { stream } : {}), lines: [{ reps: 1, distance: 100 }] });
const plain = { note: null, sets: [set('A'), set('B')] };

test('первый поток: ключ s1, без названия и дорожек; подпись — «Stream 1», пока тренер не назвал', () => {
  const w = addStream(plain);
  assert.deepEqual(w.streams, [{ key: 's1', title: null, lanes: [] }]);
  assert.equal(streamLabel(w.streams, 's1'), 'Stream 1');
  const named = renameStream(w, 's1', 'תחרויות');
  assert.equal(streamLabel(named.streams, 's1'), 'תחרויות');
  assert.equal(streamLabel(renameStream(named, 's1', '  ').streams, 's1'), 'Stream 1', 'пробелы — не название');
  assert.equal(streamLabel(named.streams, 'gone'), 'gone', 'потока нет в списке — ключ');
  assert.equal(plain.streams, undefined, 'исходный документ не тронут');
});

test('ключ нового потока — первый свободный; больше шести не добавить', () => {
  let w = addStream(addStream(plain));
  assert.deepEqual(w.streams.map((s) => s.key), ['s1', 's2']);
  w = addStream(removeStream(w, 's1'));
  assert.deepEqual(w.streams.map((s) => s.key), ['s2', 's1']);
  for (let i = 0; i < 10; i += 1) w = addStream(w);
  assert.equal(w.streams.length, MAX_STREAMS);
  assert.equal(new Set(w.streams.map((s) => s.key)).size, MAX_STREAMS);
});

test('дорожка — в одном потоке: нажали в другом — переехала, на свою — убрана', () => {
  let w = addStream(addStream(plain));
  w = toggleStreamLane(toggleStreamLane(toggleStreamLane(w, 's1', 5), 's1', 3), 's2', 1);
  assert.deepEqual(w.streams.map((s) => s.lanes), [[3, 5], [1]], 'дорожки по порядку');
  assert.equal(laneOwner(w.streams, 5), 's1');
  assert.equal(laneOwner(w.streams, 8), null);
  w = toggleStreamLane(w, 's2', 5);
  assert.deepEqual(w.streams.map((s) => s.lanes), [[3], [1, 5]]);
  w = toggleStreamLane(w, 's2', 1);
  assert.deepEqual(w.streams.map((s) => s.lanes), [[3], [5]]);
});

test('сет в поток и обратно: «всем потокам» — поля нет', () => {
  const inRace = setStream(set('A'), 's1');
  assert.equal(inRace.stream, 's1');
  assert.ok(!('stream' in setStream(inRace, null)));
  const w = { ...addStream(plain), sets: [inRace, set('B')] };
  assert.equal(setStreamLabel(w, w.sets[0]), 'Stream 1');
  assert.equal(setStreamLabel(w, w.sets[1]), null);
  assert.equal(setsInStream(w, 's1'), 1);
});

test('убрать поток: его сеты остаются и идут всем; последний поток — документ снова обычный', () => {
  let w = addStream(addStream(plain));
  w = { ...w, sets: [set('A', 's1'), set('B', 's2'), set('C')] };
  w = toggleStreamLane(toggleStreamLane(w, 's1', 3), 's2', 1);
  assert.equal(laneMeters(w, null, 3), 200, 'дорожка потока: свой сет + общий');

  const one = removeStream(w, 's1');
  assert.deepEqual(one.streams.map((s) => s.key), ['s2']);
  assert.deepEqual(one.sets.map((s) => s.stream), [undefined, 's2', undefined]);
  assert.equal(laneMeters(one, null, 3), 200, 'дорожка без потока: два общих сета');

  const none = removeStream(one, 's2');
  assert.ok(!('streams' in none));
  assert.ok(none.sets.every((s) => !('stream' in s)));
  assert.equal(none.sets.length, 3);
});

// ── Этап 3: поток вида «заплывы» ─────────────────────────────────────────────
const { DEFAULT_HEATS, isRaceStream, MAX_HEATS, setStreamHeats, setStreamRace } = await import('./workout-streams.ts');

test('поток «заплывы»: пометить — вид и три заплыва; вернуть обычным — поля сняты', () => {
  const w = toggleStreamLane(addStream(addStream(plain)), 's1', 3);
  const race = setStreamRace(w, 's1', true);
  assert.deepEqual(race.streams[0], { key: 's1', title: null, lanes: [3], kind: 'race', heats: DEFAULT_HEATS });
  assert.equal(isRaceStream(race.streams[0]), true);
  assert.equal(isRaceStream(race.streams[1]), false, 'соседний поток не тронут');
  assert.equal(isRaceStream(null), false);
  assert.equal(w.streams[0].kind, undefined, 'исходный документ не тронут');

  const back = setStreamRace(race, 's1', false);
  assert.deepEqual(back.streams[0], { key: 's1', title: null, lanes: [3] }, 'как документ этапов 1–2');
});

test('число заплывов: в границах 1..20, только у потока «заплывы»; число переживает выключение и включение', () => {
  let w = setStreamRace(addStream(addStream(plain)), 's1', true);
  w = setStreamHeats(w, 's1', 5);
  assert.equal(w.streams[0].heats, 5);
  assert.equal(setStreamHeats(w, 's1', 0).streams[0].heats, 1);
  assert.equal(setStreamHeats(w, 's1', 99).streams[0].heats, MAX_HEATS);
  assert.equal(setStreamHeats(w, 's1', 2.6).streams[0].heats, 3);
  assert.equal(setStreamHeats(w, 's2', 4).streams[1].heats, undefined, 'обычному потоку число заплывов не ставится');
  // Повторное «Races» на потоке, который уже «заплывы», число заплывов не сбрасывает.
  assert.equal(setStreamRace(w, 's1', true).streams[0].heats, 5);
});
