import React from 'react';
import UI_SwimmStyleIcon from '../../../components/mix/swimm-style-icon/swimm-style-icon';
import UI_SwimTime, { swimFlaggedRowProps } from '../../../components/mix/swim-time/swim-time';
import UI_RecordBadge from '../../../components/mix/record-badge/record-badge';
import UI_SwimLink from '../../../components/swim-card/swim-link';
import { courseShortLabel } from '../../../../utils/helpers/course';
import { routes } from '../../../../utils/routes';
import type { SwimmerRecordRow } from '../../use-swimmer-page';
import { PanelHead } from '../swimmer-panels';
import SeasonGroups, { type SeasonGroup } from './season-groups';

/**
 * Блок Records попапа Activity: официальные рекорды, где пловец записан держателем, за
 * ВЫБРАННЫЙ ПЕРИОД (docs/swimmer-achievements-tile.md): при сезоне — установленные в нём,
 * при ∞ — все, группами по сезону установления. `hint` — метка периода.
 */
export default function ActivityRecords({ groups, hint, swimmerId }: {
  groups: SeasonGroup<SwimmerRecordRow>[];
  hint: string;
  swimmerId: number;
}) {
  return (
    <div>
      <PanelHead title="Records" hint={hint} />
      <SeasonGroups
        groups={groups}
        renderRow={(r) => {
          const plate = (
            <UI_SwimmStyleIcon
              styleName={r.stroke}
              styleLen={r.distance}
              styleType="icon-len"
              lenPlacement="below"
              iconSize={40}
              lenSize={10}
              className="src-activity-records mmc-plate"
            />
          );
          const flagged = swimFlaggedRowProps(r.quality);
          return (
            <div
              key={`${r.regionCode}-${r.category}-${r.ageKey}-${r.gender}-${r.poolType}-${r.stroke}-${r.distance}`}
              {...flagged}
              className={`deep-kpi-pop__line${flagged.className ? ` ${flagged.className}` : ''}`}
            >
              <span aria-hidden="true">🏆</span>
              {r.meet
                ? (
                  <UI_SwimLink
                    href={routes.competitionSwims(r.meet.competitionId, { swimmerId, resultId: r.meet.resultId })}
                    discipline={`${r.distance}m ${r.stroke}`}
                  >
                    {plate}
                  </UI_SwimLink>
                )
                : plate}
              <span className="deep-kpi-pop__time"><UI_SwimTime time={r.time} quality={r.quality} /></span>
              <UI_RecordBadge kind={r.kind} scope={r.scope} />
              <span className="deep-kpi-pop__pool">{courseShortLabel(r.poolType)}</span>
            </div>
          );
        }}
      />
    </div>
  );
}
