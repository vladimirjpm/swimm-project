import React from 'react';
import type { PrintSheetFit, WorkoutPrintSource, WorkoutPrintView } from '../print-types';
import { COLUMNS_META } from './blocks-columns-meta';
import { PlaceholderSheets } from './placeholder-sheets';

/**
 * Вид печати `columns`, в сегменте — «Columns» (хендофф дизайнера 14.12.2026, §). ПОКА ЗАГЛУШКА: 1 лист(ов) A4,
 * landscape, надпись «not implemented yet»; раскладку сделает следующий этап.
 */
export const ColumnsSheet: React.FC<{ source: WorkoutPrintSource; onFit?: (fit: PrintSheetFit) => void }> = ({ source }) => (
  <PlaceholderSheets source={source} label="Columns" orientation="landscape" sheets={1} />
);

export const COLUMNS_VIEW: WorkoutPrintView = {
  ...COLUMNS_META,
  Sheet: ColumnsSheet,
};
