import React from 'react';
import UI_NormativeLevelIcon from '../../../components/mix/normative-level-icon/normative-level-icon';
import { seasonOfIsoDate } from '../../../../utils/helpers/season-helper';
import { useSwimmerSwims } from '../../use-swimmer-page';
import { PanelEmpty } from '../swimmer-panels';
import type { HeroLevel } from '../swimmer-hero';
import KpiSheet from './kpi-sheet';
import SwimmerSwimCard from './swimmer-swim-card';

const hasLevel = (l: HeroLevel | null): l is HeroLevel =>
  !!l && l.currentLevel !== 'none' && l.currentLevel !== '—';

/**
 * Попап плитки Level (хендофф §5): одна карточка с заплывом, давшим разряд, справа — дуга
 * разряда (у мастерс под ней полоска возрастной группы). Заплыв — тот же, по которому плитка
 * считает разряд (`level.swim.resultId`); карточке нужна полная строка, поэтому берём её из
 * `/swims` того же сезона по `resultId`, а не собираем из неполных данных.
 */
export default function LevelPopup({ swimmerId, season, level, pending, onClose }: {
  swimmerId: number;
  season: number | null;
  level: HeroLevel | null;
  /** Разряд плитки ещё не относится к выбранному сезону (данные грузятся) — показываем загрузку. */
  pending: boolean;
  onClose: () => void;
}) {
  const has = !pending && hasLevel(level);
  // Берём сезон САМОГО заплыва, а не всю карьеру: строка нужна одна (при ∞ карьера — сотни).
  const swimSeason = has && level.swim.date ? seasonOfIsoDate(level.swim.date) : season;
  const state = useSwimmerSwims(swimmerId, swimSeason, false, has);
  const swim = has && !state.stale
    ? state.data?.swims.find((s) => s.result_id === level.swim.resultId) ?? null
    : null;

  let body: React.ReactNode;
  if (pending) body = <PanelEmpty>Loading…</PanelEmpty>;
  else if (!has) body = <PanelEmpty>{season == null ? 'No level yet.' : 'No level in this season yet.'}</PanelEmpty>;
  else if (state.error) body = <PanelEmpty>Could not load this swim.</PanelEmpty>;
  else if (state.loading || state.stale || state.data == null) body = <PanelEmpty>Loading…</PanelEmpty>;
  else if (swim == null) body = <PanelEmpty>The swim behind this level could not be found.</PanelEmpty>;
  else {
    body = (
      <SwimmerSwimCard
        swims={[swim]}
        swimmerId={swimmerId}
        countLabel={(n) => `${n} ${n === 1 ? 'swim' : 'swims'}`}
        right={() => (
          <span className="deep-kpi-pop__gauge">
            <UI_NormativeLevelIcon
              levelName={level.currentLevel}
              styleType="gauge"
              styleSize="size-2"
              isMasters={!!level.normativeAgeGroup}
              normativeAgeGroup={level.normativeAgeGroup}
              progressPercent={level.progressToNextLevel}
              showProgress
              disableClick
            />
          </span>
        )}
      />
    );
  }

  return <KpiSheet title="Level" season={season} onClose={onClose}>{body}</KpiSheet>;
}
