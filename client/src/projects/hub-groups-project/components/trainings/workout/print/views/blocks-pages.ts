import type { SheetLine, SheetModel } from '../print-types';
import { numbersPages, type NumbersPage } from './numbers-pages';

/**
 * Листы и строки вида `blocks` (хендофф 14.12, §5). Чистые функции без DOM; тесты — `blocks-pages.test.mjs`.
 *
 * Лист — та же `NumbersPage`, что у листа кубов: шапка, заметка, сеты по порядку (и заглушки главных у
 * двустраничного вида), метка «1 / 2», подпись «R = … · @ = …». Разбиение на страницы не дублируется:
 * `Blocks` — один лист `numbersPages(…, 'numbers')`; `Blocks apart` (`blocks-apart-pages.ts`) берёт
 * `numbersPages(…, 'numbers-main-apart')`, заглушка — `blocks-stub.tsx`.
 */

/** Лист вида `blocks`: один, все сеты по порядку. */
export function blocksPages(model: Pick<SheetModel, 'cubes' | 'note' | 'dir'>): NumbersPage[] {
  return numbersPages(model, 'numbers') ?? [];
}

/**
 * Какие колонки сетки листа («блок | текст | время») берёт текст строки рядом с блоком (§5):
 * - строка без дистанции (пояснение) — текст с начала строки, и колонку блока (`wide`);
 * - строка без времени — текст может занять и колонку времени (`toEnd`).
 * Под блок (правило «в одну строку», `applyBelowRule`) текст уходит на всю ширину листа — это CSS по метке.
 */
export function blocksTextSpan(line: Pick<SheetLine, 'head' | 'time'>): { wide: boolean; toEnd: boolean } {
  return { wide: !line.head, toEnd: !line.time };
}

/** Классы текста строки по `blocksTextSpan`: `wpb-text`, `is-wide`, `is-to-end`. */
export function blocksTextClass(line: Pick<SheetLine, 'head' | 'time'>): string {
  const { wide, toEnd } = blocksTextSpan(line);
  return `wpb-text${wide ? ' is-wide' : ''}${toEnd ? ' is-to-end' : ''}`;
}
