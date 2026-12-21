import React from 'react';
import { rootActions, useAppDispatch } from '../../../../store/store';
import { Enums } from '../../../../utils/interfaces/enums';
import type {
  ClubPointsRule, CompetitionMismatchNote,
} from '../../../results-main-project/components/competition-header/types';
import { clubPointsScaleLabel, isSwimmerPointsRule, unofficialScaleNote } from './club-points-scale-model';

/**
 * Кнопка «Points system» + короткая подпись шкалы («30-28-26 … top 24 · relays ×2») — одна
 * на оба экрана с клубными очками соревнования: карточку Top clubs (Overview) и таб Clubs
 * (решение Влада 29.11.2026). Кнопка открывает общий попап шкалы (`PopupType.clubPoints`).
 * Подпись — из данных правила (`club_points_rules` overview), чисел в коде нет. У
 * неофициального зачёта в подсказке и в попапе — что это наша шкала по умолчанию и откуда она.
 * Правил нет — не рисуется ничего: очки не начисляются.
 *
 * Бейдж «★ Differs from official — ours verified» живёт здесь же и открывает ТОТ ЖЕ попап:
 * бейдж утверждает «официальные очки неверны», а объяснение — в попапе, первым, над шкалой.
 * Раньше это была надпись с подсказкой «See Points system» — читателю надо было догадаться
 * нажать соседнюю кнопку, а на табе Clubs бейджа не было вовсе (Влад, 01.12.2026).
 */
interface Props {
  rules: ClubPointsRule[] | null | undefined;
  /** Объяснение расхождения с официальным зачётом (только при `club_points_verified == 'mismatch'`). */
  mismatchNote?: CompetitionMismatchNote | null;
  /** Зачёт неофициальный (чип «Unofficial») — шкалу выбрали мы. */
  unofficial?: boolean;
  /** Наши очки сверены и расходятся с официальными (`club_points_verified == 'mismatch'`) —
   *  рядом рисуется бейдж-кнопка «★ Differs from official», открывающая этот же попап. */
  officialMismatch?: boolean;
  /** Класс кнопки по месту (Overview — `ov2-card__link`). Без него — ссылка цветом акцента. */
  buttonClassName?: string;
}

export default function UI_ClubPointsScale({
  rules, mismatchNote = null, unofficial = false, officialMismatch = false, buttonClassName,
}: Props) {
  const dispatch = useAppDispatch();
  const label = clubPointsScaleLabel(rules);
  if (!rules || rules.length === 0 || !label) return null;

  const unofficialNote = unofficial ? unofficialScaleNote(rules) : null;

  // Сумма очков пловцов из протокола: шкалы нет — попап «Points system» показать нечего,
  // остаётся подпись способа (пояснение правила — в title и на чипе «Unofficial»).
  if (rules.length === 1 && isSwimmerPointsRule(rules[0])) {
    return (
      <span
        className="text-[11.5px] font-semibold"
        style={{ color: 'var(--theme-mode-text-muted)' }}
        title={unofficialNote ?? undefined}
      >
        {label}
      </span>
    );
  }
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
      {officialMismatch && (
        <button
          type="button"
          onClick={open}
          className="cursor-pointer rounded-full px-2 py-[2px] text-[11px] font-extrabold hover:underline"
          style={{
            background: 'color-mix(in srgb, #dc2626 14%, transparent)',
            color: '#dc2626',
            border: '1px solid color-mix(in srgb, #dc2626 30%, transparent)',
          }}
          title="The official standings contain an error. We checked the results by hand — the points shown here are correct. Click for details."
        >
          ★ Differs from official — ours verified
        </button>
      )}
    </span>
  );
}
