// Юнит-тесты чистых функций workout (CF6, docs/plans/trainings-coach-flow-plan.md §5.5).
// Запуск: `npm --prefix client test`.

import './ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const { fillByStep, formatSendOff, parseSendOff } = await import('./workout-time.ts');
const { formatKm, kmRange, laneMeters, levelMeters, planKmRange } = await import('./workout-totals.ts');
const { laneStreamKey, setSwumBy, workoutForLevel, workoutForStream } = await import('./workout-for-level.ts');
const {
  cellLabel, intensityKeys, levelAbbr, lineDir, lineSummary, parseCellLabel, parseRepsDistance, parseRepsPrint, printRepsDistanceLabel, setAudience,
} = await import('./workout-format.ts');

const ADV = 1, INT = 2, DEV = 3, BEG = 4;

const line = (reps, distance, text, times = [], intensity = null) => ({
  reps, distance, text, intensity,
  per_level: Object.fromEntries(times.map((t, i) => [String(i + 1), parseCellLabel(t)]).filter(([, c]) => c.send_off || c.reps)),
});

/** Первый лист тренера (задача CF6, «Примеры»), введённый руками: уровни 1–4 сверху вниз. */
const sheet1 = {
  note: null,
  sets: [
    { title: 'Warm-up', repeat: 1, level_ids: null, lines: [line(1, 200, 'חימום חופשי')] },
    {
      title: 'Snorkel', repeat: 1, level_ids: null, lines: [
        line(4, 150, 'שנורקל'),
        line(1, null, "1- 50 רק ימין + 50 רק שמאל + 50 קאץ'-אפ"),
        line(1, null, '2- 25 כלב + 25 כלב שתי ידיים'),
      ],
    },
    {
      title: 'סט 1 = כפות ופולי', repeat: 1, level_ids: null, lines: [
        line(4, 25, 'חתירה בלי נשימה', [':35', ':40', ':45', ':50']),
        line(4, 100, 'חתירה', ['1:40', '1:50', '2:00', '3× 2:10'], '2-3V'),
        line(4, 50, '25 גב + 25 חתירה', ['1:00', '1:10', '1:20'], '2V'),
        line(1, 50, 'קל'),
      ],
    },
    {
      title: 'סט 2 = כפות וזומרס', repeat: 1, level_ids: null, lines: [
        line(4, 25, 'חזה עם רגליים פרפר', ['25', '30', '35']),
        line(4, 100, 'חתירה', ['1:30', '1:40', '1:50', '3× 2:00'], '2-3V'),
        line(4, 50, 'חתירה הלוך "ברקס"'),
        line(1, 50, 'קל'),
      ],
    },
    {
      title: 'סט 3 = רק רמה 4+5', repeat: 1, level_ids: [ADV], lines: [
        line(4, 25, 'מעורב', ['35']),
        line(2, 100, 'חתירה', ['1:50'], '1V'),
        line(4, 50, 'חתירה גרירה'),
      ],
    },
  ],
};

test('лист 1: 2.8 км у верхнего уровня, 2.1 км у уровня с 3×100', () => {
  assert.equal(levelMeters(sheet1, ADV), 2800);
  assert.equal(formatKm(levelMeters(sheet1, ADV)), '2.8 km');
  assert.equal(levelMeters(sheet1, BEG), 2100);
  assert.equal(formatKm(levelMeters(sheet1, BEG)), '2.1 km');
  assert.equal(levelMeters(sheet1, INT), 2300);
  assert.equal(kmRange([ADV, INT, DEV, BEG].map((id) => levelMeters(sheet1, id))), '2.1–2.8 km');
});

test('повтор сета умножает его метры', () => {
  const w = { sets: [{ repeat: 2, level_ids: null, lines: [line(3, 100, 'free')] }] };
  assert.equal(levelMeters(w, ADV), 600);
});

test('дорожка без уровня — только сеты для всех', () => {
  assert.equal(levelMeters(sheet1, null), 2300); // 200 + 600 + 750 + 750, без своих повторов
});

test('версия уровня: Intermediate видит свои времена и не видит сет «только Advanced»', () => {
  const mine = workoutForLevel(sheet1, INT);
  assert.equal(mine.sets.length, 4);
  assert.ok(!mine.sets.some((s) => s.title.includes('סט 3')));
  const row = mine.sets[2].lines[1];
  assert.deepEqual(Object.keys(row.per_level), ['2']);
  assert.equal(row.per_level['2'].send_off, '1:50');
  assert.equal(workoutForLevel(sheet1, ADV).sets.length, 5);
  assert.equal(workoutForLevel(null, ADV), null);
});

