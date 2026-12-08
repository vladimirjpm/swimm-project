// Юнит-тесты модели листа печати (docs/plans/workout-print-plan.md, §3.2–3.6, §8.1).
// Фикстуры — архив листов тренера `docs/workouts/sheets/` (26.11 — Intermediate, 22.11 — другой лист).
// Запуск: `npm --prefix client test`.

import '../ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
const { toSheetModel, restLabel, sendOffLabel, mainTitleParts, sheetDir, splitMain, isMainSet, textLevelParts, richText } = await import('./print-sheet-model.ts');
const { workoutForLevel } = await import('../workout-for-level.ts');
const { levelMeters, setMeters } = await import('../workout-totals.ts');

const sheet = (name) => JSON.parse(readFileSync(new URL(`../../../../../../../../docs/workouts/sheets/${name}.json`, import.meta.url), 'utf8'));

const INT = 37; // Intermediate в листах 22.11 / 26.11 (ключи per_level: 36–39)
const LEVEL = { rank: 2, name: 'Intermediate' };
const source = (workout, levelId = INT) => ({ workout, levelId, level: LEVEL, groupName: 'דולפין נתניה מאסטרס' });

/** Лист 26.11 в версии уровня; `mainNos` — номера сетов (с 1), отмеченные главными. */
function sheet2611({ mainNos = [] } = {}) {
  const full = sheet('2026-11-26-1945');
  full.sets.forEach((set, i) => { if (mainNos.includes(i + 1)) set.main = true; });
  return workoutForLevel(full, INT);
}

const plainSet = (title, main = false, lines = [{ reps: 1, distance: 100, text: 'free', intensity: null, per_level: null }]) =>
  ({ title, repeat: 1, level_ids: null, lines, ...(main ? { main: true } : {}) });

test('restLabel: «rest :10» → «R:0:10», «Rest:30» → «R:0:30», «rest 0:30» → «R:0:30» (ноль не удваивается); остальное как есть', () => {
  assert.equal(restLabel('rest :10'), 'R:0:10');
  assert.equal(restLabel('Rest:30'), 'R:0:30');
  assert.equal(restLabel('rest 0:30'), 'R:0:30');
  assert.equal(restLabel('rest 0:10'), 'R:0:10', 'уже с минутами — без второго нуля');
  assert.equal(restLabel('rest :30'), 'R:0:30');
  assert.equal(restLabel('rest 30'), 'R:0:30', 'голые секунды — тоже с нулём минут');
  assert.equal(restLabel('rest 1:00'), 'R:1:00', 'минуты есть — как есть');
  assert.equal(restLabel('rest 90'), 'R:90', 'не секунды — не трогаем');
  assert.equal(restLabel('1:45'), '1:45');
  assert.equal(restLabel(':35'), ':35');
  assert.equal(restLabel('R:20'), 'R:0:20', 'уже «R:20» (секунды) — тоже с нулём');
  assert.equal(restLabel('R:0:20'), 'R:0:20');
  assert.equal(restLabel('rest'), 'rest');
  assert.equal(restLabel(null), '');
  assert.equal(restLabel(undefined), '');
});

test('sheetDir: иврит → rtl; английский → ltr; смешанный — по большинству', () => {
  assert.equal(sheetDir(sheet2611()), 'rtl');
  assert.equal(sheetDir(workoutForLevel(sheet('2026-11-22-2000'), INT)), 'rtl');
  const line = (text) => ({ reps: 1, distance: 100, text, intensity: null, per_level: null });
  const en = { sets: [plainSet('Warm-up', false, [line('free'), line('kick 2V'), line('pull')])] };
  assert.equal(sheetDir(en), 'ltr');
  const mixedHe = { sets: [plainSet('x', false, [line('חתירה'), line('גב'), line('free')])] };
  assert.equal(sheetDir(mixedHe), 'rtl');
  const mixedEn = { sets: [plainSet('x', false, [line('חתירה'), line('free'), line('kick')])] };
  assert.equal(sheetDir(mixedEn), 'ltr');
  assert.equal(sheetDir({ sets: [plainSet('x', false, [line('חתירה'), line('free')])] }), 'ltr', 'поровну — ltr');
  assert.equal(sheetDir({ sets: [] }), 'ltr');
  // у строки нет букв — решают названия
  assert.equal(sheetDir({ sets: [plainSet('מרכזי', false, [line('')])] }), 'rtl');
});

