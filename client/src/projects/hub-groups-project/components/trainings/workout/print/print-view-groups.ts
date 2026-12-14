// Двухуровневый переключатель видов печати (Влад, 14.12): ряд 1 — семейство (Large · Numbers · Blocks ·
// Columns), ряд 2 — раскладка семейства (1 page · Two sides · Main apart), только когда годных раскладок
// больше одной. Реестр `PRINT_VIEWS` остаётся единственным списком видов; здесь — только группировка
// по id (без React и DOM — гоняет `print-view-groups.test.mjs`). Запоминается по-прежнему id вида.

export type LayoutKind = 'single' | 'two-sides' | 'main-apart';

export const FAMILIES = [
  { id: 'large', label: 'Large' },
  { id: 'numbers', label: 'Numbers' },
  { id: 'blocks', label: 'Blocks' },
  { id: 'columns', label: 'Columns' },
] as const;

export type FamilyId = (typeof FAMILIES)[number]['id'];

export const LAYOUT_LABELS: Record<LayoutKind, string> = {
  single: '1 page',
  'two-sides': 'Two sides',
  'main-apart': 'Main apart',
};

/** Вид → семейство и вид раскладки. Новый вид реестра без строки здесь роняет тест. */
export const VIEW_GROUPS: Record<string, { family: FamilyId; kind: LayoutKind }> = {
  large: { family: 'large', kind: 'single' },
  numbers: { family: 'numbers', kind: 'single' },
  'numbers-two-sides': { family: 'numbers', kind: 'two-sides' },
  'numbers-main-apart': { family: 'numbers', kind: 'main-apart' },
  blocks: { family: 'blocks', kind: 'single' },
  'blocks-main-apart': { family: 'blocks', kind: 'main-apart' },
  columns: { family: 'columns', kind: 'single' },
  'columns-main-apart': { family: 'columns', kind: 'main-apart' },
};

export interface LayoutOption {
  id: string;
  kind: LayoutKind;
  label: string;
}

/** Семейство вида; для вида вне таблицы (чужой реестр стенда) — null. */
export function familyOf(id: string | null | undefined): FamilyId | null {
  return (id && VIEW_GROUPS[id]?.family) || null;
}

/** Семейства, у которых есть хоть один годный вид, в порядке `FAMILIES`. */
export function familiesFor(availableIds: readonly string[]): { id: FamilyId; label: string }[] {
  return FAMILIES.filter((f) => availableIds.some((id) => familyOf(id) === f.id));
}

/** Годные раскладки семейства в порядке `availableIds` (порядок реестра). */
export function layoutsFor(family: FamilyId, availableIds: readonly string[]): LayoutOption[] {
  return availableIds
    .filter((id) => familyOf(id) === family)
    .map((id) => ({ id, kind: VIEW_GROUPS[id].kind, label: LAYOUT_LABELS[VIEW_GROUPS[id].kind] }));
}

/** Ряд 2 показывается только при двух и более годных раскладках. */
export function showLayoutRow(layouts: readonly LayoutOption[]): boolean {
  return layouts.length > 1;
}

/**
 * Вид после щелчка по семейству: та же раскладка (`single` / `two-sides` / `main-apart`), если у нового
 * семейства она годна; иначе его `1 page`; иначе первая годная; годных нет — null.
 */
export function switchFamily(currentId: string | null | undefined, family: FamilyId, availableIds: readonly string[]): string | null {
  const layouts = layoutsFor(family, availableIds);
  const kind = currentId ? VIEW_GROUPS[currentId]?.kind : undefined;
  return (
    layouts.find((l) => l.kind === kind) ?? layouts.find((l) => l.kind === 'single') ?? layouts[0] ?? null
  )?.id ?? null;
}