test('время выхода: разбор и запись', () => {
  assert.equal(parseSendOff('1:40'), 100);
  assert.equal(parseSendOff(':35'), 35);
  assert.equal(parseSendOff('35'), 35);
  assert.equal(parseSendOff('2:30-40'), null);
  assert.equal(parseSendOff('rest :20'), null);
  assert.equal(formatSendOff(50), ':50');
  assert.equal(formatSendOff(130), '2:10');
});

test('по шагу: «35 | 40 | 45» при четырёх уровнях — четвёртое :50 с пометкой', () => {
  assert.deepEqual(fillByStep(['35', '40', '45', '']), { values: ['35', '40', '45', ':50'], filled: [false, false, false, true] });
  assert.deepEqual(fillByStep(['1:40', '1:50', '', '']).values, ['1:40', '1:50', '2:00', '2:10']);
  // Одно время — шага нет.
  assert.deepEqual(fillByStep(['1:40', '', '']).filled, [false, false, false]);
  // Уже введённое дальше не трогается.
  assert.deepEqual(fillByStep(['1:00', '1:10', '', '2:00', '']).values, ['1:00', '1:10', '1:20', '2:00', '2:10']);
});

test('поле «повторы × дистанция» и ячейка уровня', () => {
  assert.deepEqual(parseRepsDistance('4x100'), { reps: 4, distance: 100 });
  assert.deepEqual(parseRepsDistance('4 × 25'), { reps: 4, distance: 25 });
  assert.deepEqual(parseRepsDistance('100X4'), { reps: 4, distance: 100 });
  assert.deepEqual(parseRepsDistance('200'), { reps: 1, distance: 200 });
  assert.equal(parseRepsDistance('abc'), null);
  assert.deepEqual(parseCellLabel('3× 2:10'), { reps: 3, send_off: '2:10' });
  assert.deepEqual(parseCellLabel(' 1:40 '), { reps: null, send_off: '1:40' });
  assert.equal(cellLabel({ reps: 3, send_off: '2:10' }), '3× 2:10');
  assert.equal(lineSummary({ reps: 4, distance: 100, text: 'free', intensity: '2-3V' }), '4×100 free · 2-3V');
});

test('подпись повторов для печати (reps_print): голова листа, поле «Print as», метры и версия уровня', () => {
  // Голова печатного листа: запись тренера в скобках, порядок «повторы×дистанция» тот же.
  assert.equal(printRepsDistanceLabel(3, 200, '2-3'), '(2-3)×200');
  assert.equal(printRepsDistanceLabel(1, 200, '1-2'), '(1-2)×200', 'и при одном повторе');
  assert.equal(printRepsDistanceLabel(8, 50, ' 6–8 '), '(6–8)×50');
  // Подписи нет — как на сайте; нет дистанции — подпись игнорируется.
  assert.equal(printRepsDistanceLabel(3, 200, null), '3×200');
  assert.equal(printRepsDistanceLabel(3, 200, '  '), '3×200');
  assert.equal(printRepsDistanceLabel(3, null, '2-3'), '3×');
  assert.equal(printRepsDistanceLabel(1, null, '2-3'), '');

  // Поле редактора: пусто — null, годное — без краевых пробелов, негодное — undefined (остаётся прежнее).
  assert.equal(parseRepsPrint(' 2-3 '), '2-3');
  assert.equal(parseRepsPrint('10 – 12'), '10 – 12');
  assert.equal(parseRepsPrint('   '), null);
  assert.equal(parseRepsPrint('2-3x'), undefined);
  assert.equal(parseRepsPrint('(2-3)'), undefined);
  assert.equal(parseRepsPrint('1234567890123'), undefined, 'длиннее 12 знаков');
  assert.equal(parseRepsPrint('123456789012'), '123456789012');

  // На сайте подписи нет нигде: сводка строки — числом.
  const ranged = { reps: 3, reps_print: '2-3', distance: 200, text: 'free', intensity: null, per_level: { [String(INT)]: { reps: 2, send_off: '3:30' } } };
  assert.equal(lineSummary(ranged), '3×200 free');
  // Метры считаются по reps (и по своим повторам уровня), подпись их не меняет.
  const workout = { note: null, sets: [{ title: 'x', repeat: 1, level_ids: null, lines: [ranged] }] };
  assert.equal(levelMeters(workout, ADV), 600);
  assert.equal(levelMeters(workout, INT), 400);
  // Версия уровня несёт подпись дальше — до модели листа.
  assert.equal(workoutForLevel(workout, INT).sets[0].lines[0].reps_print, '2-3');
  assert.equal(workoutForLevel(workout, null).sets[0].lines[0].reps_print, '2-3');
});

