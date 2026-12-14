// Замер копии листа вида `blocks` (хендофф 14.12, §5, §8) без React: правило «текст под блок» и подгонка
// шрифта тем же `searchFontSize`, что у остальных видов. React-часть — `views/blocks-sheets.tsx`; тесты на
// поддельных элементах — `blocks-fit-measure.test.mjs`.
//
// Разметка листа `Blocks` — те же атрибуты, что у листа кубов (`numbers-fit-measure.ts`): NUM_LINE / NUM_DIST /
// NUM_TEXT / NUM_BELOW / NUM_SET, плюс FIT_AREA / FIT_BOX / FIT_X (`sheet-fit-measure.ts`). Правило «текст
// под блок» — общее `applyBelowRule`, второй копии нет. Своё здесь — только проверка высоты (§8): копия
// листа та же, что видимый лист (тело растянуто), поэтому «влезло» = сумма высот сетов ≤ высоты тела.
//   BLOCKS_BODY_ATTR — тело листа (одна сетка «блок | текст | время» на весь лист).

import { searchFontSize } from './print-fit';
import { applyBelowRule, NUM_LINE_ATTR, NUM_SET_ATTR, type LineHeightOf, type NumbersFit } from './numbers-fit-measure';
import { FIT_AREA_ATTR, FIT_BOX_ATTR, FIT_X_ATTR } from './sheet-fit-measure';

export const BLOCKS_BODY_ATTR = 'data-wprint-body';

/**
 * Допуск на выступ последней строки, px (§8): `max(3px, .12f)` — нижние выносные элементы глифов Rubik на
 * волос выходят за строку, и без допуска подгонка зря срезает полпункта.
 */
export function blocksSlack(f: number): number {
  return Math.max(3, 0.12 * f);
}

/** Высоты тела листа при пробном шрифте, px. */
export interface BlocksHeights {
  /** Сумма высот всех сетов (рамки `getBoundingClientRect`, дробные). */
  sets: number;
  /** Высота тела (`clientHeight`). */
  body: number;
  /** Полная высота содержимого тела (`scrollHeight`). */
  bodyScroll: number;
}

/**
 * Влезло ли по высоте (§8, `fitsBlocks` в `fit-reference.js` хендоффа): сумма высот сетов не больше высоты
 * тела (полпикселя — округление), а то, что всё-таки торчит за тело, — не больше допуска `blocksSlack(f)`.
 */
export function blocksHeightFits(h: BlocksHeights, f: number): boolean {
  return h.sets <= h.body + 0.5 && h.bodyScroll <= h.body + blocksSlack(f);
}

type Measurable = Pick<HTMLElement, 'getBoundingClientRect' | 'scrollWidth' | 'clientWidth' | 'scrollHeight' | 'clientHeight'>;

/**
 * Подгонка одной копии листа `Blocks`: на каждом пробном `f` — заново правило «текст под блок», потом
 * «влезло» — ничего не вылезло по ширине (тело, тексты и подписи сетов, рамки сетов за рабочую область)
 * и `blocksHeightFits`. Итог — размер и строки «под» при нём. Нет разметки — null.
 */
export function fitBlocksSheet(
  sheet: Pick<HTMLElement, 'querySelector' | 'querySelectorAll'>,
  lineHeight?: LineHeightOf,
): NumbersFit | null {
  const area = sheet.querySelector<HTMLElement>(`[${FIT_AREA_ATTR}]`);
  const box = sheet.querySelector<HTMLElement>(`[${FIT_BOX_ATTR}]`);
  const body = sheet.querySelector<HTMLElement>(`[${BLOCKS_BODY_ATTR}]`) as (HTMLElement & Measurable) | null;
  if (!area || !box || !body) return null;
  const lines = Array.from(sheet.querySelectorAll<HTMLElement>(`[${NUM_LINE_ATTR}]`));
  const xs = Array.from(sheet.querySelectorAll<HTMLElement>(`[${FIT_X_ATTR}]`));
  const sets = Array.from(sheet.querySelectorAll<HTMLElement>(`[${NUM_SET_ATTR}]`));
  let below: string[] = [];
  const fits = (f: number) => {
    box.style.fontSize = `${f}px`;
    below = applyBelowRule(lines, lineHeight);
    if (box.scrollWidth > area.clientWidth + 1) return false;
    if (body.scrollWidth > body.clientWidth + 1) return false;
    // Как у листа кубов: крупный шрифт сжимает колонку текста до нуля, и общие колонки (блок, время)
    // выходят за лист на доли пикселя — `scrollWidth` целый и этого не видит.
    const a = area.getBoundingClientRect();
    if (sets.some((el) => { const r = el.getBoundingClientRect(); return r.left < a.left - 0.5 || r.right > a.right + 0.5; })) return false;
    if (!xs.every((el) => el.scrollWidth <= el.clientWidth + 1)) return false;
    const setsHeight = sets.reduce((sum, el) => sum + el.getBoundingClientRect().height, 0);
    return blocksHeightFits({ sets: setsHeight, body: body.clientHeight, bodyScroll: body.scrollHeight }, f);
  };
  const r = searchFontSize(fits);
  fits(r.size); // строки «под» — при выбранном размере, а не при последнем пробном
  return { ...r, below };
}

/** Не перерисовывать листы, если итог подгонки не изменился. */
export function sameBlocksFits(a: NumbersFit[] | null, b: NumbersFit[] | null): boolean {
  return a === b ||
    (!!a && !!b && a.length === b.length &&
      a.every((x, i) => x.size === b[i].size && x.overflow === b[i].overflow && x.below.join() === b[i].below.join()));
}
