import React, { useMemo } from 'react';
import type { SwimCardSwim } from '../../../components/swim-card/swim-card-swim';
import { seasonLabel } from '../../../../utils/helpers/season-helper';
import { seasonOfDate } from '../panels/season-panel';
import SwimmerSwimCard from './swimmer-swim-card';

/** Карточка многодневки — одна на событие, однодневка — на соревнование (как в My media). */
const cardKey = (s: SwimCardSwim) => (s.event_id != null ? `e${s.event_id}` : `c${s.competition_id}`);

function byCard(swims: SwimCardSwim[]): SwimCardSwim[][] {
  const map = new Map<string, SwimCardSwim[]>();
  for (const s of swims) {
    const list = map.get(cardKey(s)) ?? [];
    list.push(s);
    map.set(cardKey(s), list);
  }
  return Array.from(map.values()); // порядок «свежие сверху» наследуем от сервера
}

/**
 * Заплывы попапа карточками соревнований. При ∞ (`bySeason`) карточки сложены в группы
 * сезонов с подписью `.deep-history-season__label`, как в табе Season; сворачивания нет.
 */
export default function SwimmerSwimGroups({ swims, swimmerId, bySeason, countLabel, right }: {
  swims: SwimCardSwim[];
  swimmerId: number;
  bySeason: boolean;
  countLabel: (n: number) => string;
  right?: (swim: SwimCardSwim) => React.ReactNode;
}) {
  const seasons = useMemo(() => {
    if (!bySeason) return null;
    const map = new Map<number, SwimCardSwim[]>();
    for (const s of swims) {
      const y = seasonOfDate(s.date);
      map.set(y, [...(map.get(y) ?? []), s]);
    }
    return [...map.entries()].sort((a, b) => b[0] - a[0]);
  }, [swims, bySeason]);

  const cards = (list: SwimCardSwim[]) => byCard(list).map((g) => (
    <SwimmerSwimCard key={cardKey(g[0])} swims={g} swimmerId={swimmerId} countLabel={countLabel} right={right} />
  ));

  if (seasons == null) return <div className="deep-kpi-pop__list">{cards(swims)}</div>;
  return (
    <>
      {seasons.map(([season, list]) => (
        <div key={season} className="deep-history-season">
          <div className="deep-history-season__label">{seasonLabel(season)}</div>
          <div className="deep-kpi-pop__list">{cards(list)}</div>
        </div>
      ))}
    </>
  );
}
