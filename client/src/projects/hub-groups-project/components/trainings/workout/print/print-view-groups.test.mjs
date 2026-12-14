// Двухуровневый переключатель видов: группировка, переход между семействами, ряд 2.
// Реестр `print-views.ts` тянет React и CSS — id читаем из текста, как в `print-views.test.mjs`.
import '../ts-resolve-hook.mjs';
import test from 'node:test';
import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
const { FAMILIES, VIEW_GROUPS, familyOf, familiesFor, layoutsFor, showLayoutRow, switchFamily } = await import('./print-view-groups.ts');

const ALL = ['large', 'numbers', 'numbers-two-sides', 'numbers-main-apart', 'blocks', 'blocks-main-apart', 'columns', 'columns-main-apart'];
const NO_MAIN = ['large', 'numbers', 'blocks', 'columns'];
const NO_TWO_SIDES = ALL.filter((id) => id !== 'numbers-two-sides');

function registryIds() {
  const text = readFileSync(new URL('./print-views.ts', import.meta.url), 'utf8');
  const body = text.slice(text.indexOf('export const PRINT_VIEWS'), text.indexOf('satisfies'));
  return [...body.matchAll(/^\s+'?([a-z-]+)'?:\s*[A-Z_]+,/gm)].map((m) => m[1]);
}

test('каждый вид реестра входит ровно в одно семейство (новый вид без группы роняет тест)', () => {
  const ids = registryIds();
  assert.deepEqual(ids, ALL);
  const familyIds = FAMILIES.map((f) => f.id);
  for (const id of ids) {
    assert.ok(VIEW_GROUPS[id], `${id}: нет в VIEW_GROUPS`);
    assert.ok(familyIds.includes(familyOf(id)), `${id}: семейство`);
    assert.equal(familyIds.filter((f) => layoutsFor(f, ids).some((l) => l.id === id)).length, 1, id);
  }
  assert.deepEqual(Object.keys(VIEW_GROUPS).sort(), [...ids].sort(), 'в таблице нет лишних id');
  assert.deepEqual(familiesFor(ids).map((f) => f.label), ['Large', 'Numbers', 'Blocks', 'Columns']);
});

test('layoutsFor: Numbers — три раскладки, Blocks / Columns — две, Large — одна', () => {
  assert.deepEqual(layoutsFor('numbers', ALL).map((l) => [l.id, l.label]), [['numbers', '1 page'], ['numbers-two-sides', 'Two sides'], ['numbers-main-apart', 'Main apart']]);
  assert.deepEqual(layoutsFor('blocks', ALL).map((l) => [l.id, l.label]), [['blocks', '1 page'], ['blocks-main-apart', 'Main apart']]);
  assert.deepEqual(layoutsFor('columns', ALL).map((l) => l.id), ['columns', 'columns-main-apart']);
  assert.deepEqual(layoutsFor('numbers', NO_TWO_SIDES).map((l) => l.id), ['numbers', 'numbers-main-apart'], 'недоступные не показываются');
});

test('ряд 2 скрыт: Large никогда; без главного — только 1 page', () => {
  assert.equal(showLayoutRow(layoutsFor('large', ALL)), false);
  for (const f of ['numbers', 'blocks', 'columns']) {
    assert.equal(showLayoutRow(layoutsFor(f, NO_MAIN)), false, f);
    assert.equal(showLayoutRow(layoutsFor(f, ALL)), true, f);
  }
});

test('switchFamily: раскладка сохраняется, если есть у нового семейства; иначе 1 page', () => {
  assert.equal(switchFamily('numbers-main-apart', 'blocks', ALL), 'blocks-main-apart');
  assert.equal(switchFamily('numbers-two-sides', 'blocks', ALL), 'blocks');
  assert.equal(switchFamily('columns-main-apart', 'numbers', ALL), 'numbers-main-apart');
  assert.equal(switchFamily('blocks-main-apart', 'large', ALL), 'large');
  assert.equal(switchFamily('large', 'columns', ALL), 'columns');
  assert.equal(switchFamily('numbers-main-apart', 'blocks', NO_MAIN), 'blocks', 'раскладка недоступна → 1 page');
  assert.equal(switchFamily('gone', 'columns', ALL), 'columns', 'неизвестный текущий → 1 page');
  assert.equal(switchFamily('numbers', 'blocks', ['large']), null);
});

test('восстановление: columns-main-apart → семейство Columns и раскладка Main apart', () => {
  assert.equal(familyOf('columns-main-apart'), 'columns');
  const row2 = layoutsFor('columns', ALL);
  assert.equal(row2.find((l) => l.id === 'columns-main-apart').label, 'Main apart');
  assert.equal(familyOf('rows'), null);
});
