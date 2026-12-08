import type { LanePlanLevel, TrainingLaneView } from '../../../types';
import { ownLaneNo } from './lane-preview';

/** Своя дорожка зрителя: номер и уровень дорожки (нет уровня — null). */
export interface MyLane {
  no: number;
  level: LanePlanLevel | null;
}

/**
 * Своя дорожка для шапки группы — крупное «Your lane 3» (Влад, 08.12.2026: «если я отметил, что иду, —
 * покажи дорожку»; затем «убери имена, вместо них — Your lane крупно»). Дорожка — та, где зритель стоит
 * в `lane_view` (`is_me`): по опубликованному плану тренера или по раскладке на лету. Не стоит ни на
 * одной (план без него, дорожек не знаем — «вода», вида нет) — null. Тесты — `my-lane-label.test.mjs`.
 */
export function myLane(view: TrainingLaneView | null | undefined): MyLane | null {
  if (!view || view.source === 'water') return null;
  const no = ownLaneNo(view.lanes);
  if (no == null) return null;
  return { no, level: view.lanes.find((l) => l.lane_no === no)?.level ?? null };
}
