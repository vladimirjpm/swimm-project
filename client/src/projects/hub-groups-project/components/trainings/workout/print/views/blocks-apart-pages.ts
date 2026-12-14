import type { SheetModel } from '../print-types';
import { numbersPages, type NumbersPage } from './numbers-pages';

/**
 * Листы вида `blocks-main-apart` (хендофф 14.12, §7): разбиение ТО ЖЕ, что у `numbers-main-apart`
 * (группы главных, заглушка, метры, слово, `Next`) — своей копии нет. Вид недоступен (нет главного или
 * обычного сета) — пустой список. Модуль-уровневая функция: ссылка стабильна для `BlocksSheets`.
 */
export function blocksApartPages(model: Pick<SheetModel, 'cubes' | 'note' | 'dir'>): NumbersPage[] {
  return numbersPages(model, 'numbers-main-apart') ?? [];
}
