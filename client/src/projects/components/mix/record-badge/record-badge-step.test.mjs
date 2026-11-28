// Юнит-тест ступени в надписи бейджа рекорда. Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { recordBadgeStep } from './record-badge-step.ts';

test('возрастной: ступень из голого числа и из «категория ключ»', () => {
  assert.equal(recordBadgeStep('age', '15'), '15');
  assert.equal(recordBadgeStep('age', 'age 14'), '14');
  assert.equal(recordBadgeStep('age', ' 9 '), '9');
});

test('мастерс: полоса диапазоном', () => {
  assert.equal(recordBadgeStep('masters', '45-49'), '45-49');
  assert.equal(recordBadgeStep('masters', 'masters 25-29'), '25-29');
});

test('без ступени или ступень словом — надпись без числа', () => {
  assert.equal(recordBadgeStep('age', null), null);
  assert.equal(recordBadgeStep('age', undefined), null);
  assert.equal(recordBadgeStep('age', 'age adults'), null);
});

test('национальный и мировой — ступени не показываем', () => {
  assert.equal(recordBadgeStep('national', '15'), null);
  assert.equal(recordBadgeStep('world', 'open'), null);
});
