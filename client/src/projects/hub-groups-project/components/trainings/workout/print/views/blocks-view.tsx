import React from 'react';
import type { PrintSheetFit, WorkoutPrintSource, WorkoutPrintView } from '../print-types';
import { BLOCKS_META } from './blocks-columns-meta';
import { PlaceholderSheets } from './placeholder-sheets';

/**
 * Вид печати `blocks`, в сегменте — «Blocks» (хендофф дизайнера 14.12.2026, §). ПОКА ЗАГЛУШКА: 1 лист(ов) A4,
 * portrait, надпись «not implemented yet»; раскладку сделает следующий этап.
 */
export const BlocksSheet: React.FC<{ source: WorkoutPrintSource; onFit?: (fit: PrintSheetFit) => void }> = ({ source }) => (
  <PlaceholderSheets source={source} label="Blocks" orientation="portrait" sheets={1} />
);

export const BLOCKS_VIEW: WorkoutPrintView = {
  ...BLOCKS_META,
  Sheet: BlocksSheet,
};
