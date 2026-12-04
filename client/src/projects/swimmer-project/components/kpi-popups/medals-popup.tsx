import React, { useMemo, useState } from 'react';
import { useSwimmerSwims } from '../../use-swimmer-page';
import { PanelEmpty } from '../swimmer-panels';
import KpiSheet from './kpi-sheet';
import MedalsFilter, { type MedalFilter } from './medals-filter';
import SwimmerSwimGroups from './swimmer-swim-groups';

const NAMES = { '1': 'gold', '2': 'silver', '3': 'bronze' } as const;

/**
 * Попап плитки Medals (хендофф §3): строки с медалью выбранного периода карточками
 * соревнований, сверху фильтр по номиналу. Данные — `/swims?medals=true`: число строк равно
 * числу на плитке (сервер считает одним правилом, `MedalRule`).
 */
export default function MedalsPopup({ swimmerId, season, onClose }: {
  swimmerId: number;
  /** Сезон карусели; null — ∞. */
  season: number | null;
  onClose: () => void;
}) {
  const [filter, setFilter] = useState<MedalFilter>('all');
  const state = useSwimmerSwims(swimmerId, season, true);
  const all = state.stale ? null : state.data?.swims ?? null;
  const when = season == null ? '' : ' in this season';

  const counts = useMemo<[number, number, number]>(() => {
    const c: [number, number, number] = [0, 0, 0];
    (all ?? []).forEach((s) => { if (s.place != null && s.place >= 1 && s.place <= 3) c[s.place - 1] += 1; });
    return c;
  }, [all]);
  const shown = useMemo(
    () => (filter === 'all' ? all : (all ?? []).filter((s) => String(s.place) === filter)),
    [all, filter]);

  let body: React.ReactNode;
  if (state.error) body = <PanelEmpty>Could not load medals.</PanelEmpty>;
  else if (all == null) body = <PanelEmpty>Loading…</PanelEmpty>;
  else if (all.length === 0) body = <PanelEmpty>{season == null ? 'No medals yet.' : 'No medals in this season yet.'}</PanelEmpty>;
  else {
    body = (
      <>
        <MedalsFilter value={filter} onChange={setFilter} total={all.length} counts={counts} />
        {shown && shown.length > 0 ? (
          <SwimmerSwimGroups
            swims={shown}
            swimmerId={swimmerId}
            bySeason={season == null}
            countLabel={(n) => `${n} ${n === 1 ? 'medal' : 'medals'}`}
          />
        ) : (
          <PanelEmpty>No {filter === 'all' ? '' : `${NAMES[filter]} `}medals{when}.</PanelEmpty>
        )}
      </>
    );
  }

  return <KpiSheet title="Medals" season={season} onClose={onClose}>{body}</KpiSheet>;
}
