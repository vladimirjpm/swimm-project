// Юнит-тесты вида numbers-main-apart (хендофф 30.11, §6): доступность, заглушки страницы 1, страница 2,
// полоса возврата, подпись внизу. Запуск: `npm --prefix client test`.

import '../../ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
const { numbersPages, mainApartAvailable, mainStub, mainApartFrontItems, mainApartBackNextNo } = await import('./numbers-pages.ts');
const { toSheetModel } = await import('../print-sheet-model.ts');

const INT = 37;
const source = (workout, levelId = null) => ({ workout, levelId, level: { rank: 2, name: 'Intermediate' }, groupName: 'G' });
/** Сет: `lines` — строки [reps, distance, send_off уровня INT | null]; повтор и название — по желанию. */
const set = (title, main = false, { repeat = 1, lines = [[1, 100, null]], level_ids = null } = {}) => ({
  title, repeat, level_ids, ...(main ? { main: true } : {}),
  lines: lines.map(([reps, distance, t]) => ({
    reps, distance, text: 'free', intensity: null, per_level: t == null ? null : { [INT]: { reps: null, send_off: t } },
  })),
});
const model = (sets, levelId = null) => toSheetModel(source({ sets }, levelId));
const pages = (sets, levelId = null) => numbersPages(model(sets, levelId), 'numbers-main-apart');
/** Страница 1 короткой записью: 'c1' — куб №1, 's2+3' — заглушка с номерами 2 и 3. */
const brief = (items) => items.map((i) => (i.kind === 'cube' ? `c${i.cube.no}` : `s${i.nos.join('+')}`));

test('available: нет главного → false; все сеты главные → false; есть главный и обычный → true', () => {
  assert.equal(mainApartAvailable(model([set('a'), set('b')]).cubes), false);
  assert.equal(mainApartAvailable(model([set('a', true), set('b', true)]).cubes), false);
  assert.equal(mainApartAvailable(model([set('a'), set('b', true)]).cubes), true);
  assert.equal(mainApartAvailable(model([set('a', true), set('b')]).cubes), true, 'главный первым — тоже годится (в отличие от Two sides)');
  assert.equal(mainApartAvailable(model([]).cubes), false);
});

test('available: уровень, который не плывёт ни один главный сет, → false', () => {
  const sets = [set('a'), set('m', true, { level_ids: [1] }), set('c')];
  assert.equal(mainApartAvailable(model(sets, INT).cubes), false);
  assert.equal(pages(sets, INT), null);
  assert.equal(mainApartAvailable(model(sets, 1).cubes), true);
});

test('страница 1: [обычный, главный, главный, обычный, обычный] → куб, заглушка {2,3}, куб, куб', () => {
  const [p1] = pages([set('a'), set('m', true), set('n', true), set('b'), set('c')]);
  assert.deepEqual(brief(p1.items), ['c1', 's2+3', 'c4', 'c5']);
  assert.deepEqual(p1.cubes.map((c) => c.no), [1, 4, 5], 'настоящие кубы — без заглушки');
  assert.equal(p1.pageMark, '1 / 2');
  assert.equal(p1.nextMainNo, null, 'полосы Next внизу страницы 1 нет');
  assert.equal(p1.backNextNo, null);
});

test('страница 1: главные не подряд — у каждой группы своя заглушка на своём месте', () => {
  assert.deepEqual(brief(pages([set('m1', true), set('b'), set('m2', true)])[0].items), ['s1', 'c2', 's3']);
});

test('страница 1: [обычный, главный] → куб, заглушка {2}', () => {
  assert.deepEqual(brief(pages([set('a'), set('m', true)])[0].items), ['c1', 's2']);
});

test('метры заглушки: сумма сетов группы с повторами (850 + 850 → 1700; один сет ×2 по 550 → 1100)', () => {
  const run = model([
    set('m', true, { lines: [[1, 450, null], [4, 100, null]] }),
    set('n', true, { lines: [[1, 850, null]] }),
  ]).cubes;
  assert.deepEqual(run.map((c) => c.meters), [850, 850]);
  const stub = mainStub(run);
  assert.equal(stub.meters, 1700);
  assert.equal(stub.metersLabel, '1700 m');
  const twice = mainStub(model([set('m', true, { repeat: 2, lines: [[1, 550, null]] })]).cubes);
  assert.equal(twice.meters, 1100);
  assert.equal(twice.metersLabel, '1100 m');
  assert.equal(mainStub(model([set('m', true, { lines: [[1, null, null]] })]).cubes).metersLabel, null, 'метров нет — подписи нет');
});

