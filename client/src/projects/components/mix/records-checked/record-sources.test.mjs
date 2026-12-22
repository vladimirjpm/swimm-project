// Юнит-тест источников подписи рекордов. Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { recordSources } from './record-sources.ts';

const country = (regionCode, category) => ({ regionType: 'country', regionCode, category });

test('юношеские России — страница её федерации, взрослые — прогон по странам', () => {
  assert.deepEqual(recordSources([country('RUS', 'junior')]), ['rus-junior']);
  assert.deepEqual(recordSources([country('RUS', 'junior'), country('RUS', 'open')]), ['worldrecords-countries', 'rus-junior']);
});

test('юношеские других стран и мировые юниорские русского источника не касаются', () => {
  assert.deepEqual(recordSources([country('GER', 'junior')]), ['worldrecords-countries']);
  assert.deepEqual(recordSources([{ regionType: 'world', regionCode: '', category: 'junior' }]), ['wa-junior']);
});

test('Израиль — как прежде; без региона строка считается израильской', () => {
  assert.deepEqual(recordSources([country('ISR', 'open')]), ['worldrecords', 'isrorg-age']);
  assert.deepEqual(recordSources([{ category: 'age', worldKind: 'junior' }]), ['wa-junior', 'isrorg-age']);
  assert.deepEqual(recordSources([{ category: 'masters', worldKind: 'masters' }]), ['wa-masters', 'isrorg-masters']);
});
