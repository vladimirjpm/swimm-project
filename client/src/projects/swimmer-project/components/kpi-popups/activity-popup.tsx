import React from 'react';
import {
  useSwimmerBestTimes, useSwimmerRecords,
  type SwimmerBestTime, type SwimmerRecordRow, type SwimmerSeasonBestTitles,
  type SwimmerSeasonRanks, type SwimmerSummary,
} from '../../use-swimmer-page';
import { seasonLabel } from '../../../../utils/helpers/season-helper';
import { holdsSeasonBest, PanelEmpty } from '../swimmer-panels';
import KpiSheet from './kpi-sheet';
import ActivityRecords from './activity-records';
import ActivitySeasonBests from './activity-season-bests';
import ActivityCompetitions from './activity-competitions';
import type { SeasonGroup } from './season-groups';

/** Рекорды ∞ по сезону установления, новые сверху; без сезона — последней группой. */
function recordGroups(records: SwimmerRecordRow[]): SeasonGroup<SwimmerRecordRow>[] {
  const bySeason = new Map<number | null, SwimmerRecordRow[]>();
  for (const r of records) {
    const s = r.season ?? null;
    bySeason.set(s, [...(bySeason.get(s) ?? []), r]);
  }
  return [...bySeason.entries()]
    .sort(([a], [b]) => (a == null ? 1 : b == null ? -1 : b - a))
    .map(([s, rows]) => ({ key: String(s), label: s == null ? 'Season unknown' : seasonLabel(s), rows }));
}

/**
 * Попап первой плитки (Р3 — один на оба режима, Activity и Achievements; хендофф §4).
 * Блоки Records и Season bests — про ВЫБРАННЫЙ ПЕРИОД, как тело плитки (доработка 04.12.2026,
 * docs/swimmer-achievements-tile.md):
 *  • сезон — рекорды, установленные в нём (`record.season`), и SB сезона из уже загруженных
 *    мест страницы тем же предикатом `holdsSeasonBest`; когда плитка SB не считает
 *    (`sbBlocked`: места за другой сезон или сезон новее витринного) — блока нет;
 *  • ∞ — все рекорды и SB всех сезонов (`/season-best-titles`), группами по сезонам.
 * Ниже — Competitions выбранного периода (без изменений).
 */
export default function ActivityPopup({
  swimmerId, season, summary, summaryLoading, periodRecords, seasonRanks, ranksSeason, sbBlocked,
  titles, titlesLoading, onClose,
}: {
  swimmerId: number;
  season: number | null;
  summary: SwimmerSummary | null;
  summaryLoading: boolean;
  /** Рекордов выбранного периода — из профиля; 0 — `/records` не запрашиваем. */
  periodRecords: number;
  seasonRanks: SwimmerSeasonRanks | null;
  /** Сезон, за который посчитаны места (на новом сезоне до витрины — витринный). */
  ranksSeason: number | null;
  /** SB плитки не считаются (места за другой сезон или сезон новее витринного). */
  sbBlocked: boolean;
  /** SB по всем сезонам — для ∞. */
  titles: SwimmerSeasonBestTitles | null;
  titlesLoading: boolean;
  onClose: () => void;
}) {
  const career = season == null;
  const periodHint = career ? 'all time' : seasonLabel(season);

  const records = useSwimmerRecords(swimmerId, periodRecords > 0);
  const recordRows = (records.data ?? []).filter((r) => career || r.season === season);
  const recordGroupsList: SeasonGroup<SwimmerRecordRow>[] = career
    ? recordGroups(recordRows)
    : [{ key: 'season', label: null, rows: recordRows }];

  // Сезон: места страницы + лучшие времена того же сезона (склейка по disciplineKey).
  const sbRanks = career || sbBlocked ? [] : (seasonRanks?.rows ?? []).filter(holdsSeasonBest);
  const best = useSwimmerBestTimes(swimmerId, ranksSeason, sbRanks.length > 0);
  const sbKeys = new Set(sbRanks.map((r) => r.disciplineKey));
  const seasonSbRows = (best.stale ? [] : best.data ?? []).filter((r) => sbKeys.has(r.disciplineKey));

  const sbGroups: SeasonGroup<SwimmerBestTime>[] = career
    ? (titles?.seasons ?? []).map((s) => ({ key: String(s.season), label: s.label, rows: s.bestTimes }))
    : seasonSbRows.length > 0 ? [{ key: 'season', label: null, rows: seasonSbRows }] : [];

  const meets = summary?.competitions ?? [];
  return (
    <KpiSheet title="Activity" season={season} onClose={onClose}>
      {records.error && <PanelEmpty>Could not load records.</PanelEmpty>}
      {recordRows.length > 0 && (
        <ActivityRecords groups={recordGroupsList} hint={periodHint} swimmerId={swimmerId} />
      )}
      {(career ? titles == null && !titlesLoading && ranksSeason != null : best.error)
        && <PanelEmpty>Could not load season bests.</PanelEmpty>}
      {sbGroups.length > 0 && (
        <ActivitySeasonBests groups={sbGroups} hint={periodHint} swimmerId={swimmerId} />
      )}
      {summary == null
        ? <PanelEmpty>{summaryLoading ? 'Loading…' : 'Could not load swims.'}</PanelEmpty>
        : meets.length === 0
          ? <PanelEmpty>{career ? 'No competitions yet.' : 'No swims in this season yet.'}</PanelEmpty>
          : <ActivityCompetitions meets={meets} swimmerId={swimmerId} career={career} />}
    </KpiSheet>
  );
}
