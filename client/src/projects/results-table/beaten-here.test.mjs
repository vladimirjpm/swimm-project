// Юнит-тест строки «Beaten here» в карточке рекордов. Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { beatenHere } from './beaten-here.ts';

const record = {
  kind: 'Age 13 record', style_name: 'individual_medley', distance: '100', gender: 'male',
  time: '01:00.01', suspect_reason: null, holder_name: 'A B', result_id: 1,
};
const cell = {
  gender: 'male', styleName: 'individual_medley', styleLen: '100', age: '13', currentTime: '01:01.29',
};
const rounds = new Map([[1, 'prelim']]);

test('рекорд побит утром — время, имя и раунд', () => {
  assert.deepEqual(beatenHere([record], cell, rounds), { time: '01:00.01', holder: 'A B', round: 'prelim' });
});

test('строка заплыва не загружена — без раунда', () => {
  assert.equal(beatenHere([record], cell, new Map()).round, null);
});

test('чужая ступень, пол, стиль и дистанция не подходят', () => {
  for (const other of [{ age: '14' }, { gender: 'female' }, { styleName: 'freestyle' }, { styleLen: '200' }]) {
    assert.equal(beatenHere([record], { ...cell, ...other }, rounds), null);
  }
});

test('справочник уже обновлён — строки нет', () => {
  assert.equal(beatenHere([record], { ...cell, currentTime: '1:00.01' }, rounds), null);
  assert.equal(beatenHere([record], { ...cell, currentTime: '58.86' }, rounds), null);
});

test('строка под вопросом рекордом не считается', () => {
  assert.equal(beatenHere([{ ...record, suspect_reason: 'x' }], cell, rounds), null);
});
