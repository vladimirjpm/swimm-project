import React from 'react';
import {
  useSwimmerBestTimes, useSwimmerRecords,
  type SwimmerSeasonRanks, type SwimmerSummary,
} from '../../use-swimmer-page';
import { holdsSeasonBest, PanelEmpty } from '../swimmer-panels';
import KpiSheet from './kpi-sheet';
import ActivityRecords from './activity-records';
import ActivitySeasonBests from './activity-season-bests';
import ActivityCompetitions from './activity-competitions';

/**
 * Попап первой плитки (Р3 — один на оба режима, Activity и Achievements; хендофф §4):
 * сверху Records и Season bests, если есть, ниже Competitions выбранного периода.
 * Рекорды — за карьеру (`/records`); Season bests — из уже загруженных мест страницы тем же
 * предикатом `holdsSeasonBest`, что и плитка; когда плитка SB не считает (`ranksHeldBack`) —
 * блока нет.
 */
export default function ActivityPopup({
  swimmerId, season, summary, summaryLoading, recordsHeld, seasonRanks, ranksSeason, ranksHeldBack, onClose,
}: {
  swimmerId: number;
  season: number | null;
  summary: SwimmerSummary | null;
  summaryLoading: boolean;
  recordsHeld: number;
  seasonRanks: SwimmerSeasonRanks | null;
  /** Сезон, за который посчитаны места (при ∞ или на новом сезоне — витринный). */
  ranksSeason: number | null;
  ranksHeldBack: boolean;
  onClose: () => void;
}) {
  const records = useSwimmerRecords(swimmerId, recordsHeld > 0);
  const sbRanks = ranksHeldBack ? [] : (seasonRanks?.rows ?? []).filter(holdsSeasonBest);
  // Времена того же сезона, что и места: при ∞ таб держит карьерные, а место сезонное.
  const best = useSwimmerBestTimes(swimmerId, ranksSeason, sbRanks.length > 0);
  const sbKeys = new Set(sbRanks.map((r) => r.disciplineKey));
  const sbRows = (best.stale ? [] : best.data ?? []).filter((r) => sbKeys.has(r.disciplineKey));

  const meets = summary?.competitions ?? [];
  return (
    <KpiSheet title="Activity" season={season} onClose={onClose}>
      {records.error && <PanelEmpty>Could not load records.</PanelEmpty>}
      {records.data && records.data.length > 0 && (
        <ActivityRecords records={records.data} swimmerId={swimmerId} />
      )}
      {best.error && <PanelEmpty>Could not load season bests.</PanelEmpty>}
      {sbRows.length > 0 && (
        <ActivitySeasonBests rows={sbRows} label={seasonRanks?.label ?? ''} swimmerId={swimmerId} />
      )}
      {summary == null
        ? <PanelEmpty>{summaryLoading ? 'Loading…' : 'Could not load swims.'}</PanelEmpty>
        : meets.length === 0
          ? <PanelEmpty>{season == null ? 'No competitions yet.' : 'No swims in this season yet.'}</PanelEmpty>
          : <ActivityCompetitions meets={meets} swimmerId={swimmerId} career={season == null} />}
    </KpiSheet>
  );
}
