import React from 'react';

// Пилюля-переключатель на тем-токенах results-страницы (`--theme-primary` / `--theme-mode-*`):
// одна из ряда «All / вариант / вариант» — ряд кладёт вызывающий в `role="tablist"`.
// Вынесена из переключателя дней (OverviewDaySwitch), когда понадобилась второй раз —
// ряду возрастных категорий таба Clubs (docs/ui-components.md). На deep-теме — свои
// `DeepViewChips` / `DeepSeg` (роли `--t-*`), их здесь не заменяем.

interface Props {
  active: boolean;
  onClick(): void;
  /** Подсказка (например, название дня из протокола). */
  title?: string;
  children: React.ReactNode;
}

export default function UI_ThemeChip({ active, onClick, title, children }: Props) {
  return (
    <button
      type="button"
      role="tab"
      aria-selected={active}
      title={title}
      onClick={onClick}
      className="rounded-full px-3 py-1 text-[12.5px] font-bold transition-colors"
      style={active
        ? { background: 'var(--theme-primary)', color: 'var(--theme-mode-accent-text)' }
        : { background: 'var(--theme-mode-surface)', color: 'var(--theme-mode-text-secondary)',
            boxShadow: 'inset 0 0 0 1px var(--theme-mode-border)' }}
    >
      {children}
    </button>
  );
}
