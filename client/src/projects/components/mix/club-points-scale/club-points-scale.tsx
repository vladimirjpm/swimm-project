import React from 'react';
import { rootActions, useAppDispatch } from '../../../../store/store';
import { Enums } from '../../../../utils/interfaces/enums';
import type {
  ClubPointsRule, CompetitionMismatchNote,
} from '../../../results-main-project/components/competition-header/types';
import { clubPointsScaleLabel, unofficialScaleNote } from './club-points-scale-model';

/**
 * Кнопка «Points system» + короткая подпись шкалы («30-28-26 … top 24 · relays ×2») — одна
 * на оба экрана с клубными очками соревнования: карточку Top clubs (Overview) и таб Clubs
 * (решение Влада 29.11.2026). Кнопка открывает общий попап шкалы (`PopupType.clubPoints`).
 * Подпись — из данных правила (`club_points_rules` overview), чисел в коде нет. У
 * неофициального зачёта в подсказке и в попапе — что это наша шкала по умолчанию и откуда она.
 * Правил нет — не рисуется ничего: очки не начисляются.
 */
interface Props {
  rules: ClubPointsRule[] | null | undefined;
  /** Объяснение расхождения с официальным зачётом (только при `club_points_verified == 'mismatch'`). */
  mismatchNote?: CompetitionMismatchNote | null;
  /** Зачёт неофициальный (чип «Unofficial») — шкалу выбрали мы. */
  unofficial?: boolean;
  /** Класс кнопки по месту (Overview — `ov2-card__link`). Без него — ссылка цветом акцента. */
  buttonClassName?: string;
}

export default function UI_ClubPointsScale({ rules, mismatchNote = null, unofficial = false, buttonClassName }: Props) {
  const dispatch = useAppDispatch();
  const label = clubPointsScaleLabel(rules);
  if (!rules || rules.length === 0 || !label) return null;

  const unofficialNote = unofficial ? unofficialScaleNote(rules) : null;
  const open = () =>
    dispatch(rootActions.updateState({
      isPopup: true,
      popUpType: Enums.PopupType.clubPoints,
      popUpObj: { rules, mismatchNote, unofficialNote },
    }));

  return (
    <span className="inline-flex flex-wrap items-baseline gap-x-1.5">
      <button
        type="button"
        onClick={open}
        className={buttonClassName ?? 'cursor-pointer bg-transparent p-0 text-[12px] font-extrabold hover:underline'}
        style={buttonClassName ? undefined : { color: 'var(--theme-mode-accent-on-surface)' }}
        title="How club points are scored"
      >
        Points system
      </button>
      <span
        className="whitespace-nowrap text-[11.5px] font-semibold"
        style={{ color: 'var(--theme-mode-text-muted)' }}
        title={unofficialNote ?? 'Club points per place'}
      >
        {label}
      </span>
    </span>
  );
}
