import React from 'react';
import type { PrintSheetFit, WorkoutPrintSource, WorkoutPrintView } from '../print-types';
import { BLOCKS_META } from './blocks-columns-meta';
import { blocksPages } from './blocks-pages';
import { BlocksSheets } from './blocks-sheets';

/**
 * Вид печати `blocks`, в сегменте — «Blocks» (хендофф дизайнера 14.12.2026, §5): один книжный лист A4,
 * каждая дистанция — в блоке; обычный сет — блок с тонкой рамкой, главный — серый блок с толстой. Одна
 * сетка «блок | текст | время» на весь лист: блоки одной ширины, времена — столбиком. Шрифт — Rubik,
 * один размер на лист (8–72 pt, §8). Доступен всегда.
 */
export const BlocksSheet: React.FC<{ source: WorkoutPrintSource; onFit?: (fit: PrintSheetFit) => void }> = ({ source, onFit }) => (
  <BlocksSheets source={source} label="Blocks" pagesOf={blocksPages} onFit={onFit} />
);

export const BLOCKS_VIEW: WorkoutPrintView = {
  ...BLOCKS_META,
  Sheet: BlocksSheet,
};