test('лист 26.11 без отметки: нет главного → раскладки «главный справа» нет, кубы по порядку', () => {
  const m = toSheetModel(source(sheet2611()));
  assert.equal(m.mainLayout, null);
  assert.deepEqual(m.cubes.map((c) => c.no), [1, 2, 3, 4, 5]);
  assert.equal(m.dir, 'rtl');
  assert.ok(m.cubes.every((c) => !c.main));
});

test('лист 26.11: итог 2.5 km, метры сетов = setMeters, «2×» у сета с repeat', () => {
  const workout = sheet2611();
  const m = toSheetModel(source(workout));
  assert.equal(m.header.kmLabel, '2.5 km');
  assert.equal(m.totalMeters, levelMeters(workout, INT));
  assert.equal(m.totalMeters, 2500);
  m.cubes.forEach((c, i) => assert.equal(c.meters, setMeters(workout.sets[i], INT)));
  assert.equal(m.cubes[0].metersLabel, '300 m');
  const centre = m.cubes[3];
  assert.equal(centre.repeat, 2);
  assert.equal(centre.metersLabel, '1100 m');
  assert.deepEqual(m.header.level, LEVEL);
  assert.equal(m.header.groupName, 'דולפין נתניה מאסטרס');
});

test('лист 26.11: названия — свои или «Set N» по номеру у тренера', () => {
  const m = toSheetModel(source(sheet2611()));
  assert.deepEqual(m.cubes.map((c) => c.title), ['Set 1', 'שנורקל', 'כפות', 'מרכזי · סט שני עם זומרס', 'Set 5']);
});

test('лист 26.11: «rest :30» уезжает в «R:0:30», ячейка у строки без иврита на месте', () => {
  const m = toSheetModel(source(sheet2611()));
  const cells = m.cubes.flatMap((c) => c.lines.map((l) => l.cell));
  assert.ok(cells.includes('R:0:10') && cells.includes('R:0:30'));
  assert.ok(cells.every((c) => !/rest/i.test(c)), cells.join('|'));
  const centre = m.cubes[3];
  const row = centre.lines.find((l) => l.head === '2×50');
  assert.equal(row.cell, 'R:0:30');
  assert.equal(row.textDir, 'ltr', 'строка без иврита — свой bidi внутри подписи');
  assert.equal(m.cellChars, 6, 'самая длинная ячейка листа — «R:0:30»');
});

test('лист 26.11 с главным ④: правая колонка — главный, слева кубы и указатель «➜ ④» после ③ и перед ⑤', () => {
  const m = toSheetModel(source(sheet2611({ mainNos: [4] })));
  assert.deepEqual(m.mainLayout.right.map((c) => c.no), [4]);
  assert.ok(m.mainLayout.right[0].main);
  assert.deepEqual(m.mainLayout.left.map((i) => (i.kind === 'cube' ? i.cube.no : `➜${i.nos.join(',')}`)), [1, 2, 3, '➜4', 5]);
  // номера кубов не зависят от колонки
  assert.deepEqual(m.cubes.map((c) => c.no), [1, 2, 3, 4, 5]);
});

test('несколько главных (В17): все в правой колонке по порядку; подряд идущие — одним указателем', () => {
  const sets = [plainSet('a'), plainSet('b', true), plainSet('c'), plainSet('d', true), plainSet('e', true), plainSet('f')];
  const m = toSheetModel(source({ sets }, null));
  assert.deepEqual(m.mainLayout.right.map((c) => c.no), [2, 4, 5]);
  assert.deepEqual(
    m.mainLayout.left.map((i) => (i.kind === 'cube' ? i.cube.no : `➜${i.nos.join(',')}`)),
    [1, '➜2', 3, '➜4,5', 6],
  );
});

