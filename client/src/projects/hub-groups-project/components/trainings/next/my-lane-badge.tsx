import React from 'react';
import { levelColor, levelInk } from '../../level-color';
import type { MyLane } from './my-lane-label';

/**
 * Крупное «YOUR LANE 3» в шапке группы — на месте ряда имён идущих (Влад, 08.12.2026: «убери имена,
 * оставь Who's coming, вместо имён — Your lane крупно»). Рядом — уровень дорожки плашкой её цвета
 * (`levelColor`, как плашки людей в бассейне); дорожка без уровня — только номер.
 */
export function MyLaneBadge({ lane }: { lane: MyLane }) {
  const color = lane.level ? levelColor(lane.level) : null;
  return (
    <div className="flex flex-none items-center gap-2.5" aria-label={`Your lane ${lane.no}${lane.level ? `, ${lane.level.name}` : ''}`}>
      <span className="text-[10px] font-extrabold uppercase leading-[1.15] tracking-[.08em]" style={{ color: 'var(--deep-text-mute)' }}>
        Your
        <br />
        lane
      </span>
      <span className="hp-mono text-[34px] font-black leading-none" style={{ color: 'var(--deep-text)' }}>{lane.no}</span>
      {lane.level && color && (
        <span
          className="whitespace-nowrap rounded-full px-2.5 py-[3px] text-[12px] font-extrabold"
          style={{ background: color, color: levelInk(color) }}
        >
          {lane.level.name.toLowerCase()}
        </span>
      )}
    </div>
  );
}
