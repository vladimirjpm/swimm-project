import React from 'react';
import { seasonLabel } from '../../../../utils/helpers/season-helper';

/**
 * Чип периода плитки шапки и заголовка её попапа: сезон — вид `.deep-season-chip` («2026/27»,
 * на узком экране «26/27»); ∞ — золотой «∞ All time». Один компонент на плитку и попап, чтобы
 * они не разошлись (хендофф §2).
 */
export default function PeriodChip({ season }: { season: number | null }) {
  if (season == null) return <span className="deep-kpi-chip deep-kpi-chip--all">∞ All time</span>;
  const full = seasonLabel(season);
  return (
    <span className="deep-season-chip deep-kpi-chip" title={`Season ${full}`}>
      <span className="deep-kpi-chip__full">{full}</span>
      <span className="deep-kpi-chip__short">{full.slice(2)}</span>
    </span>
  );
}
