import React from 'react';
import UI_MedalIcon from '../mix/medal-icon/medal-icon';
import { isMedal } from './swim-marks';
import type { SwimCardSwim } from './swim-card-swim';

/**
 * Место — кружок `UI_MedalIcon`. Медальная заливка только там, где медаль вручали
 * (`isMedal`); иначе `icon-noplace` — номер без кружка: место 1 в предварительном или в
 * «כללי» золотым кружком показало бы медаль, которой не было. Места нет (DNS / DQ, снятые) —
 * прочерк.
 */
export default function UI_SwimPlaceMark({ swim, size }: { swim: SwimCardSwim; size: 'medal-32' | 'medal-40' }) {
  if (swim.place == null) {
    return <span className="text-[15px] font-black leading-none text-[var(--t-text-3)]" title="No place">—</span>;
  }
  const medalPlace = isMedal(swim);
  return (
    <UI_MedalIcon
      place={String(swim.place)}
      styleType={medalPlace ? 'icon-place' : 'icon-noplace'}
      styleSize={size}
      title={medalPlace ? `Place ${swim.place} · medal` : `Place ${swim.place}`}
    />
  );
}
