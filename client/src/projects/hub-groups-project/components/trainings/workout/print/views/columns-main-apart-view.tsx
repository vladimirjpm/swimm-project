import React, { useMemo } from 'react';
import { toSheetModel } from '../print-sheet-model';
import type { PrintSheetFit, WorkoutPrintSource, WorkoutPrintView } from '../print-types';
import { COLUMNS_MAIN_APART_META } from './blocks-columns-meta';
import { ColumnsBackStrip, ColumnsStub } from './columns-stub';
import { ColumnsSheets } from './columns-sheets';
import { numbersPages, type MainStub, type NumbersPage } from './numbers-pages';

/**
 * Вид печати `columns-main-apart`, в сегменте — «Columns apart» (хендофф дизайнера 14.12.2026, §7):
 * двустраничный `columns` для тренировки с большим главным сетом. Страница 1 — все сеты колонками, вместо
 * каждой группы главных — узкая колонка-заглушка со стрелкой «page 2»; страница 2 — только главные
 * сеты и полоса возврата «← page 1 … Next ④». Разбиение страниц — то же, что у `numbers-main-apart`
 * (`numbers-pages.ts`), своей копии нет. Шрифт — для каждой страницы отдельно. Двусторонняя печать
 * с переворотом по короткому краю; доступен, когда у уровня есть и главный, и обычный сет.
 */
const renderStub = (stub: MainStub) => <ColumnsStub stub={stub} />;
const renderFoot = (page: NumbersPage) => <ColumnsBackStrip nextNo={page.backNextNo} />;

export const ColumnsMainApartSheet: React.FC<{ source: WorkoutPrintSource; onFit?: (fit: PrintSheetFit) => void }> = ({ source, onFit }) => {
  const model = useMemo(() => toSheetModel(source), [source]);
  const pages = useMemo(() => numbersPages(model, 'numbers-main-apart') ?? [], [model]);
  return <ColumnsSheets model={model} pages={pages} label="Columns apart" onFit={onFit} renderStub={renderStub} renderFoot={renderFoot} />;
};

export const COLUMNS_MAIN_APART_VIEW: WorkoutPrintView = {
  ...COLUMNS_MAIN_APART_META,
  Sheet: ColumnsMainApartSheet,
};