test('слово заглушки: «מרכזי · …» у первого сета группы → «מרכזי»; без названия → «Main»', () => {
  assert.equal(mainStub(model([set('מרכזי · סט שני עם זומרס', true), set('Main set', true)]).cubes).word, 'מרכזי');
  assert.equal(mainStub(model([set(null, true), set('מרכזי', true)]).cubes).word, 'Main', 'берётся первый сет группы');
  assert.equal(mainStub(model([set('Warm', true)]).cubes).word, 'Main', 'названия без слова главного — рамка Main');
});

test('страница 2: только главные сеты, в исходном порядке, с исходными номерами', () => {
  const [, p2] = pages([set('a'), set('m', true), set('b'), set('n', true), set('c')]);
  assert.deepEqual(p2.cubes.map((c) => c.no), [2, 4]);
  assert.deepEqual(brief(p2.items), ['c2', 'c4']);
  assert.equal(p2.pageMark, '2 / 2');
  assert.equal(p2.note, null);
});

test('заметка тренера — только на странице 1', () => {
  const m = toSheetModel(source({ note: 'Fins', sets: [set('a'), set('m', true)] }));
  assert.deepEqual(numbersPages(m, 'numbers-main-apart').map((p) => p.note), ['Fins', null]);
});

test('полоса возврата: после последнего главного есть обычный № 4 → Next 4; главный последний → полосы нет', () => {
  assert.equal(pages([set('a'), set('m', true), set('n', true), set('b'), set('c')])[1].backNextNo, 4);
  assert.equal(pages([set('a'), set('m', true), set('n', true), set('b')])[1].backNextNo, 4);
  assert.equal(pages([set('a'), set('m', true)])[1].backNextNo, null);
});

test('полоса возврата: между двумя группами главных есть обычный, а после последней нет → полосы нет', () => {
  const sets = [set('m1', true), set('b'), set('m2', true)];
  assert.equal(mainApartBackNextNo(model(sets).cubes), null);
  assert.equal(pages(sets)[1].backNextNo, null);
  // а если после последней группы есть сет — берётся он, а не тот, что между группами
  assert.equal(mainApartBackNextNo(model([...sets, set('c')]).cubes), 4);
});

test('полоса возврата: номер тренерский, сет, которого уровень не плывёт, номера не сдвигает', () => {
  const sets = [set('a'), set('m', true), set('skipped', false, { level_ids: [1] }), set('b')];
  assert.equal(pages(sets, INT)[1].backNextNo, 4);
});

test('подпись внизу: каждая страница по своим кубам — времена главных не попадают на страницу 1', () => {
  const m = model([set('a', false, { lines: [[1, 50, 'rest :20']] }), set('m', true, { lines: [[1, 50, '2:10']] })], INT);
  const [p1, p2] = numbersPages(m, 'numbers-main-apart');
  assert.deepEqual(p1.legend.map((l) => l.sign), ['R'], 'заглушка времён не содержит');
  assert.deepEqual(p2.legend.map((l) => l.sign), ['@']);
  assert.equal(mainApartFrontItems(m.cubes).filter((i) => i.kind === 'stub').length, 1);
});

test('образец 29.11: 5 сетов, главные ②③ → заглушка {2,3}, страница 2 — ② ③, Next 4', () => {
  const m = model([
    set('a'), set(null, true, { lines: [[4, 50, null], [3, 100, null]] }), set(null, true), set('b'), set('c', false, { repeat: 2 }),
  ]);
  const [p1, p2] = numbersPages(m, 'numbers-main-apart');
  assert.deepEqual(brief(p1.items), ['c1', 's2+3', 'c4', 'c5']);
  assert.deepEqual(p2.cubes.map((c) => c.no), [2, 3]);
  assert.equal(p2.backNextNo, 4);
});

test('numbers и two-sides: items = кубы листа, полосы возврата нет (поведение прежнее)', () => {
  const m = model([set('a'), set('m', true), set('b')]);
  for (const kind of ['numbers', 'numbers-two-sides']) {
    for (const p of numbersPages(m, kind)) {
      assert.deepEqual(p.items.map((i) => i.cube.no), p.cubes.map((c) => c.no));
      assert.equal(p.backNextNo, null);
    }
  }
});
