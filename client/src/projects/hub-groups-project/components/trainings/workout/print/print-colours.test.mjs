// Стиль печати: цвет пишется только в блоке параметров `--wp-*` (хендофф 14.12 §3, §9).
// Вне блока — ни `#hex`, ни `rgb(` / `hsl(`, ни чёрных заливок. Запуск: `npm --prefix client test`.

import test from 'node:test';
import assert from 'node:assert/strict';
import { readdirSync, readFileSync } from 'node:fs';
import { fileURLToPath } from 'node:url';
import { join, relative } from 'node:path';

const ROOT = fileURLToPath(new URL('.', import.meta.url));

function cssFiles(dir) {
  return readdirSync(dir, { withFileTypes: true }).flatMap((e) =>
    e.isDirectory() ? cssFiles(join(dir, e.name)) : e.name.endsWith('.css') ? [join(dir, e.name)] : []);
}

/** Простые правила `селектор { … }` без комментариев (вложенный @media даёт внутренние правила). */
function rules(css) {
  const out = [];
  for (const m of css.replace(/\/\*[\s\S]*?\*\//g, '').matchAll(/([^{}]+)\{([^{}]*)\}/g)) {
    const selector = m[1].trim().replace(/\s+/g, ' ');
    for (const d of m[2].split(';')) {
      const i = d.indexOf(':');
      if (i > 0) out.push({ selector, prop: d.slice(0, i).trim().toLowerCase(), value: d.slice(i + 1).trim().replace(/\s+/g, ' ') });
    }
  }
  return out;
}

const FILES = cssFiles(ROOT).map((p) => ({ file: relative(ROOT, p).replaceAll('\\', '/'), decls: rules(readFileSync(p, 'utf8')) }));

/** Блок параметров — правило, в котором объявлено `--wp-fill`; он один и лежит в `workout-print.css`. */
const isParam = (d) => d.prop.startsWith('--wp-');

/**
 * Исключения — узкие и поимённые: файл + селектор + свойство + значение. Каждое обязано сработать
 * (иначе тест падает: устаревшее исключение нельзя оставлять).
 */
const EXEMPT = [
  // Фон страницы/body в режиме печати: правило вне `.wprint-sheet`, переменные `--wp-*` сюда не доходят.
  { file: 'workout-print.css', selector: 'html.wprint-on, html.wprint-on body', prop: 'background', value: '#fff !important' },
  // Предупреждение «не влезло» — только предпросмотр (`.wprint-noprint`, в печать не идёт); красный — не цвет листа.
  { file: 'views/numbers-sheet.css', selector: '.wprn-warn', prop: 'background', value: '#b00020' },
  { file: 'views/large-view.css', selector: '.wpl-warn', prop: 'background', value: '#b00020' },
];
const exemptKey = (file, d) => `${file}|${d.selector}|${d.prop}|${d.value}`;
const EXEMPT_KEYS = new Map(EXEMPT.map((e) => [exemptKey(e.file, e), 0]));

const LITERAL = /#[0-9a-f]{3,8}\b|\brgba?\(|\bhsla?\(|\b(?:black|white)\b/i;
const BLACK_FILL = /^(?:#000(?:000)?\b|black\b|currentColor\b|var\(--wp-(?:ink|v\d?)\))/i;

test('блок параметров один, в workout-print.css, со всеми переменными', () => {
  const params = FILES.flatMap((f) => f.decls.filter(isParam).map((d) => ({ ...d, file: f.file })));
  assert.deepEqual([...new Set(params.map((d) => d.file))], ['workout-print.css']);
  assert.deepEqual([...new Set(params.map((d) => d.selector))], ['.wprint-sheet']);
  const names = params.map((d) => d.prop).sort();
  assert.deepEqual(names, ['--wp-fill', '--wp-ink', '--wp-paper', '--wp-v', '--wp-v1', '--wp-v2', '--wp-v3', '--wp-v4', '--wp-v5']);
  assert.equal(params.find((d) => d.prop === '--wp-fill').value, '#d6d6d6');
  for (const n of ['--wp-v', '--wp-v1', '--wp-v2', '--wp-v3', '--wp-v4', '--wp-v5', '--wp-ink']) {
    assert.equal(params.find((d) => d.prop === n).value, '#000', `${n} по умолчанию чёрный`);
  }
});

test('вне блока параметров нет литералов цвета (#hex, rgb(, hsl(, black, white)', () => {
  const bad = [];
  for (const { file, decls } of FILES) {
    for (const d of decls) {
      if (isParam(d) || !LITERAL.test(d.value)) continue;
      const key = exemptKey(file, d);
      if (EXEMPT_KEYS.has(key)) EXEMPT_KEYS.set(key, EXEMPT_KEYS.get(key) + 1);
      else bad.push(`${file}: ${d.selector} { ${d.prop}: ${d.value} }`);
    }
  }
  assert.deepEqual(bad, []);
  for (const [key, n] of EXEMPT_KEYS) assert.equal(n, 1, `исключение не сработало ровно один раз: ${key}`);
});

test('чёрных заливок нет: ни background: #000, ни background: var(--wp-ink)', () => {
  const bad = [];
  for (const { file, decls } of FILES) {
    for (const d of decls) {
      if (d.prop !== 'background' && d.prop !== 'background-color') continue;
      if (BLACK_FILL.test(d.value)) bad.push(`${file}: ${d.selector} { ${d.prop}: ${d.value} }`);
    }
  }
  assert.deepEqual(bad, []);
});

/** Разметка печати (`*.tsx`): цвет в SVG и inline-стилях — тоже только `currentColor` / `var(--wp-…)` (§3). */
function tsxFiles(dir) {
  return readdirSync(dir, { withFileTypes: true }).flatMap((e) =>
    e.isDirectory() ? tsxFiles(join(dir, e.name)) : e.name.endsWith('.tsx') ? [join(dir, e.name)] : []);
}
const TSX_COLOUR = /(?:\b(?:fill|stroke|color|background|backgroundColor|borderColor)\s*[=:]\s*\{?\s*['"`])(#[0-9a-f]{3,8}\b|rgba?\(|hsla?\(|black\b|white\b)/gi;

test('в разметке печати (tsx) нет литералов цвета в fill / stroke / style', () => {
  const bad = [];
  for (const p of tsxFiles(ROOT)) {
    const src = readFileSync(p, 'utf8').replace(/\/\*[\s\S]*?\*\/|\/\/.*$/gm, '');
    for (const m of src.matchAll(TSX_COLOUR)) bad.push(`${relative(ROOT, p).replaceAll('\\', '/')}: ${m[0]}`);
  }
  assert.deepEqual(bad, []);
});
