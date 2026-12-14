import type { WorkoutPrintView } from '../print-types';
import { mainApartViewAvailable } from './numbers-pages';

/**
 * Паспорт четырёх видов хендоффа 14.12 (§1): ориентация, duplex и край, `available`. Отдельно от
 * `views/*-view.tsx`, чтобы тест (`print-views.test.mjs`) читал его без React. `available` — то же
 * правило, что у `numbers-main-apart` (`mainApartViewAvailable`), второй копии нет.
 */
type Meta = Pick<WorkoutPrintView, 'id' | 'label' | 'orientation' | 'duplex' | 'duplexEdge' | 'available'>;

export const BLOCKS_META = { id: 'blocks', label: 'Blocks', orientation: 'portrait', duplex: false } satisfies Meta;
export const BLOCKS_MAIN_APART_META = {
  id: 'blocks-main-apart', label: 'Blocks apart', orientation: 'portrait',
  duplex: true, duplexEdge: 'long', available: mainApartViewAvailable,
} satisfies Meta;
export const COLUMNS_META = { id: 'columns', label: 'Columns', orientation: 'landscape', duplex: false } satisfies Meta;
export const COLUMNS_MAIN_APART_META = {
  id: 'columns-main-apart', label: 'Columns apart', orientation: 'landscape',
  duplex: true, duplexEdge: 'short', available: mainApartViewAvailable,
} satisfies Meta;
