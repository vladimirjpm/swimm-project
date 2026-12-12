// Юнит-тест клика по чипу фильтра «следующее по кругу». Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { nextInCycle, cycleClick } from './cycle-value.ts';

test('идёт по кругу и возвращается к началу', () => {
  const values = ['all', 'top', 'podium'];
  assert.equal(nextInCycle(values, 'all'), 'top');
  assert.equal(nextInCycle(values, 'top'), 'podium');
  assert.equal(nextInCycle(values, 'podium'), 'all');
});

test('два значения — переключатель туда-обратно (бассейн 25m ↔ 50m)', () => {
  assert.equal(nextInCycle(['25m', '50m'], '25m'), '50m');
  assert.equal(nextInCycle(['25m', '50m'], '50m'), '25m');
});

test('значения нет в списке — клик приводит к первому, а не оставляет мусор', () => {
  assert.equal(nextInCycle(['25m', '50m'], 'all'), '25m');
});

test('своё сравнение: одно значение, записанное по-разному', () => {
  const same = (a, b) => parseInt(a, 10) === parseInt(b, 10);
  assert.equal(nextInCycle(['25m', '50m'], '25', same), '50m');
});

test('cycleClick зовёт onPick со следующим значением', () => {
  let picked = null;
  cycleClick(['25m', '50m'], '25m', (v) => { picked = v; })();
  assert.equal(picked, '50m');
});

test('cycleClick: переключать нечего — клика нет', () => {
  assert.equal(cycleClick(['25m'], '25m', () => {}), undefined);
  assert.equal(cycleClick([], 'x', () => {}), undefined);
});
