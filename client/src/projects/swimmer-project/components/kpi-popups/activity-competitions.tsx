import React from 'react';
import { seasonLabel, seasonOfIsoDate } from '../../../../utils/helpers/season-helper';
import type { SwimmerCompetition } from '../../use-swimmer-page';
import { CompetitionRow } from '../panels/season-panel';
import { PanelHead } from '../swimmer-panels';

const rowKey = (m: SwimmerCompetition) => `${m.eventId ?? 'c'}-${m.competitionId}`;

/** Блок Competitions попапа Activity: строки `CompetitionRow` (вариант `popup`); при ∞ — по сезонам. */
export default function ActivityCompetitions({ meets, swimmerId, career }: {
  meets: SwimmerCompetition[];
  swimmerId: number;
  /** ∞: группы по сезонам, как в табе Season. */
  career: boolean;
}) {
  const rows = (list: SwimmerCompetition[]) => (
    <div className="deep-list">
      {list.map((m) => <CompetitionRow key={rowKey(m)} meet={m} swimmerId={swimmerId} variant="popup" />)}
    </div>
  );

  let body: React.ReactNode;
  if (!career) body = rows(meets);
  else {
    const groups = new Map<number, SwimmerCompetition[]>();
    meets.forEach((m) => {
      const s = seasonOfIsoDate(m.date);
      groups.set(s, [...(groups.get(s) ?? []), m]);
    });
    body = [...groups.entries()].sort((a, b) => b[0] - a[0]).map(([season, list]) => (
      <div key={season} className="deep-history-season">
        <div className="deep-history-season__label">{seasonLabel(season)}</div>
        {rows(list)}
      </div>
    ));
  }

  return (
    <div>
      <PanelHead title="Competitions" />
      {body}
    </div>
  );
}
