import React from 'react';
import type { RaceStart } from '../../../types';
import { startLabel } from './race-times';

/**
 * Выбор старта над сеткой заплывов (потоки занятия, этап 4): «1 · 100 m», «2 · 100 m», «3 · 50 m»…
 * Сетка — рассадка, а плывут по ней несколько стартов подряд; в клетках видно время выбранного.
 * Общий для тренера (режим Times редактора) и участника (блок «Races» прошедшего занятия); `tone`
 * красит выбранный: тренерский экран — `coach`, экран участника — `accent`.
 */
function RaceStartTabs({ starts, selected, onSelect, tone = 'accent', desktop }: {
  starts: readonly RaceStart[];
  /** Номер выбранного старта (`RaceStart.no`). */
  selected: number;
  onSelect: (no: number) => void;
  tone?: 'accent' | 'coach';
  desktop: boolean;
}) {
  const ink = tone === 'coach' ? 'var(--deep-ow)' : 'var(--deep-accent)';
  const border = tone === 'coach' ? 'var(--deep-ow-border)' : 'var(--deep-accent-border)';
  const fill = tone === 'coach' ? 'var(--deep-ow-chip)' : 'var(--deep-accent-chip)';
  return (
    <div className="flex min-w-0 flex-wrap gap-1.5" role="tablist" aria-label="Start">
      {starts.map((start) => {
        const on = start.no === selected;
        return (
          <button
            key={start.no}
            type="button"
            role="tab"
            aria-selected={on}
            onClick={() => onSelect(start.no)}
            className={`hp-mono flex-none cursor-pointer rounded-full border px-3 text-[12px] font-extrabold ${desktop ? 'h-[32px]' : 'h-[40px]'}`}
            style={on
              ? { borderColor: border, background: fill, color: ink }
              : { borderColor: 'var(--deep-card-border)', background: 'transparent', color: 'var(--t-text-2)' }}
          >
            {startLabel(start)}
          </button>
        );
      })}
    </div>
  );
}

export default RaceStartTabs;
