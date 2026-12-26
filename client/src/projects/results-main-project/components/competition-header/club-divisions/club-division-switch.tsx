import React from 'react';
import UI_ThemeChip from '../../../../components/mix/theme-chip/theme-chip';
import { DIVISION_OPTIONS, type ClubDivision } from './club-division-model';

// Ряд «All · Youth · Adults» — у чемпионата с двумя клубными зачётами (`club_divisions`
// overview). Один компонент на табе Clubs и в карточке Top clubs; у остальных соревнований
// вызывающий его не рисует.

interface Props {
  value: ClubDivision;
  onChange(division: ClubDivision): void;
  className?: string;
}

export default function ClubDivisionSwitch({ value, onChange, className = 'mb-3' }: Props) {
  return (
    <div role="tablist" aria-label="Club standings: youth or adults" className={`flex flex-wrap items-center gap-1.5 ${className}`}>
      {DIVISION_OPTIONS.map((o) => (
        <UI_ThemeChip key={o.key} active={value === o.key} title={o.title} onClick={() => onChange(o.key)}>
          {o.label}
        </UI_ThemeChip>
      ))}
    </div>
  );
}