test('главный первым или последним — указатель всё равно стоит на его месте', () => {
  const first = toSheetModel(source({ sets: [plainSet('a', true), plainSet('b')] }, null));
  assert.deepEqual(first.mainLayout.left.map((i) => i.kind), ['pointer', 'cube']);
  const last = toSheetModel(source({ sets: [plainSet('a'), plainSet('b', true)] }, null));
  assert.deepEqual(last.mainLayout.left.map((i) => i.kind), ['cube', 'pointer']);
});

test('все сеты главные или сет один → нет раскладки «главный справа» (кубы)', () => {
  assert.equal(toSheetModel(source({ sets: [plainSet('a', true), plainSet('b', true)] }, null)).mainLayout, null);
  assert.equal(toSheetModel(source({ sets: [plainSet('a', true)] }, null)).mainLayout, null);
  assert.equal(toSheetModel(source({ sets: [plainSet('a')] }, null)).mainLayout, null);
  assert.equal(splitMain([]), null);
});

test('isMainSet: читает main безопасно, без поля в типе', () => {
  assert.equal(isMainSet({ title: 'x', repeat: 1, lines: [] }), false);
  assert.equal(isMainSet({ title: 'x', repeat: 1, lines: [], main: false }), false);
  assert.equal(isMainSet({ title: 'x', repeat: 1, lines: [], main: true }), true);
  // main доезжает через версию уровня (`...set`)
  const full = { sets: [{ ...plainSet('a'), main: true }, plainSet('b')] };
  assert.equal(isMainSet(workoutForLevel(full, INT).sets[0]), true);
});

test('уровень, не плывущий главный сет: главного нет → кубы', () => {
  const full = { sets: [plainSet('a'), { ...plainSet('main', true), level_ids: [1] }, plainSet('c')] };
  const m = toSheetModel(source(full, INT));
  assert.equal(m.mainLayout, null);
  assert.deepEqual(m.cubes.map((c) => c.no), [1, 3], 'полный workout: пропуск — дырка в нумерации, как у «Set N»');
  assert.deepEqual(m.cubes.map((c) => c.title), ['a', 'c']);
  // тот же workout для уровня, который сет плывёт, — главный есть
  assert.deepEqual(toSheetModel(source(full, 1)).mainLayout.right.map((c) => c.no), [2]);
});

test('setNumbers: номера тренера, когда дырку уже сделал отсев (версия уровня с сервера)', () => {
  const m = toSheetModel({ ...source({ sets: [plainSet('a'), plainSet('c')] }, INT), setNumbers: [1, 3] });
  assert.deepEqual(m.cubes.map((c) => c.no), [1, 3]);
  assert.equal(toSheetModel(source({ sets: [{ ...plainSet(null) }] }, null)).cubes[0].title, 'Set 1');
});

test('свои повторы уровня (cell.reps): в подписи, в ячейке и в метрах', () => {
  const line = { reps: 4, distance: 100, text: 'חתירה', intensity: null, per_level: { [INT]: { reps: 3, send_off: '1:45' }, 1: { reps: null, send_off: '1:30' } } };
  const workout = { sets: [{ title: 'x', repeat: 2, level_ids: null, lines: [line] }] };
  const m = toSheetModel(source(workout));
  assert.equal(m.cubes[0].lines[0].head, '3×100');
  assert.equal(m.cubes[0].lines[0].cell, '3× @1:45', 'время выхода — со знаком @ (§10)');
  assert.equal(m.cubes[0].meters, 600, '2 × 3 × 100');
  assert.equal(m.totalMeters, 600);
  assert.equal(m.cellChars, 8);
  // другой уровень — свои 4×100 и своё время
  const other = toSheetModel(source(workout, 1));
  assert.equal(other.cubes[0].lines[0].head, '4×100');
  assert.equal(other.cubes[0].lines[0].cell, '@1:30');
  // дорожка без уровня — ячеек нет
  assert.equal(toSheetModel(source(workout, null)).cubes[0].lines[0].cell, '');
});

