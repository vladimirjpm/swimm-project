import React from 'react';
import { COUNTRY_ALL, setCountry, useCountries, useCountry } from '../../../../utils/country-filter';
import UI_FlagEmoji from '../flag-icon/flag-icon';

/*
 * UI_CountryFilter — фильтр страны витрины: чипы «флаг + код» по странам, у которых есть
 * соревнования, и «All». Состояние общее на сайт (utils/country-filter.ts), пропсов выбора нет.
 *
 * ⚠ Пока в базе одна страна, компонент НЕ рисуется вовсе: фильтр из одного значения — шум.
 * Поэтому на сайте он появится сам, когда появятся соревнования второй страны.
 *
 * `palette`: `calendar` — переменные `--t-*` (страница /competitions), `theme` — `--theme-*`
 * (панели результатов). `label` — подпись над чипами (или без неё).
 */
type Palette = 'calendar' | 'theme';

const COLORS: Record<Palette, { on: React.CSSProperties; off: React.CSSProperties; label: string }> = {
  calendar: {
    on: { background: 'var(--t-accent-soft)', color: 'var(--t-text)', border: '1px solid var(--t-accent)' },
    off: { background: 'var(--t-surface)', color: 'var(--t-text)', border: '1px solid var(--t-border)' },
    label: 'var(--t-text-2)',
  },
  theme: {
    on: {
      background: 'var(--theme-primary)',
      color: 'var(--theme-mode-accent-text)',
      border: '1px solid var(--theme-primary)',
    },
    off: {
      background: 'var(--theme-mode-input-bg)',
      color: 'var(--theme-mode-text-secondary)',
      border: '1px solid var(--theme-mode-border-input)',
    },
    label: 'var(--theme-mode-text-muted)',
  },
};

interface UI_CountryFilterProps {
  palette?: Palette;
  /** Подпись над чипами; не задана — без подписи. */
  label?: string;
  className?: string;
}

function UI_CountryFilter({ palette = 'calendar', label, className }: UI_CountryFilterProps) {
  const country = useCountry();
  const countries = useCountries();
  if (countries.length < 2) return null;

  const colors = COLORS[palette];
  const chipClass =
    'flex h-[34px] cursor-pointer items-center gap-1.5 whitespace-nowrap rounded-[10px] px-2.5 text-[13px] font-semibold';

  return (
    <div className={`flex flex-col gap-[6px] ${className ?? ''}`}>
      {label && (
        <span className="text-[11px] uppercase tracking-[.1em]" style={{ color: colors.label }}>
          {label}
        </span>
      )}
      <div role="group" aria-label="Country" className="flex flex-wrap gap-1.5">
        {countries.map((c) => (
          <button
            key={c.code}
            type="button"
            aria-pressed={country === c.code}
            title={c.name}
            onClick={() => setCountry(c.code)}
            className={chipClass}
            style={country === c.code ? colors.on : colors.off}
          >
            <UI_FlagEmoji countryCode={c.code} size="20x15" />
            <span>{c.code}</span>
          </button>
        ))}
        <button
          type="button"
          aria-pressed={country === COUNTRY_ALL}
          title="All countries"
          onClick={() => setCountry(COUNTRY_ALL)}
          className={chipClass}
          style={country === COUNTRY_ALL ? colors.on : colors.off}
        >
          All
        </button>
      </div>
    </div>
  );
}

export default UI_CountryFilter;
