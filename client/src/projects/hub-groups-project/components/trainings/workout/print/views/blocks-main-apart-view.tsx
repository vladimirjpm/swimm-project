import React from 'react';
import type { PrintSheetFit, WorkoutPrintSource, WorkoutPrintView } from '../print-types';
import { BLOCKS_MAIN_APART_META } from './blocks-columns-meta';
import { PlaceholderSheets } from './placeholder-sheets';

/**
 * Вид печати `blocks-main-apart`, в сегменте — «Blocks apart» (хендофф дизайнера 14.12.2026, §7). ПОКА ЗАГЛУШКА: 2 лист(ов) A4,
 * portrait, надпись «not implemented yet»; раскладку сделает следующий этап.
 */
export const BlocksMainApartSheet: React.FC<{ source: WorkoutPrintSource; onFit?: (fit: PrintSheetFit) => void }> = ({ source }) => (
  <PlaceholderSheets source={source} label="Blocks apart" orientation="portrait" sheets={2} />
);

export const BLOCKS_MAIN_APART_VIEW: WorkoutPrintView = {
  ...BLOCKS_MAIN_APART_META,
  Sheet: BlocksMainApartSheet,
};
