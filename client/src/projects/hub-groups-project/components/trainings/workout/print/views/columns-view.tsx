import React, { useMemo } from 'react';
import { toSheetModel } from '../print-sheet-model';
import type { PrintSheetFit, WorkoutPrintSource, WorkoutPrintView } from '../print-types';
import { COLUMNS_META } from './blocks-columns-meta';
import { ColumnsSheets } from './columns-sheets';
import { numbersPages } from './numbers-pages';

/**
 * Вид печати `columns`, в сегменте — «Columns» (хендофф дизайнера 14.12.2026, §6, §8): один альбомный
 * лист A4, каждый сет — колонка, тренировка читается поперёк листа; на ивритском листе сет 1 справа.
 * Ширина колонки — вес по содержимому сета (`columns-weight.ts`); главный сет — рамка толще и серая
 * шапка. Шрифт — один на лист, самая тесная колонка решает (`columns-fit-measure.ts`). Доступен всегда.
 */
export const ColumnsSheet: React.FC<{ source: WorkoutPrintSource; onFit?: (fit: PrintSheetFit) => void }> = ({ source, onFit }) => {
  const model = useMemo(() => toSheetModel(source), [source]);
  // Та же страница, что у `numbers`: все сеты, заметка тренера, подпись про «R» и «@».
  const pages = useMemo(() => numbersPages(model, 'numbers') ?? [], [model]);
  return <ColumnsSheets model={model} pages={pages} label="Columns" onFit={onFit} />;
};

export const COLUMNS_VIEW: WorkoutPrintView = {
  ...COLUMNS_META,
  Sheet: ColumnsSheet,
};