test('подпись повторов для печати (reps_print): голова «(2-3)×200», метры и км — по числу повторов', () => {
  const ranged = { reps: 3, reps_print: '2-3', distance: 200, text: 'חתירה', intensity: null, per_level: { [INT]: { reps: null, send_off: '3:30' }, 1: { reps: 2, send_off: '3:10' } } };
  const eight = { reps: 8, reps_print: '6-8', distance: 50, text: 'גב', intensity: null, per_level: null };
  const plain = { reps: 4, distance: 100, text: 'חזה', intensity: null, per_level: null };
  const noDistance = { reps: 2, reps_print: '1-2', distance: null, text: 'זינוקים', intensity: null, per_level: null };
  const workout = { sets: [{ title: 'x', repeat: 1, level_ids: null, lines: [ranged, eight, plain, noDistance] }] };

  const m = toSheetModel(source(workout));
  assert.deepEqual(m.cubes[0].lines.map((l) => l.head), ['(2-3)×200', '(6-8)×50', '4×100', '2×']);
  assert.equal(m.cubes[0].meters, 1400, '3×200 + 8×50 + 4×100');
  assert.equal(m.totalMeters, 1400);

  // Своё число повторов уровня: подпись та же (она у строки), метры — по своим повторам.
  const own = toSheetModel(source(workout, 1));
  assert.equal(own.cubes[0].lines[0].head, '(2-3)×200');
  assert.equal(own.cubes[0].meters, 1200, '2×200 + 8×50 + 4×100');

  // Через версию уровня (так лист получает документ) подпись доезжает.
  const viaLevel = toSheetModel(source(workoutForLevel(workout, INT)));
  assert.deepEqual(viaLevel.cubes[0].lines.map((l) => l.head), ['(2-3)×200', '(6-8)×50', '4×100', '2×']);
  assert.equal(viaLevel.totalMeters, 1400);

  // Пустая подпись — как без неё.
  const blank = toSheetModel(source({ sets: [plainSet('a', false, [{ ...ranged, reps_print: '  ' }])] }));
  assert.equal(blank.cubes[0].lines[0].head, '3×200');
});

test('ширина ячейки — по самой длинной ячейке листа после «R:»', () => {
  const mk = (cell) => ({ reps: 1, distance: 50, text: 'x', intensity: null, per_level: { [INT]: cell } });
  const workout = { sets: [plainSet('a', false, [mk({ send_off: 'rest :30' }), mk({ send_off: '1:45' })]), plainSet('b', false, [mk({ reps: 3, send_off: '2:10' })])] };
  const m = toSheetModel(source(workout));
  assert.deepEqual(m.cubes.map((c) => c.lines.map((l) => l.cell)), [['R:0:30', '@1:45'], ['3× @2:10']]);
  assert.equal(m.cellChars, 8);
  assert.equal(toSheetModel(source({ sets: [plainSet('a')] }, null)).cellChars, 0);
});

test('нагрузка: «1-3V» → три чипа, «2V» → один, «sprint» → один, непонятная → текст', () => {
  const mk = (intensity) => ({ reps: 1, distance: 50, text: 'x', intensity, per_level: null });
  const m = toSheetModel(source({ sets: [plainSet('a', false, [mk('1-3V'), mk('2V'), mk('sprint'), mk('easy'), mk(null)])] }, null));
  const [a, b, c, d, e] = m.cubes[0].lines;
  assert.deepEqual(a.chips, ['V1', 'V2', 'V3']);
  assert.deepEqual(b.chips, ['V2']);
  assert.deepEqual(c.chips, ['Sprint']);
  assert.equal(d.chips, null);
  assert.equal(d.intensityText, 'easy');
  assert.equal(e.chips, null);
  assert.equal(e.intensityText, null);
});

test('лист 26.11: чип «V2» у строк с нагрузкой 2V; строки без текста и данных не печатаются', () => {
  const m = toSheetModel(source(sheet2611()));
  assert.deepEqual(m.cubes[2].lines[0].chips, ['V2']);
  const empty = { reps: 1, distance: null, text: '  ', intensity: null, per_level: null };
  const withEmpty = toSheetModel(source({ sets: [plainSet('a', false, [empty, { ...empty, text: 'קל' }])] }, null));
  assert.equal(withEmpty.cubes[0].lines.length, 1);
});

