import React from 'react';
import { DeepSheet } from '../../../components/deep/deep-sheet';
import PeriodChip from './period-chip';

/**
 * Оболочка попапа плитки: `DeepSheet` (шторка на телефоне, окно 560 на десктопе) с заголовком
 * «название + чип периода». Закрытие — ✕, подложка, Esc (всё в `DeepSheet`).
 */
export default function KpiSheet({ title, season, onClose, children }: {
  title: string;
  /** Сезон попапа; null — ∞. */
  season: number | null;
  onClose: () => void;
  children: React.ReactNode;
}) {
  return (
    <DeepSheet
      title={<span className="deep-kpi-pop__title">{title}<PeriodChip season={season} /></span>}
      onClose={onClose}
      width={560}
    >
      {children}
    </DeepSheet>
  );
}
