import React from 'react';
import UI_MedalIcon from '../../../components/mix/medal-icon/medal-icon';

export type MedalFilter = 'all' | '1' | '2' | '3';

/**
 * Фильтр попапа Medals: «All N» (`.deep-pill`) и три номинала 44×44 с кружком и числом.
 * Ноль остаётся цветным и нажимается (`keepZeroColor`): список тогда пустой, текст — у попапа.
 * Выбранный номинал — вид `.deep-pill--active`.
 */
export default function MedalsFilter({ value, onChange, total, counts }: {
  value: MedalFilter;
  onChange: (v: MedalFilter) => void;
  total: number;
  counts: [number, number, number];
}) {
  const names = ['gold', 'silver', 'bronze'];
  return (
    <div className="deep-kpi-pop__filter" role="group" aria-label="Filter by medal">
      <button
        type="button"
        className={`deep-pill${value === 'all' ? ' deep-pill--active' : ''}`}
        aria-pressed={value === 'all'}
        onClick={() => onChange('all')}
      >
        All {total}
      </button>
      {(['1', '2', '3'] as const).map((place, i) => (
        <button
          key={place}
          type="button"
          className={`deep-pill deep-kpi-pop__medal-btn${value === place ? ' deep-pill--active' : ''}`}
          aria-pressed={value === place}
          aria-label={`${names[i]} medals: ${counts[i]}`}
          onClick={() => onChange(place)}
        >
          <UI_MedalIcon place={place} styleType="icon-place" styleSize="medal-32" placeReplace={String(counts[i])} keepZeroColor />
        </button>
      ))}
    </div>
  );
}