test('заметка тренера и пустой workout', () => {
  assert.equal(toSheetModel(source({ note: '  Fins today  ', sets: [plainSet('a')] }, null)).note, 'Fins today');
  assert.equal(toSheetModel(source({ note: null, sets: [plainSet('a')] }, null)).note, null);
  const empty = toSheetModel(source({ note: 'x', sets: [] }, null));
  assert.deepEqual(empty.cubes, []);
  assert.equal(empty.header.kmLabel, '0.0 km');
});

test('лист 22.11 (другой лист): модель собирается, номера по порядку, метры сходятся', () => {
  const workout = workoutForLevel(sheet('2026-11-22-2000'), INT);
  const m = toSheetModel(source(workout));
  assert.equal(m.cubes.length, workout.sets.length);
  assert.deepEqual(m.cubes.map((c) => c.no), workout.sets.map((_, i) => i + 1));
  assert.equal(m.totalMeters, levelMeters(workout, INT));
  assert.ok(m.cubes.every((c) => c.lines.length > 0));
  assert.ok(m.cubes.flatMap((c) => c.lines).every((l) => !/rest/i.test(l.cell)));
});

// ── Уровни нагрузки в тексте строки (хендофф 27.11 §5, §8) ──────────────────────

const lvl = (label, prefix = '') => ({ kind: 'level', label, prefix });
const txt = (text) => ({ kind: 'text', text });

test('textLevelParts: «4V» и «V4» → чип V4; текст вокруг остаётся', () => {
  assert.deepEqual(textLevelParts('רגליים הלוך 2V חזור 4V'), [txt('רגליים הלוך '), lvl('V2'), txt(' חזור '), lvl('V4')]);
  assert.deepEqual(textLevelParts('V4'), [lvl('V4')]);
  assert.deepEqual(textLevelParts('kick V3 easy'), [txt('kick '), lvl('V3'), txt(' easy')]);
});

test('textLevelParts: «1-3V» — «1-» и чип V3 одной парой (один раз на V3, не диапазон)', () => {
  assert.deepEqual(textLevelParts('חתירה 1-3V, 1-1V'), [txt('חתירה '), lvl('V3', '1-'), txt(', '), lvl('V1', '1-')]);
  assert.deepEqual(textLevelParts('1-4V, 1-1V'), [lvl('V4', '1-'), txt(', '), lvl('V1', '1-')]);
});

test('textLevelParts: «4V-1V» → два чипа через дефис', () => {
  assert.deepEqual(textLevelParts('חתירה הגברה 1-4, 4V-1V, לשמור'), [txt('חתירה הגברה 1-4, '), lvl('V4'), txt('-'), lvl('V1'), txt(', לשמור')]);
});

test('textLevelParts: «Valve», «2Vx», «50V», «V8» и текст без уровней — без изменений', () => {
  for (const t of ['Valve', '2Vx', 'x2V', '12V', '50V', 'V8', 'VV', 'free 4x100', 'חתירה ארוך']) {
    assert.deepEqual(textLevelParts(t), [txt(t)], t);
  }
  assert.deepEqual(textLevelParts(''), []);
});

test('richText: без дублей — уровень в тексте есть → чипы поля intensity не добавляются; нет → добавляются', () => {
  assert.equal(richText('חתירה: 4 כפות אמות, הכל 2V', ['V2'], 'rtl').chips, null);
  assert.deepEqual(richText('חתירה', ['V2'], 'rtl').chips, ['V2']);
  assert.deepEqual(richText('', ['V1', 'V2'], 'rtl').chips, ['V1', 'V2']);
  assert.equal(richText('free', null, 'ltr').chips, null);
});

