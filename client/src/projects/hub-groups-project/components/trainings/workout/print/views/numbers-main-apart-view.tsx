import React from 'react';
import { toSheetModel } from '../print-sheet-model';
import type { PrintSheetFit, WorkoutPrintSource, WorkoutPrintView } from '../print-types';
import { mainApartAvailable } from './numbers-pages';
import { NumbersSheets } from './numbers-sheets';

/**
 * Вид печати `numbers-main-apart`, в сегменте — «Main apart» (хендофф дизайнера 30.11.2026;
 * docs/plans/workout-print-plan.md §4.3): для тренировки с большим главным сетом (в том числе из двух
 * частей подряд). Страница 1 — вся тренировка, на месте главных сетов — заглушка с большой стрелкой
 * вправо «page 2»; страница 2 — только главные сеты и полоса возврата «← page 1 … Next ④». Шрифт
 * подбирается для каждой страницы отдельно. Рассчитан на двустороннюю печать с переворотом по длинному
 * краю; без неё — два листа. Доступен, когда у уровня есть и главный, и обычный сет.
 */
export const NumbersMainApartSheet: React.FC<{ source: WorkoutPrintSource; onFit?: (fit: PrintSheetFit) => void }> = ({
  source, onFit,
}) => <NumbersSheets source={source} kind="numbers-main-apart" label="Main apart" onFit={onFit} />;

export const mainApartViewAvailable = (source: WorkoutPrintSource) => mainApartAvailable(toSheetModel(source).cubes);

export const NUMBERS_MAIN_APART_VIEW: WorkoutPrintView = {
  id: 'numbers-main-apart',
  label: 'Main apart',
  orientation: 'portrait',
  duplex: true,
  available: mainApartViewAvailable,
  Sheet: NumbersMainApartSheet,
};
