import React from 'react';

// Сегмент-контрол на тем-токенах results-страницы: общая дорожка (`--theme-mode-surface-alt`
// с рамкой `--theme-mode-border`), сегменты внутри, выбранный — заливкой `--theme-primary` с
// парным `--theme-mode-accent-text`. Форма — как у «All programme / My plan» таба Start list
// (`start-list/filter-zone/mode-switch.tsx`), но цвета — палитры results, а не deep
// (решение Влада 29.11.2026, «Swimmers / Points» панели клуба на табе Clubs).
// На deep-теме — свой `DeepSeg` (роли `--t-*`).

export interface ThemeSegmentOption<K extends string> {
  key: K;
  label: React.ReactNode;
}

interface Props<K extends string> {
  options: ThemeSegmentOption<K>[];
  value: K;
  onChange(key: K): void;
  /** Подпись ряда для скринридера («Club details»). */
  ariaLabel: string;
  className?: string;
}

export default function UI_ThemeSegment<K extends string>({ options, value, onChange, ariaLabel, className = '' }: Props<K>) {
  return (
    <div
      role="tablist"
      aria-label={ariaLabel}
      className={`inline-flex gap-0.5 rounded-full p-[3px] ${className}`}
      style={{ background: 'var(--theme-mode-surface-alt)', boxShadow: 'inset 0 0 0 1px var(--theme-mode-border)' }}
    >
      {options.map((o) => {
        const active = o.key === value;
        return (
          <button
            key={o.key}
            type="button"
            role="tab"
            aria-selected={active}
            onClick={() => onChange(o.key)}
            className="cursor-pointer whitespace-nowrap rounded-full px-3 py-[3px] text-[11.5px] font-extrabold transition-colors"
            style={active
              ? { background: 'var(--theme-primary)', color: 'var(--theme-mode-accent-text)' }
              : { background: 'transparent', color: 'var(--theme-mode-text-muted)' }}
          >
            {o.label}
          </button>
        );
      })}
    </div>
  );
}
