// Курс соревнования: открытая вода и неизвестный курс — «не бассейн». Запуск: `npm --prefix client test`.
//
// Почему это и есть тест «1500 м в море → уровня нет, рекорда нет»: дистанция 1500 в
// бассейновых справочниках ЕСТЬ, поэтому защита не может стоять на «ключ не совпал». Она стоит
// на типе: `getNormativeLevelInfo` принимает только `PoolType`, а единственный вход для заплывов
// соревнований (`getCourseLevelInfo`) и поиск рекордов (`findRecordSteps`) выходят раньше,
// когда `isPool(resolveCourse(...))` ложно. Здесь проверяется именно это условие.

import test from 'node:test';
import assert from 'node:assert/strict';
import { resolveCourse, isPool, isOpenWater, poolLabel, courseShortLabel, resolveTrainingPool } from './course.ts';

test('бассейн узнаётся во всех написаниях', () => {
  for (const v of ['25', '25m', '25M', ' 25m ', '25m_pool']) assert.equal(resolveCourse(v), '25m_pool');
  for (const v of ['50', '50m', '50m_pool']) assert.equal(resolveCourse(v), '50m_pool');
});

test('открытая вода — не бассейн: ни уровня, ни рекорда', () => {
  assert.equal(resolveCourse('openwater'), 'not_pool');
  assert.equal(isPool(resolveCourse('openwater')), false);
  assert.equal(isOpenWater('openwater'), true);
  assert.equal(isOpenWater('OpenWater '), true);
});

test('пустое и мусор больше НЕ становятся 50-метровым бассейном', () => {
  for (const v of ['', null, undefined, 'openm', 'pool', '33m', 'x25']) {
    assert.equal(resolveCourse(v), 'not_pool', String(v));
    assert.equal(isPool(resolveCourse(v)), false);
  }
});

test('подпись курса: одна точка вывода, без «openwater pool»', () => {
  assert.equal(poolLabel('openwater'), 'Open water');
  assert.equal(poolLabel('25m'), '25m pool');
  assert.equal(poolLabel('50'), '50m pool');
  assert.equal(poolLabel(''), '');
  assert.equal(poolLabel(null), '');
});

test('короткая подпись: токен бассейна как есть, сырой openwater наружу не выходит', () => {
  assert.equal(courseShortLabel('openwater'), 'Open water');
  assert.equal(courseShortLabel(' OpenWater '), 'Open water');
  assert.equal(courseShortLabel('25m'), '25m');
  assert.equal(courseShortLabel('50m'), '50m');
  assert.equal(courseShortLabel(null), '');
});

test('тренировки сохраняют старое правило: пустое — 50 м, «…25…» — 25 м', () => {
  assert.equal(resolveTrainingPool(''), '50m_pool');
  assert.equal(resolveTrainingPool('25 m'), '25m_pool');
  assert.equal(resolveTrainingPool('50m'), '50m_pool');
});
