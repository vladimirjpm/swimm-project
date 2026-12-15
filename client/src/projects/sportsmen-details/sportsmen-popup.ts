import type { StateInterface } from '../../store/store';
import type { FilterSelected } from '../../utils/interfaces/filter-selected';

/**
 * Обновление фильтров из ТАБЛИЦЫ (results / trainings). Клик по имени в строке приходит
 * сюда как `{ selected_name }` и, кроме фильтра, открывает попап пловца.
 *
 * Имя совпало с уже выбранным в фильтре Name — это просто «посмотреть» (как Quick view):
 * закрытие попапа выбор в фильтре не трогает. Иначе — 'row': попап временный, его закрытие
 * снимает и фильтр по имени, таблица возвращается как была.
 */
export function tableFilterUpdate(
  filters: FilterSelected,
  newFilter: Partial<FilterSelected>,
): Partial<StateInterface> {
  const next = { filterSelected: { ...filters, ...newFilter } };
  const name = newFilter.selected_name;
  if (!name || name === 'all') return next;
  return { ...next, sportsmenPopup: filters.selected_name === name ? 'quickview' : 'row' };
}
