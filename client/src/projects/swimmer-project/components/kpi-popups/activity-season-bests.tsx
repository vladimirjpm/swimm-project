import React from 'react';
import UI_SwimmStyleIcon from '../../../components/mix/swimm-style-icon/swimm-style-icon';
import UI_SwimTime, { swimFlaggedRowProps } from '../../../components/mix/swim-time/swim-time';
import UI_SeasonBestBadge from '../../../components/mix/season-best-badge/season-best-badge';
import UI_SwimLink from '../../../components/swim-card/swim-link';
import { courseShortLabel } from '../../../../utils/helpers/course';
import { routes } from '../../../../utils/routes';
import type { SwimmerBestTime } from '../../use-swimmer-page';
import { PanelHead } from '../swimmer-panels';
import SeasonGroups, { type SeasonGroup } from './season-groups';

/**
 * Блок Season bests попапа Activity: дисциплины, где пловец первый среди сверстников
 * (`holdsSeasonBest`), за ВЫБРАННЫЙ ПЕРИОД: при сезоне — один список, при ∞ — группы по
 * сезонам (`/season-best-titles`). Строки — лучшие времена того же сезона, по одной на дисциплину.
 */
export default function ActivitySeasonBests({ groups, hint, swimmerId }: {
  groups: SeasonGroup<SwimmerBestTime>[];
  /** Метка периода («2025/26» либо «all time»). */
  hint: string;
  swimmerId: number;
}) {
  return (
    <div>
      <PanelHead title="Season bests" hint={hint} />
      <SeasonGroups
        groups={groups}
        renderRow={(r) => {
          const flagged = swimFlaggedRowProps(r.quality);
          const plate = (
            <UI_SwimmStyleIcon
              styleName={r.stroke ?? ''}
              styleLen={r.distance}
              styleType="icon-len"
              lenPlacement="below"
              iconSize={40}
              lenSize={10}
              className="src-activity-season-bests mmc-plate"
            />
          );
          return (
            <div
              key={r.disciplineKey}
              {...flagged}
              className={`deep-kpi-pop__line${flagged.className ? ` ${flagged.className}` : ''}`}
            >
              <UI_SeasonBestBadge />
              <UI_SwimLink
                href={routes.competitionSwims(r.competition.id, { swimmerId, resultId: r.resultId })}
                discipline={`${r.distance}m ${r.stroke ?? ''}`}
              >
                {plate}
              </UI_SwimLink>
              <span className="deep-kpi-pop__time"><UI_SwimTime time={r.time ?? ''} quality={r.quality} /></span>
              <span className="deep-kpi-pop__pool">{courseShortLabel(r.poolType)}</span>
            </div>
          );
        }}
      />
    </div>
  );
}
