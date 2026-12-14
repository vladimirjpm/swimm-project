import type { SheetLine } from '../print-types';

/**
 * Ширина колонки вида `columns` (хендофф 14.12 §6): вес `flex-grow`, считается из содержимого сета —
 * колонка с длинными текстами шире, колонка с одной дистанцией уже. Чистая функция без DOM; тест —
 * `columns-weight.test.mjs`.
 *
 *   weight = 1 + 0.22 × (строк − 1) + min(знаков в текстах строк, 160) / 160
 *
 * Строки — строки сета на листе (`SheetCube.lines`, пустые модель уже выбросила); знаки — текст тренера
 * как есть (`SheetLine.text`, с «2V» и «1-3V» до разбора на чипы), без поля `intensity`.
 */
export const COLUMN_ROW_WEIGHT = 0.22;
export const COLUMN_TEXT_CAP = 160;

export function columnWeight(lines: ReadonlyArray<Pick<SheetLine, 'text'>>): number {
  const rows = Math.max(0, lines.length - 1);
  const chars = lines.reduce((sum, l) => sum + l.text.length, 0);
  return 1 + COLUMN_ROW_WEIGHT * rows + Math.min(chars, COLUMN_TEXT_CAP) / COLUMN_TEXT_CAP;
}

/** CSS `flex` колонки: `<weight> 1 0` — растёт по весу от нулевой основы. */
export const columnFlex = (weight: number): string => `${weight} 1 0`;
