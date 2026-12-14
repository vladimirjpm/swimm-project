// Замер копии листа вида `columns` (хендофф 14.12 §8; эталон — `fitsColumns` в `fit-reference.js` хендоффа)
// без React: подгонка шрифта тем же `searchFontSize`, что у `large` и `numbers`. React-часть —
// `views/columns-sheets.tsx`; тесты на поддельных элементах — `columns-fit-measure.test.mjs`.
//
// Проверка другая, чем у `numbers`: колонки растянуты на всю высоту тела, и «сумма высот» ничего не
// говорит. Лист влез, если одновременно:
//   1. ряд колонок не шире тела;
//   2. ни одна шапка колонки, строка «дистанция + время», дистанция или текст не шире своей колонки;
//   3. в КАЖДОЙ колонке шапка + все пункты (с отступами) не выше колонки. Размер решает самая тесная.
// У последней строки допускается выступ `max(3px, .12f)` — выносные элементы глифов.
//
// Разметка копии сообщает замеру (кроме FIT_AREA / FIT_BOX / FIT_X из `sheet-fit-measure.ts`):
//   COL_BODY_ATTR — ряд колонок (тело листа);
//   COL_ATTR      — колонка; её дети — шапка (меряется целиком) и растянутая часть;
//   COL_FILL_ATTR — растянутая часть колонки (пункты; у заглушки двустраничного вида — сама заглушка):
//                   меряется по содержимому — поля + дети + промежутки между ними.
// FIT_X — у шапки колонки, строки «дистанция + время», дистанции и текста.

import { searchFontSize, type FitResult } from './print-fit';
import { FIT_AREA_ATTR, FIT_BOX_ATTR, FIT_X_ATTR } from './sheet-fit-measure';

export const COL_BODY_ATTR = 'data-wprint-cols';
export const COL_ATTR = 'data-wprint-col';
export const COL_FILL_ATTR = 'data-wprint-col-fill';

/** Выступ последней строки за низ колонки, px, при шрифте `f`: `max(3px, .12f)` (§8). */
export const overhang = (f: number): number => Math.max(3, 0.12 * f);

/** Поля и промежуток растянутой части колонки, px (подмножество `getComputedStyle`, чтобы тесты обходились без DOM). */
export interface FillBox {
  paddingTop: number;
  paddingBottom: number;
  rowGap: number;
}
export type FillBoxOf = (el: HTMLElement) => FillBox;

const num = (v: string) => parseFloat(v) || 0;
const cssFillBox: FillBoxOf = (el) => {
  const cs = getComputedStyle(el);
  return { paddingTop: num(cs.paddingTop), paddingBottom: num(cs.paddingBottom), rowGap: num(cs.rowGap) };
};

/** Вылезло по ширине: содержимое шире самого блока (`fit-reference.js`: `scrollWidth > clientWidth + .5`). */
const clipped = (el: Pick<HTMLElement, 'scrollWidth' | 'clientWidth'>) => el.scrollWidth > el.clientWidth + 0.5;

/**
 * Сколько высоты нужно колонке: шапка (и всё, что не растянуто) — целиком; растянутая часть — по
 * содержимому: поля + высоты детей + промежутки между ними. Растяжку `space-around` не считаем.
 */
export function columnNeed(col: HTMLElement, fillBox: FillBoxOf = cssFillBox): number {
  let need = 0;
  for (const part of Array.from(col.children) as HTMLElement[]) {
    if (!part.hasAttribute(COL_FILL_ATTR)) {
      need += part.getBoundingClientRect().height;
      continue;
    }
    const items = Array.from(part.children) as HTMLElement[];
    const box = fillBox(part);
    need += box.paddingTop + box.paddingBottom + box.rowGap * Math.max(0, items.length - 1);
    for (const item of items) need += item.getBoundingClientRect().height;
  }
  return need;
}

/**
 * Влезает ли лист при шрифте `f`, который уже стоит на блоке содержимого (§8, три условия). Нет
 * ряда колонок — false. Чистая проверка по готовой раскладке: шрифт ставит `fitColumnsSheet`.
 */
export function columnsFitNow(
  sheet: Pick<HTMLElement, 'querySelector' | 'querySelectorAll'>,
  f: number,
  fillBox: FillBoxOf = cssFillBox,
): boolean {
  const body = sheet.querySelector<HTMLElement>(`[${COL_BODY_ATTR}]`);
  if (!body) return false;
  // 1–2: ряд не шире тела; шапка, строка, дистанция, текст — не шире своей колонки.
  if (clipped(body)) return false;
  if (Array.from(body.querySelectorAll<HTMLElement>(`[${FIT_X_ATTR}]`)).some(clipped)) return false;
  // 3: каждая колонка держит своё содержимое.
  const slack = overhang(f);
  return Array.from(body.querySelectorAll<HTMLElement>(`[${COL_ATTR}]`)).every(
    (col) => columnNeed(col, fillBox) <= col.clientHeight + 0.5 && col.scrollHeight <= col.clientHeight + slack,
  );
}

/**
 * Подгонка одной копии листа `columns`: наибольший шрифт из 8…72 pt, при котором `columnsFitNow`.
 * Блок содержимого — во всю высоту рабочей области (в копии тоже растянут, как на листе). Нет разметки — null.
 */
export function fitColumnsSheet(
  sheet: Pick<HTMLElement, 'querySelector' | 'querySelectorAll'>,
  fillBox: FillBoxOf = cssFillBox,
): FitResult | null {
  const area = sheet.querySelector<HTMLElement>(`[${FIT_AREA_ATTR}]`);
  const box = sheet.querySelector<HTMLElement>(`[${FIT_BOX_ATTR}]`);
  if (!area || !box || !sheet.querySelector(`[${COL_BODY_ATTR}]`)) return null;
  const fits = (f: number) => {
    box.style.fontSize = `${f}px`;
    return columnsFitNow(sheet, f, fillBox);
  };
  return searchFontSize(fits);
}
