// Виды Blocks / Columns (хендофф 14.12, §1, §9): ориентация, duplex и его край, доступность двустраничных,
// запомненный вид, порядок в реестре. Реестр `print-views.ts` тянет React и CSS, node его не загрузит —
// порядок читаем из текста, паспорта видов — из `views/blocks-columns-meta.ts`. Запуск: `npm --prefix client test`.

import '../ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
const { BLOCKS_META, BLOCKS_MAIN_APART_META, COLUMNS_META, COLUMNS_MAIN_APART_META } = await import('./views/blocks-columns-meta.ts');
const { availableViews, pickView } = await import('./print-view-pick.ts');

const Sheet = () => null;
const view = (id, extra = {}) => ({ id, label: id, orientation: 'portrait', Sheet, ...extra });
const VIEWS = {
  large: view('large'),
  numbers: view('numbers'),
  blocks: { ...BLOCKS_META, Sheet },
  'blocks-main-apart': { ...BLOCKS_MAIN_APART_META, Sheet },
  columns: { ...COLUMNS_META, Sheet },
  'columns-main-apart': { ...COLUMNS_MAIN_APART_META, Sheet },
};

const INT = 37;
const set = (main) => ({
  title: 't', repeat: 1, level_ids: null, ...(main ? { main: true } : {}),
  lines: [{ reps: 1, distance: 100, text: 'free', intensity: null, per_level: { [INT]: { reps: null, send_off: null } } }],
});
const source = (...mains) => ({
  workout: { sets: mains.map(set) }, levelId: INT, level: { rank: 2, name: 'Intermediate' }, groupName: 'G',
});
const NO_MAIN = source(false, false);
const ALL_MAIN = source(true, true);
const MIXED = source(false, true);

test('реестр: порядок Large · Numbers · Two sides · Main apart · Blocks · Blocks apart · Columns · Columns apart', () => {
  const text = readFileSync(new URL('./print-views.ts', import.meta.url), 'utf8');
  const body = text.slice(text.indexOf('export const PRINT_VIEWS'), text.indexOf('satisfies'));
  const keys = [...body.matchAll(/^\s+'?([a-z-]+)'?:\s*[A-Z_]+,/gm)].map((m) => m[1]);
  assert.deepEqual(keys, ['large', 'numbers', 'numbers-two-sides', 'numbers-main-apart', 'blocks', 'blocks-main-apart', 'columns', 'columns-main-apart']);
  assert.match(text, /DEFAULT_PRINT_VIEW: WorkoutPrintViewId = 'large'/);
});

test('новые виды: ориентация, duplex и край переворота по хендоффу', () => {
  const pick = (v) => [v.id, v.label, v.orientation, !!v.duplex, v.duplexEdge ?? null];
  assert.deepEqual(pick(BLOCKS_META), ['blocks', 'Blocks', 'portrait', false, null]);
  assert.deepEqual(pick(BLOCKS_MAIN_APART_META), ['blocks-main-apart', 'Blocks apart', 'portrait', true, 'long']);
  assert.deepEqual(pick(COLUMNS_META), ['columns', 'Columns', 'landscape', false, null]);
  assert.deepEqual(pick(COLUMNS_MAIN_APART_META), ['columns-main-apart', 'Columns apart', 'landscape', true, 'short']);
});

test('blocks и columns доступны всегда', () => {
  for (const s of [NO_MAIN, ALL_MAIN, MIXED]) {
    for (const id of ['blocks', 'columns']) assert.equal(VIEWS[id].available?.(s) ?? true, true, id);
  }
});

test('available у blocks-main-apart и columns-main-apart: нет главного → false; все главные → false; главный и обычный → true', () => {
  for (const id of ['blocks-main-apart', 'columns-main-apart']) {
    const { available } = VIEWS[id];
    assert.equal(available(NO_MAIN), false, id);
    assert.equal(available(ALL_MAIN), false, id);
    assert.equal(available(MIXED), true, id);
    assert.equal(available(source(true, false)), true, `${id}: главный первым`);
    assert.equal(available({ workout: { sets: [] }, levelId: null, level: null, groupName: 'G' }), false, `${id}: пустая`);
  }
});

test('запомненный вид: новый id доступен → открывается; недоступен → large', () => {
  const pickFor = (s, wanted) => pickView(availableViews(VIEWS, s), wanted, 'large').id;
  for (const id of ['blocks', 'blocks-main-apart', 'columns', 'columns-main-apart']) assert.equal(pickFor(MIXED, id), id);
  assert.equal(pickFor(NO_MAIN, 'blocks'), 'blocks');
  assert.equal(pickFor(NO_MAIN, 'columns'), 'columns');
  assert.equal(pickFor(NO_MAIN, 'blocks-main-apart'), 'large');
  assert.equal(pickFor(ALL_MAIN, 'columns-main-apart'), 'large');
});
