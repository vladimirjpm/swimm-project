import React from 'react';
import type { PrintSheetFit, WorkoutPrintSource, WorkoutPrintView } from '../print-types';
import { COLUMNS_MAIN_APART_META } from './blocks-columns-meta';
import { PlaceholderSheets } from './placeholder-sheets';

/**
 * Вид печати `columns-main-apart`, в сегменте — «Columns apart» (хендофф дизайнера 14.12.2026, §7). ПОКА ЗАГЛУШКА: 2 лист(ов) A4,
 * landscape, надпись «not implemented yet»; раскладку сделает следующий этап.
 */
export const ColumnsMainApartSheet: React.FC<{ source: WorkoutPrintSource; onFit?: (fit: PrintSheetFit) => void }> = ({ source }) => (
  <PlaceholderSheets source={source} label="Columns apart" orientation="landscape" sheets={2} />
);

export const COLUMNS_MAIN_APART_VIEW: WorkoutPrintView = {
  ...COLUMNS_MAIN_APART_META,
  Sheet: ColumnsMainApartSheet,
};
