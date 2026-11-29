import React from 'react';
import type { OverviewDay } from '../types';
import UI_ThemeChip from '../../../../components/mix/theme-chip/theme-chip';

// Переключатель «All / Day 1 / Day 2» над мозаикой Overview (docs/plans/official-awards-plan.md
// §5.6). Только у многодневного события: «All» — обзор события (?eventId=), «Day N» — обзор
// одного дня (?competitionId=<id дня>), сервер для этого готов. Выбор — ВИД, поэтому живёт в
// query (?day=N), а не в пути (правило routes.ts). Тот же ?day= стоит над табом Clubs (зачёт
// дня); Swims, Records, Media и Start list переключатель не трогает.
//
// Пилюля — общая `UI_ThemeChip` (тем-токены results-страницы); ею же сделан ряд
// возрастных категорий таба Clubs.

interface Props {
  days: OverviewDay[];
  /** Номер выбранного дня; null — «All». */
  value: number | null;
  onChange(day: number | null): void;
}

/** Номер дня для подписи и ?day=: DayNumber, а без него — позиция в списке. */
export function dayNumberOf(days: OverviewDay[], d: OverviewDay): number {
  return d.day_number ?? days.indexOf(d) + 1;
}

/** Чтение ?day= (null — нет или мусор). */
export function readOverviewDayParam(): number | null {
  const n = Number(new URLSearchParams(window.location.search).get('day'));
  return Number.isInteger(n) && n > 0 ? n : null;
}

/** Запись ?day= без перезагрузки; null — убрать. */
export function writeOverviewDayParam(day: number | null) {
  const url = new URL(window.location.href);
  if (day == null) url.searchParams.delete('day'); else url.searchParams.set('day', String(day));
  window.history.replaceState(null, '', url.toString());
}

function shortDate(date: string): string {
  const [d, m] = date.split('/');
  return d && m ? `${d}/${m}` : date;
}

export default function OverviewDaySwitch({ days, value, onChange }: Props) {
  if (days.length < 2) return null;

  const chip = (key: string, label: React.ReactNode, active: boolean, onClick: () => void, title?: string) => (
    <UI_ThemeChip key={key} active={active} onClick={onClick} title={title}>{label}</UI_ThemeChip>
  );

  return (
    <div role="tablist" aria-label="Show by day" className="mt-4 flex flex-wrap items-center gap-1.5">
      {chip('all', 'All days', value == null, () => onChange(null))}
      {days.map((d) => {
        const n = dayNumberOf(days, d);
        return chip(String(d.competition_id), <>Day {n} <span className="font-semibold opacity-75">· {shortDate(d.date)}</span></>,
          value === n, () => onChange(n), d.sub_name ?? undefined);
      })}
    </div>
  );
}