test('richText: направление — по буквам; строка без букв («1-4V, 1-1V») — направление листа', () => {
  assert.equal(richText('1-4V, 1-1V', null, 'rtl').dir, 'rtl');
  assert.equal(richText('1-4V, 1-1V', null, 'ltr').dir, 'ltr');
  assert.equal(richText('', null, 'rtl').dir, 'rtl');
  assert.equal(richText('kick 2V', null, 'rtl').dir, 'ltr', 'латиница кроме уровня — ltr');
  assert.equal(richText('חתירה 2V', null, 'ltr').dir, 'rtl');
});

test('лист 26.11: «8×50 … הכל 2V» + поле 2V → один [V2]; «1-4V, 1-1V» — по листу rtl', () => {
  const m = toSheetModel(source(sheet2611()));
  const paddles = m.cubes[2].lines[0];
  assert.equal(paddles.rich.chips, null);
  assert.equal(paddles.rich.parts.filter((p) => p.kind === 'level').length, 1);
  assert.deepEqual(paddles.chips, ['V2'], 'вид large по-прежнему видит поле');
  const noLetters = m.cubes[3].lines.find((l) => l.head === '2×50');
  assert.equal(noLetters.rich.dir, 'rtl');
  assert.equal(m.cubes[3].lines[0].rich.chips[0], 'V2', '«חתירה» + поле 2V — чип после текста');
});

test('время строки: свои повторы уровня — в дистанции («3×100»), время — без «3×»', () => {
  const line = { reps: 4, distance: 100, text: 'חתירה', intensity: null, per_level: { [INT]: { reps: 3, send_off: 'rest :20' } } };
  const m = toSheetModel(source({ sets: [{ title: 'x', repeat: 1, level_ids: null, lines: [line] }] }));
  const l = m.cubes[0].lines[0];
  assert.equal(l.head, '3×100');
  assert.equal(l.time, 'R:0:20');
  assert.equal(l.cell, '3× R:0:20');
  assert.equal(toSheetModel(source({ sets: [{ title: 'x', repeat: 1, level_ids: null, lines: [line] }] }, null)).cubes[0].lines[0].time, '');
});

test('ownTitle: своё название; «Set N» от версии уровня и пустое — null', () => {
  const m = toSheetModel(source(sheet2611()));
  assert.deepEqual(m.cubes.map((c) => c.ownTitle), [null, 'שנורקל', 'כפות', 'מרכזי · סט שני עם זומרס', null]);
  const server = toSheetModel({ ...source({ sets: [plainSet('a'), plainSet('Set 3')] }, INT), setNumbers: [1, 3] });
  assert.deepEqual(server.cubes.map((c) => c.ownTitle), ['a', null]);
  assert.equal(toSheetModel(source({ sets: [plainSet('Set 7')] }, null)).cubes[0].ownTitle, 'Set 7', 'чужой номер — название тренера');
});

// ── Хендофф 27.11, вторая версия: время выхода «@» (§10), слово главного сета (§4) ──────────────

test('sendOffLabel: «rest :20» → R:0:20 (отдых); «2:10» → @2:10, «:35» → @0:35 (выход, секунды без минут — с нулём); свой «@» — без второго; пусто — пусто', () => {
  assert.deepEqual(sendOffLabel('rest :20'), { label: 'R:0:20', kind: 'rest' });
  assert.deepEqual(sendOffLabel('R:20'), { label: 'R:0:20', kind: 'rest' }, 'уже «R:20» — тоже отдых, без «@»');
  assert.deepEqual(sendOffLabel('2:10'), { label: '@2:10', kind: 'send-off' });
  assert.deepEqual(sendOffLabel(':35'), { label: '@0:35', kind: 'send-off' });
  assert.deepEqual(sendOffLabel('@:30'), { label: '@0:30', kind: 'send-off' }, 'свой «@» без минут — тоже с нулём');
  assert.deepEqual(sendOffLabel('rest :10'), { label: 'R:0:10', kind: 'rest' }, 'отдых — с нулём минут, как «@0:30»');
  assert.deepEqual(sendOffLabel('rest 0:10'), { label: 'R:0:10', kind: 'rest' }, 'ноль не удваивается');
  assert.deepEqual(sendOffLabel('@1:55'), { label: '@1:55', kind: 'send-off' });
  assert.deepEqual(sendOffLabel(''), { label: '', kind: null });
  assert.deepEqual(sendOffLabel(null), { label: '', kind: null });
  assert.deepEqual(sendOffLabel('  '), { label: '', kind: null });
});

