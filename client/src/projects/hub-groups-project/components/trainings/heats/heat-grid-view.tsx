import React from 'react';
import type { TrainingRace } from '../../../types';
import { heatLabel } from './heat-grid';
import { raceRows } from './race-view';

/**
 * Сетка заплывов на чтение — участнику (потоки занятия, этап 3): строки — заплывы, последний (самый
 * быстрый) сверху, столбцы — дорожки потока, в клетке имя; своя клетка выделена. Имена скрыты у
 * группы («Who's coming: coach») — занятая клетка без имени. Данные — `lane_view.races` ответа
 * занятия (только опубликованный план). Тренеру сетку рисует редактор — `heat-grid-editor.tsx`.
 */
function HeatGridView({ race, desktop }: { race: TrainingRace; desktop: boolean }) {
  const columns = `${desktop ? 92 : 56}px repeat(${race.lanes.length}, minmax(${desktop ? 88 : 60}px, 1fr))`;
  return (
    <div className="overflow-x-auto pb-1">
      <div
        className="grid items-stretch gap-1"
        style={{ gridTemplateColumns: columns }}
        role="table"
        aria-label={`Heats · ${race.title?.trim() || 'Races'}`}
      >
        <div role="row" className="contents">
          <span role="columnheader" />
          {race.lanes.map((laneNo) => (
            <span
              key={laneNo}
              role="columnheader"
              className="hp-mono text-center text-[10.5px] font-extrabold"
              style={{ color: 'var(--deep-pool-label)' }}
            >
              Lane {laneNo}
            </span>
          ))}
        </div>
        {raceRows(race).map((row) => (
          <div role="row" className="contents" key={row.heatNo}>
            <span
              role="rowheader"
              className="hp-mono flex items-center text-[10.5px] font-extrabold leading-tight"
              style={{ color: 'var(--deep-pool-label)' }}
            >
              {heatLabel(row.heatNo, race.heats)}
            </span>
            {row.cells.map((cell, i) => (
              <div
                key={race.lanes[i]}
                role="cell"
                aria-label={cell?.is_me ? `You — heat ${row.heatNo}, lane ${race.lanes[i]}` : undefined}
                className="flex min-h-[34px] min-w-0 items-center justify-center rounded-[9px] px-1.5 text-center"
                style={cell?.is_me
                  ? { border: '2px solid var(--deep-accent)', background: 'var(--deep-accent-chip)' }
                  : { border: `1px ${cell ? 'solid' : 'dashed'} var(--deep-pool-border)`, background: cell ? 'var(--deep-card-bg)' : undefined }}
              >
                {cell && (
                  <span
                    dir="auto"
                    className="min-w-0 truncate text-[12px] font-extrabold"
                    style={{ color: cell.is_me ? 'var(--deep-accent)' : cell.name ? 'var(--deep-text)' : 'var(--t-text-3)' }}
                    title={cell.name ?? undefined}
                  >
                    {cell.name ? <bdi>{cell.name}</bdi> : '•'}
                  </span>
                )}
              </div>
            ))}
          </div>
        ))}
      </div>
    </div>
  );
}

export default HeatGridView;
