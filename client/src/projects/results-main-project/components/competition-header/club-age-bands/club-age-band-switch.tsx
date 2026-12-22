import React from 'react';
import type { ClubAgeBand } from '../types';
import UI_ThemeChip from '../../../../components/mix/theme-chip/theme-chip';
import { showsPointsBadge } from './club-age-band-model';

// Ряд «All · 11–14 · 15–17 · 18–24 · Masters 25+» над клубным зачётом таба Clubs. Кнопки —
// только категорий, где в выборке есть очки (`club_age_bands` overview); сервер отдаёт пустой
// список, если таких меньше двух, — тогда ряда нет вовсе. Категория — срез зачёта: места и
// очки те же, что во «All» (docs/competition-overview-cards.md, «Таб Clubs по категориям»).
// У российских стартов кнопки — группы протокола, и среди них есть группы без очков: группа,
// где очки дают, помечена медалью (просьба Влада 22.12.2026).

interface Props {
  bands: ClubAgeBand[];
  /** Ключ выбранной категории; null — «All». */
  value: string | null;
  onChange(band: string | null): void;
}

export default function ClubAgeBandSwitch({ bands, value, onChange }: Props) {
  if (bands.length < 2) return null;

  const badges = showsPointsBadge(bands);

  return (
    <div role="tablist" aria-label="Club standings by age" className="mb-3 flex flex-wrap items-center gap-1.5">
      <UI_ThemeChip active={value == null} onClick={() => onChange(null)}>All</UI_ThemeChip>
      {bands.map((b) => (
        <UI_ThemeChip
          key={b.key} active={value === b.key} onClick={() => onChange(b.key)}
          title={!badges ? undefined
            : b.has_points === false ? 'Medals only — no points in this age group' : 'Swimmers earn points in this age group'}
        >
          {b.label}
          {badges && b.has_points !== false && <span role="img" aria-label="points"> 🏅</span>}
        </UI_ThemeChip>
      ))}
    </div>
  );
}
