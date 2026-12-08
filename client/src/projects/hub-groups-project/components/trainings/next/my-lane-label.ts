import type { TrainingLaneView } from '../../../types';
import { ownLaneNo } from './lane-preview';

/**
 * Подпись своей дорожки для шапки группы — «3 · intermediate» (Влад, 08.12.2026: «если я отметил,
 * что иду, — покажи дорожку»). Дорожка — та, где зритель стоит в `lane_view` (`is_me`): по
 * опубликованному плану тренера или по раскладке на лету. Не стоит ни на одной (план без него,
 * дорожек не знаем — «вода», вида нет) — null. Тесты — `my-lane-label.test.mjs`.
 */
export function myLaneLabel(view: TrainingLaneView | null | undefined): string | null {
  if (!view || view.source === 'water') return null;
  const no = ownLaneNo(view.lanes);
  if (no == null) return null;
  const level = view.lanes.find((l) => l.lane_no === no)?.level?.name;
  return level ? `${no} · ${level.toLowerCase()}` : String(no);
}
