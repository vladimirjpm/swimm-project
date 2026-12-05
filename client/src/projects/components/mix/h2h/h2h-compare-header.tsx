import React from 'react';
import './h2h.css';
import UI_H2HMiniCard from './h2h-mini-card';
import UI_H2HStatRow from './h2h-stat-row';
import UI_H2HMedalTriple from './h2h-medal-triple';
import UI_H2HSwap from './h2h-swap';
import UI_H2HRecordCounts from './h2h-record-counts';
import type { H2HMedals, H2HRecordCounts, H2HSwimmer, H2HWinner } from './h2h.types';

/**
 * Шапка сравнения (макет 1b, §1–2): две зеркальные мини-карточки со счётом между ними,
 * ниже — три строки статов на той же сетке, отбитые линиями.
 *
 * Счёт «3–2» — это НЕ очные встречи: он говорит, на скольких общих парах «дистанция ×
 * бассейн» чьё лучшее время быстрее. Подпись под ним обязана это сказать вслух.
 */
export interface H2HSide {
  swimmer: H2HSwimmer;
  seasonBests: number;
  medals: H2HMedals;
  bestPoints: number;
  /** Рекорды по классам — ВСЕГДА за карьеру: у записи справочника нет сезона. */
  records?: H2HRecordCounts;
  /** null — избранное недоступно (гость): сердечко не рисуется. */
  isFavorite?: boolean | null;
  onToggleFavorite?: () => void;
  /** Лимит избранного выбран: пустое сердечко погашено, это подсказка к нему. */
  favoriteBlockedHint?: string | null;
  /** Выбрать другого на эту сторону; не задан — сменить нельзя (в табе левый это хозяин профиля). */
  onSelect?: (() => void) | null;
  /**
   * Эту сторону заменит следующий выбор в пикере. Рамка нужна и в ПОЛНОЙ шапке, а не
   * только в ряду пустых слотов: когда выбраны оба, подпись «choosing the left swimmer»
   * стоит отдельно от карточек, и без рамки связь приходилось вычитывать из текста.
   */
  active?: boolean;
}

interface Props {
  left: H2HSide;
  right: H2HSide;
  leftFaster: number;
  rightFaster: number;
  ties: number;
  /**
   * Подпись строки season bests. В режиме ∞ места посчитаны за ВИТРИННЫЙ сезон, а не за
   * карьеру, и подпись обязана это сказать — иначе цифра читается как «за всё время».
   */
  seasonBestsLabel?: string;
  /** Поменять стороны местами; не задан — кнопки нет. */
  onSwap?: () => void;
}

const EMPTY_RECORDS: H2HRecordCounts = { national: 0, age: 0, masters: 0 };

/** Есть ли что показывать в строке рекордов. */
const recordsTotal = (r?: H2HRecordCounts) =>
  (r?.national ?? 0) + (r?.age ?? 0) + (r?.masters ?? 0);

/** Победитель строки: больше — лучше; равенство подсветки не даёт. */
const winnerOf = (left: number, right: number): H2HWinner =>
  left === right ? null : (left > right ? 'left' : 'right');

/** Мастерский класс показываем обеим сторонам или никому: ряд симметричный. */
const anyMasters = (a?: H2HRecordCounts, b?: H2HRecordCounts) =>
  (a?.masters ?? 0) + (b?.masters ?? 0) > 0;

const UI_H2HCompareHeader: React.FC<Props> = ({
  left, right, leftFaster, rightFaster, ties, seasonBestsLabel = 'season bests', onSwap,
}) => (
  <div className="h2h-compare">
    <div className="h2h-row">
      <UI_H2HMiniCard
        swimmer={left.swimmer}
        align="left"
        isFavorite={left.isFavorite ?? null}
        onToggleFavorite={left.onToggleFavorite}
        favoriteBlockedHint={left.favoriteBlockedHint ?? null}
        onSelect={left.onSelect ?? null}
        active={left.active}
      />
      <div className="h2h-score">
        <div className="h2h-score__value">{leftFaster}–{rightFaster}</div>
        <div className="h2h-score__cap">faster times{ties > 0 ? ` · ${ties} tied` : ''}</div>
        <UI_H2HSwap onSwap={onSwap} />
      </div>
      <UI_H2HMiniCard
        swimmer={right.swimmer}
        align="right"
        isFavorite={right.isFavorite ?? null}
        onToggleFavorite={right.onToggleFavorite}
        favoriteBlockedHint={right.favoriteBlockedHint ?? null}
        onSelect={right.onSelect ?? null}
        active={right.active}
      />
    </div>

    <div className="h2h-stats">
      <UI_H2HStatRow
        label={seasonBestsLabel}
        left={left.seasonBests}
        right={right.seasonBests}
        winner={winnerOf(left.seasonBests, right.seasonBests)}
      />
      {/* Рекорды — три класса в ряд (хендофф §5), и только когда они есть хотя бы у
          одного: пустой ряд из нулей ничего не сообщает, а место в шапке дорогое.
          Подпись «all time» обязательна: соседняя строка посчитана за сезон. */}
      {recordsTotal(left.records) + recordsTotal(right.records) > 0 && (
        <UI_H2HStatRow
          label="records · all time"
          left={<UI_H2HRecordCounts counts={left.records ?? EMPTY_RECORDS} align="left" showMasters={anyMasters(left.records, right.records)} />}
          right={<UI_H2HRecordCounts counts={right.records ?? EMPTY_RECORDS} align="right" showMasters={anyMasters(left.records, right.records)} />}
          raw
        />
      )}

      <UI_H2HStatRow
        label="medals"
        left={<UI_H2HMedalTriple medals={left.medals} />}
        right={<UI_H2HMedalTriple medals={right.medals} />}
        raw
      />
      <UI_H2HStatRow
        label="best FINA pts"
        left={left.bestPoints}
        right={right.bestPoints}
        winner={winnerOf(left.bestPoints, right.bestPoints)}
      />
    </div>
  </div>
);

export default UI_H2HCompareHeader;
