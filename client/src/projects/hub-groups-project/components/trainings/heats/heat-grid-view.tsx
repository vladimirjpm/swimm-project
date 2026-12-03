import React from 'react';
import UI_DiveBadge from '../../../../components/mix/dive-badge/dive-badge';
import UI_SwimTime from '../../../../components/mix/swim-time/swim-time';
import type { RaceTime, TrainingRace, TrainingRaceCell } from '../../../types';
import { cellLabel, heatLabel } from './heat-grid';
import { strokeLabel } from './race-times';
import { raceRows } from './race-view';

/**
 * Сетка заплывов на чтение (потоки занятия, этап 3): строки — заплывы, последний (самый быстрый)
 * сверху, столбцы — дорожки потока, в клетке имя; своя клетка выделена. Имена скрыты у группы
 * («Who's coming: coach») — занятая клетка без имени. Участнику данные даёт `lane_view.races` ответа
 * занятия (только опубликованный план). Рассадку тренеру рисует редактор — `heat-grid-editor.tsx`.
 *
 * Времена (этап 4): `timeOf` задан — под именем время пловца на выбранном старте (`UI_SwimTime`,
 * тренировочный замер без `quality`), стиль, если не вольный, и метка прыжка. `onCell` задан — занятая
 * клетка нажимается: так тренер в режиме «Times» открывает ввод времён её пловца.
 */
function HeatGridView({ race, desktop, timeOf, onCell }: {
  race: TrainingRace;
  desktop: boolean;
  /** Время пловца клетки на выбранном старте; null — не введено. Не задано — сетка без времён. */
  timeOf?: (cell: TrainingRaceCell) => RaceTime | null;
  /** Тап по занятой клетке (тренер: ввод времён). */
  onCell?: (cell: TrainingRaceCell) => void;
}) {
  const columns = `${desktop ? 92 : 56}px repeat(${race.lanes.length}, minmax(${desktop ? 88 : 60}px, 1fr))`;
  const withTimes = timeOf != null;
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
            {row.cells.map((cell, i) => {
              const laneNo = race.lanes[i];
              const time = cell && timeOf ? timeOf(cell) : null;
              const style: React.CSSProperties = cell?.is_me
                ? { border: '2px solid var(--deep-accent)', background: 'var(--deep-accent-chip)' }
                : { border: `1px ${cell ? 'solid' : 'dashed'} var(--deep-pool-border)`, background: cell ? 'var(--deep-card-bg)' : undefined };
              const body = cell && (
                <>
                  <span
                    dir="auto"
                    className="min-w-0 max-w-full truncate text-[12px] font-extrabold"
                    style={{ color: cell.is_me ? 'var(--deep-accent)' : cell.name ? 'var(--deep-text)' : 'var(--t-text-3)' }}
                    title={cell.name ?? undefined}
                  >
                    {cell.name ? <bdi>{cell.name}</bdi> : '•'}
                  </span>
                  {withTimes && (time ? (
                    <span className="flex max-w-full flex-wrap items-center justify-center gap-x-1 gap-y-0.5">
                      <UI_SwimTime time={time.time} className="hp-mono text-[12px] font-extrabold" />
                      {time.style !== 'freestyle' && (
                        <span className="text-[10px] font-bold" style={{ color: 'var(--t-text-3)' }}>{strokeLabel(time.style)}</span>
                      )}
                      {time.dive && <UI_DiveBadge />}
                    </span>
                  ) : (
                    <span className="hp-mono text-[12px] font-bold" style={{ color: 'var(--t-text-3)' }} aria-label="No time">—</span>
                  ))}
                </>
              );
              const className = `flex min-w-0 flex-col items-center justify-center gap-0.5 rounded-[9px] px-1.5 text-center ${withTimes ? 'min-h-[48px] py-1' : 'min-h-[34px]'}`;
              return cell && onCell ? (
                <button
                  key={laneNo}
                  type="button"
                  role="cell"
                  onClick={() => onCell(cell)}
                  aria-label={`${cell.name ?? 'Swimmer'} — ${cellLabel(row.heatNo, laneNo)}${time ? `, ${time.time}` : ', no time yet'}`}
                  className={`${className} cursor-pointer`}
                  style={style}
                >
                  {body}
                </button>
              ) : (
                <div
                  key={laneNo}
                  role="cell"
                  aria-label={cell?.is_me ? `You — heat ${row.heatNo}, lane ${laneNo}` : undefined}
                  className={className}
                  style={style}
                >
                  {body}
                </div>
              );
            })}
          </div>
        ))}
      </div>
    </div>
  );
}

export default HeatGridView;