test('строка: time и timeKind — отдых / выход / нет; ячейка Large «3× @2:10»', () => {
  const mk = (send_off, reps = null) => ({ reps: 1, distance: 50, text: 'x', intensity: null, per_level: { [INT]: { reps, send_off } } });
  const m = toSheetModel(source({ sets: [plainSet('a', false, [mk('rest :20'), mk('2:10', 3), mk(null)])] }));
  assert.deepEqual(m.cubes[0].lines.map((l) => [l.time, l.timeKind, l.cell]), [
    ['R:0:20', 'rest', 'R:0:20'],
    ['@2:10', 'send-off', '3× @2:10'],
    ['', null, ''],
  ]);
});

test('mainTitleParts: «מרכזי · סט שני» → рамка «מרכזי» + «סט שני»; «מרכזי» → только рамка', () => {
  assert.deepEqual(mainTitleParts('מרכזי · סט שני', true), { word: 'מרכזי', rest: 'סט שני' });
  assert.deepEqual(mainTitleParts('מרכזי', true), { word: 'מרכזי', rest: null });
  assert.deepEqual(mainTitleParts('סט שני · מרכזי · זומרס', true), { word: 'מרכזי', rest: 'סט שני · זומרס' }, 'разделитель рядом с рамкой убирается');
});

test('mainTitleParts: «זומרס» с main → рамка Main + «זומרס»; без названия → Main; «Main · fins» → Main + fins; «main set» — без учёта регистра', () => {
  assert.deepEqual(mainTitleParts('זומרס', true), { word: 'Main', rest: 'זומרס' });
  assert.deepEqual(mainTitleParts(null, true), { word: 'Main', rest: null });
  assert.deepEqual(mainTitleParts('Main · fins', true), { word: 'Main', rest: 'fins' });
  assert.deepEqual(mainTitleParts('fins · main set', true), { word: 'main set', rest: 'fins' });
  assert.deepEqual(mainTitleParts('Mainly kick', true), { word: 'Main', rest: 'Mainly kick' }, 'часть целиком, не начало слова');
});

test('mainTitleParts: у сета без main название не разбирается', () => {
  assert.deepEqual(mainTitleParts('מרכזי · סט שני', false), { word: null, rest: 'מרכזי · סט שני' });
  assert.deepEqual(mainTitleParts(null, false), { word: null, rest: null });
});

test('лист 26.11 с главным ④: в кубе слово «מרכזי» в рамке и «סט שני עם זומרס» следом; у остальных рамки нет', () => {
  const m = toSheetModel(source(sheet2611({ mainNos: [4] })));
  assert.deepEqual(m.cubes.map((c) => [c.mainWord, c.titleRest]), [
    [null, null], [null, 'שנורקל'], [null, 'כפות'], ['מרכזי', 'סט שני עם זומרס'], [null, null],
  ]);
});

test('Large: те же части текста и то же слово главного — «1-3V, 1-1V» двумя чипами, intensity без дубля, чипа Main нет', () => {
  const m = toSheetModel(source(sheet2611({ mainNos: [4] })));
  const main = m.cubes[3];
  const levels = main.lines.flatMap((l) => l.rich.parts.filter((p) => p.kind === 'level').map((p) => p.prefix + p.label));
  assert.ok(levels.includes('1-V3') && levels.includes('1-V1'), levels.join());
  const eight = m.cubes[2].lines.find((l) => l.head === '8×50');
  assert.equal(eight.rich.chips, null, 'уровень уже в тексте — поле intensity не дублируется');
  // Куб Large рисует слово из модели (PrintChip) и не печатает своего «Main».
  const cubeSrc = readFileSync(new URL('./parts/print-set-cube.tsx', import.meta.url), 'utf8');
  assert.ok(cubeSrc.includes('cube.mainWord') && !/>\s*Main\s*</.test(cubeSrc), 'в кубе Large нет отдельного чипа Main');
});