test('подписи уровней и сетов', () => {
  assert.equal(levelAbbr('Advanced'), 'Adv');
  assert.equal(levelAbbr('Fast'), 'Fast');
  const levels = [{ id: ADV, name: 'Advanced' }, { id: INT, name: 'Intermediate' }, { id: DEV, name: 'Developing' }];
  assert.equal(setAudience({ level_ids: null }, levels), 'Everyone');
  assert.equal(setAudience({ level_ids: [ADV] }, levels), 'Advanced only');
  assert.equal(setAudience({ level_ids: [ADV, INT] }, levels), 'Adv, Int');
});

test('направление строки: иврит — rtl, латиница и пусто — ltr', () => {
  assert.equal(lineDir("(75 חתירה 2V '15 + 25 ספרינט סגנון + 25 קל)"), 'rtl');
  assert.equal(lineDir('free 2-3V'), 'ltr');
  assert.equal(lineDir(null), 'ltr');
  assert.equal(lineDir(''), 'ltr');
});

test('строка без слов берёт направление тренировки (лист 29.11: «50 4V+», «100» на иврите)', () => {
  for (const text of ['4V+', '', null, '1-3V', '+']) assert.equal(lineDir(text, 'rtl'), 'rtl', String(text));
  assert.equal(lineDir('free 2-3V', 'rtl'), 'ltr', 'латинское слово — своё направление');
  assert.equal(lineDir('חתירה 1-3V', 'ltr'), 'rtl', 'иврит — своё направление');
  assert.equal(lineDir('4V+'), 'ltr', 'без подсказки — как раньше');
});

test('версия уровня: сет без названия — «Set N» по общему номеру, пропуск не сдвигает номера', () => {
  const plain = (levelIds) => ({ title: null, repeat: 1, level_ids: levelIds, lines: [line(1, 100, 'x')] });
  const w = { note: null, sets: [plain(null), plain([ADV]), plain(null)] };
  assert.deepEqual(workoutForLevel(w, INT).sets.map((s) => s.title), ['Set 1', 'Set 3']);
  assert.deepEqual(workoutForLevel(w, ADV).sets.map((s) => s.title), ['Set 1', 'Set 2', 'Set 3']);
  assert.equal(workoutForLevel(sheet1, ADV).sets[0].title, 'Warm-up', 'своё название не трогаем');
});

test('версия уровня сохраняет main: у плывущих главных метка есть, у уровня без главного — нет', () => {
  const set = (levelIds, main) => ({ title: null, repeat: 1, level_ids: levelIds, ...(main ? { main: true } : {}), lines: [line(1, 100, 'x')] });
  const w = { note: null, sets: [set(null, true), set(null, false), set([ADV], true)] };
  assert.deepEqual(workoutForLevel(w, ADV).sets.map((s) => !!s.main), [true, false, true]);
  assert.deepEqual(workoutForLevel(w, INT).sets.map((s) => !!s.main), [true, false]);
  const onlyAdvMain = { note: null, sets: [set(null, false), set([ADV], true)] };
  assert.ok(workoutForLevel(onlyAdvMain, INT).sets.every((s) => !s.main), 'уровень без главного сета видит версию без метки');
});

// ── Потоки занятия (01.12.2026, «אימון תחרויות») ─────────────────────────────
// Лист 01.12: заплывы на дорожках 3–7 (уровня у дорожек нет), обычная тренировка на 1, 2, 8.
const sheetRace = {
  note: 'מקצה 1: …',
  streams: [
    { key: 'race', title: 'תחרויות', lanes: [3, 4, 5, 6, 7] },
    { key: 'regular', title: 'אימון רגיל', lanes: [1, 2, 8] },
  ],
  sets: [
    { title: 'חימום תחרויות', stream: 'race', repeat: 1, level_ids: null, lines: [line(1, 200, 'חופשי'), line(1, 100, 'תרגילי סגנון'), line(1, 200, null, [], '2V'), line(4, 50, '(1V 25 + 4V 25)')] },
    { title: 'תחרויות', stream: 'race', repeat: 1, level_ids: null, lines: [line(1, 100, '20:20'), line(1, 100, '20:30'), line(1, 50, '20:40'), line(1, 50, '20:50')] },
    { title: 'אימון רגיל', stream: 'regular', repeat: 1, level_ids: null, lines: [line(1, 200, 'חופשי'), line(1, 100, 'תרגילי סגנון')] },
    { title: 'זומרס', stream: 'regular', repeat: 2, level_ids: null, lines: [line(2, 50, 'רגליים', ['1:15', '1:15', '1:15', '1:15']), line(1, 100, 'מלא', ['2:00', '2:00', '2:00', '2:00'])] },
    { title: null, stream: 'regular', repeat: 1, level_ids: null, lines: [line(4, 25, 'חתירה', [':40', ':40', ':40', ':40']), line(4, 100, 'חתירה', ['2:20', '2:20', '2× 2:20', '2× 2:20'], '1V'), line(6, 50, '1 X 3V', ['1:15', '1:15', '1:15', '1:15'])] },
    { title: 'כפות', stream: 'regular', repeat: 1, level_ids: null, lines: [line(4, 25, 'חתירה', [':40', ':40', ':40', ':40']), line(4, 100, 'חתירה', ['2:20', '2:20', '2× 2:20', '2× 2:20'], '1V'), line(6, 50, '1 X 4V', ['1:15', '1:15', '1:15', '1:15'])] },
  ],
};

