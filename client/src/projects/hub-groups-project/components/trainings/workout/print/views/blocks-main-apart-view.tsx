import React from 'react';
import type { PrintSheetFit, WorkoutPrintSource, WorkoutPrintView } from '../print-types';
import { blocksApartPages } from './blocks-apart-pages';
import { BLOCKS_MAIN_APART_META } from './blocks-columns-meta';
import { BlocksSheets } from './blocks-sheets';
import { renderBlocksFoot, renderBlocksStub } from './blocks-stub';

/**
 * Вид печати `blocks-main-apart`, в сегменте — «Blocks apart» (хендофф дизайнера 14.12.2026, §7): два книжных
 * листа по логике `Main apart`. Страница 1 — вся тренировка, главные сеты — одной серой заглушкой со стрелкой
 * вправо «page 2»; страница 2 — только главные и полоса возврата «← page 1 … Next ④». Шрифт подбирается для
 * каждой страницы отдельно; подпись в окне — оба размера. Печать двусторонняя, переворот по длинному краю.
 */
export const BlocksMainApartSheet: React.FC<{ source: WorkoutPrintSource; onFit?: (fit: PrintSheetFit) => void }> = ({ source, onFit }) => (
  <BlocksSheets
    source={source}
    label="Blocks apart"
    pagesOf={blocksApartPages}
    renderStub={renderBlocksStub}
    renderFoot={renderBlocksFoot}
    onFit={onFit}
  />
);

export const BLOCKS_MAIN_APART_VIEW: WorkoutPrintView = {
  ...BLOCKS_MAIN_APART_META,
  Sheet: BlocksMainApartSheet,
};