test('потоки: дорожка получает сеты своего потока, км считаются по нему', () => {
  assert.equal(laneStreamKey(sheetRace, 4), 'race');
  assert.equal(laneStreamKey(sheetRace, 8), 'regular');
  assert.equal(laneStreamKey(sheetRace, 9), null, 'дорожка ни в одном потоке');
  assert.equal(laneStreamKey(sheet1, 4), undefined, 'потоков нет — отбор не делается');
  assert.equal(laneStreamKey(sheetRace, null), undefined);

  // Заплывы: дорожка без уровня — 700 + 300; обычная: 2300 у верхних уровней, 1900 у нижних (лист «1.9 – 2.3»).
  assert.equal(laneMeters(sheetRace, null, 4), 1000);
  assert.equal(laneMeters(sheetRace, INT, 2), 2300);
  assert.equal(laneMeters(sheetRace, BEG, 1), 1900);
  // Уровень не решает, кто плывёт заплывы: Advanced на дорожке заплывов — 1000.
  assert.equal(laneMeters(sheetRace, ADV, 5), 1000);
  // Без потока — как до потоков: всё подряд (так считать нельзя, поэтому есть laneMeters).
  assert.equal(levelMeters(sheetRace, INT), 3300);

  const race = workoutForLevel(sheetRace, null, 4);
  assert.deepEqual(race.sets.map((s) => s.title), ['חימום תחרויות', 'תחרויות']);
  const regular = workoutForLevel(sheetRace, BEG, 1);
  assert.deepEqual(regular.sets.map((s) => s.title), ['אימון רגיל', 'זומרס', 'Set 3', 'כפות'], 'номер сета — третий в своём потоке (заплывы идут параллельно)');
  assert.equal(regular.sets[2].lines[1].per_level[String(BEG)].reps, 2);
  // В версии потоков нет — её метры считаются как у обычного workout (так приходит и level_workout сервера).
  assert.ok(regular.sets.every((s) => !('stream' in s)));
  assert.equal(levelMeters(regular, BEG), 1900);
  assert.deepEqual(workoutForStream(sheetRace, INT, 'regular').sets.length, 4);
  assert.equal(workoutForLevel(sheetRace, INT).sets.length, 6, 'дорожку не назвали — потоки не учитываются');
});

test('потоки: сет без потока плывут все; разброс км по плану дорожек', () => {
  const shared = { repeat: 1, level_ids: null, lines: [line(1, 300, 'x')] };
  assert.ok(setSwumBy(shared, null, 'race'));
  assert.ok(setSwumBy(shared, null, null), 'дорожка ни в одном потоке плывёт общий сет');
  assert.ok(!setSwumBy({ ...shared, stream: 'race' }, null, null));
  assert.ok(!setSwumBy({ ...shared, stream: 'race' }, ADV, 'regular'));
  assert.ok(setSwumBy({ ...shared, stream: 'race' }, ADV), 'поток не назван — не учитывается');

  const lanes = [
    { lane_no: 1, level: { id: BEG } }, { lane_no: 2, level: { id: INT } }, { lane_no: 3, level: null },
    { lane_no: 4, level: null }, { lane_no: 8, level: { id: INT } },
  ];
  assert.equal(planKmRange(sheetRace, lanes), '1.0–2.3 km');
  // Без потоков — по уровням дорожек, как раньше; плана нет — одна сумма «для всех».
  assert.equal(planKmRange(sheet1, [{ lane_no: 1, level: { id: ADV } }, { lane_no: 2, level: { id: BEG } }]), '2.1–2.8 km');
  assert.equal(planKmRange(sheet1, null), '2.3 km');
  assert.equal(planKmRange({ sets: [] }, lanes), null);
});

test('нагрузка → чипы шкалы V0–V5', () => {
  assert.deepEqual(intensityKeys('3V'), ['v3']);
  assert.deepEqual(intensityKeys('V4'), ['v4']);
  assert.deepEqual(intensityKeys('2-3V'), ['v2', 'v3']);
  assert.deepEqual(intensityKeys('Sprint'), ['sprint']);
  assert.equal(intensityKeys('easy'), null);
  assert.equal(intensityKeys(null), null);
  assert.equal(intensityKeys('3-2V'), null);
});
