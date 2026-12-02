import React from 'react';
import { cellKey, cellLabel, heatLabel, heatRows, type RaceGrid } from './heat-grid';

/**
 * Сетка заплывов в редакторе дорожек тренера (потоки занятия, этап 3; решение Влада 01.12.2026:
 * расставляет тренер руками, плюс «Auto-fill»). Строки — заплывы, последний (самый быстрый) сверху;
 * столбцы — дорожки потока; в клетке один пловец. Стоит вместо карточек дорожек этого потока.
 *
 * Только рисует: клетки, плашки и перенос даёт редактор (`group-lane-editor.tsx`), правила —
 * `heat-grid.ts`. Перенос без перетаскивания (телефон): тап по плашке выбирает пловца, тап по клетке
 * ставит его туда; тап по ПУСТОЙ клетке без выбранного — «кого сюда?»: клетка подсвечена, следующий
 * тап по плашке ставит её хозяина в эту клетку (ниже — «No heat yet», участники заплывов без клетки).
 * На десктопе плашку ещё и перетаскивают на клетку.
 */
function HeatGridEditor({
  grid, desktop, occupant, renderChip, selected, target, waiting, busy, canAutoFill, dragOver,
  onCell, onDropCell, onDragOverCell, onAutoFill, modeToggle, children,
}: {
  grid: RaceGrid;
  desktop: boolean;
  /** Переключатель «Arrange · Times» (этап 4) — в шапку, перед «Auto-fill». */
  modeToggle?: React.ReactNode;
  /** Кто стоит в клетке; null — пусто. */
  occupant: (laneNo: number, heatNo: number) => number | null;
  /** Плашка пловца редактора (выбор, перетаскивание, метки). */
  renderChip: (swimmerId: number) => React.ReactNode;
  /** Выбранный в редакторе пловец: тап по клетке поставит его туда. */
  selected: number | null;
  /** Пустая клетка, для которой тренер выбирает пловца («кого сюда?»). */
  target: { laneNo: number; heatNo: number } | null;
  /** Участники заплывов без клетки — «No heat yet». */
  waiting: number[];
  busy: boolean;
  canAutoFill: boolean;
  /** Ключ клетки, над которой держат перетаскиваемую плашку. */
  dragOver: string | null;
  /** Тап по клетке: пустой — всегда, занятой — только когда выбран другой пловец. */
  onCell: (laneNo: number, heatNo: number) => void;
  onDropCell: (laneNo: number, heatNo: number, swimmerId: number) => void;
  onDragOverCell: (key: string | null) => void;
  onAutoFill: () => void;
  /** Строка «Move … to» выбранного в сетке пловца. */
  children?: React.ReactNode;
}) {
  const laneRange = grid.lanes.length > 1 && grid.lanes[grid.lanes.length - 1] - grid.lanes[0] === grid.lanes.length - 1
    ? `lanes ${grid.lanes[0]}–${grid.lanes[grid.lanes.length - 1]}`
    : `lane${grid.lanes.length === 1 ? '' : 's'} ${grid.lanes.join(', ')}`;
  const placed = grid.lanes.reduce((n, laneNo) => n + heatRows(grid.heats).filter((h) => occupant(laneNo, h) != null).length, 0);
  const cellsTotal = grid.lanes.length * grid.heats;
  const columns = `${desktop ? 92 : 58}px repeat(${grid.lanes.length}, minmax(${desktop ? 96 : 64}px, 1fr))`;

  return (
    <section
      className="flex min-w-0 flex-col gap-2 rounded-[16px] border p-3"
      style={{ borderColor: 'var(--deep-ow-border)', background: 'var(--deep-pool-water)' }}
      aria-label={`Races · ${grid.label}`}
    >
      <header className="flex flex-wrap items-center gap-x-3 gap-y-1.5">
        <div className="min-w-0">
          <div className="text-[10px] font-extrabold uppercase tracking-[.07em]" style={{ color: 'var(--deep-ow)' }}>
            Races · <bdi>{grid.label}</bdi>
          </div>
          <div className="hp-mono text-[11px] font-bold" style={{ color: 'var(--t-text-3)' }}>
            {grid.heats} {grid.heats === 1 ? 'heat' : 'heats'} · {laneRange} · {placed} / {cellsTotal} placed
          </div>
        </div>
        {modeToggle && <span className="ml-auto flex-none">{modeToggle}</span>}
        <button
          type="button"
          onClick={onAutoFill}
          disabled={busy || !canAutoFill}
          title="Fill the grid by level and sub-level: the fastest in the last heat, middle lanes first. Pinned swimmers stay; swimmers who are not racing are skipped."
          className={`${modeToggle ? '' : 'ml-auto '}flex-none cursor-pointer rounded-[10px] border bg-transparent px-3 text-[12px] font-extrabold disabled:cursor-not-allowed disabled:opacity-40 ${desktop ? 'h-[36px]' : 'h-[40px]'}`}
          style={{ borderColor: 'var(--deep-ow-border)', color: 'var(--deep-ow)' }}
        >
          {busy ? 'Working…' : 'Auto-fill'}
        </button>
      </header>

      <div className="overflow-x-auto pb-1">
        <div className="grid items-stretch gap-1" style={{ gridTemplateColumns: columns }} role="table" aria-label={`Heats of ${grid.label}`}>
          <div role="row" className="contents">
            <span role="columnheader" />
            {grid.lanes.map((laneNo) => (
              <span
                key={laneNo}
                role="columnheader"
                className="hp-mono text-center text-[11px] font-extrabold"
                style={{ color: 'var(--deep-pool-label)' }}
              >
                Lane {laneNo}
              </span>
            ))}
          </div>
          {heatRows(grid.heats).map((heatNo) => (
            <div role="row" className="contents" key={heatNo}>
              <span
                role="rowheader"
                className="hp-mono flex items-center text-[10.5px] font-extrabold leading-tight"
                style={{ color: 'var(--deep-pool-label)' }}
              >
                {heatLabel(heatNo, grid.heats)}
              </span>
              {grid.lanes.map((laneNo) => {
                const id = occupant(laneNo, heatNo);
                const key = cellKey(laneNo, heatNo);
                const isTarget = target?.laneNo === laneNo && target.heatNo === heatNo;
                const takes = selected != null && selected !== id;
                return (
                  <div
                    key={laneNo}
                    role="cell"
                    data-heat-cell={key}
                    // Выбран другой пловец — тап по клетке (и по плашке в ней) ставит его сюда, а не выбирает хозяина.
                    onClickCapture={takes ? (e) => { e.stopPropagation(); e.preventDefault(); onCell(laneNo, heatNo); } : undefined}
                    onDragOver={desktop ? (e) => { e.preventDefault(); e.stopPropagation(); onDragOverCell(key); } : undefined}
                    onDragLeave={desktop ? () => onDragOverCell(null) : undefined}
                    onDrop={desktop ? (e) => {
                      e.preventDefault();
                      e.stopPropagation();
                      onDragOverCell(null);
                      const dragged = Number(e.dataTransfer.getData('text/plain'));
                      if (dragged) onDropCell(laneNo, heatNo, dragged);
                    } : undefined}
                    className="flex min-h-[40px] min-w-0 items-center justify-center rounded-[10px]"
                    style={{
                      border: `1px ${id == null ? 'dashed' : 'solid'} ${isTarget ? 'var(--deep-ow)' : 'var(--deep-pool-border)'}`,
                      background: isTarget ? 'var(--deep-ow-soft)' : undefined,
                      outline: dragOver === key ? '2px solid var(--deep-accent)' : undefined,
                      padding: 3,
                    }}
                  >
                    {id != null ? renderChip(id) : (
                      <button
                        type="button"
                        onClick={() => onCell(laneNo, heatNo)}
                        aria-label={`${cellLabel(heatNo, laneNo)} — empty${takes ? ', put the selected swimmer here' : ', choose a swimmer'}`}
                        aria-pressed={isTarget}
                        className="h-[30px] w-full cursor-pointer rounded-[8px] border-0 bg-transparent text-[14px] font-extrabold"
                        style={{ color: isTarget ? 'var(--deep-ow)' : 'var(--deep-pool-label)' }}
                      >
                        +
                      </button>
                    )}
                  </div>
                );
              })}
            </div>
          ))}
        </div>
      </div>

      <div className="flex min-w-0 flex-col gap-1.5">
        <div className="text-[11px] font-bold" style={{ color: target ? 'var(--deep-ow)' : 'var(--t-text-3)' }}>
          {target
            ? `Who swims ${cellLabel(target.heatNo, target.laneNo)}? Tap a swimmer — below or on any lane. Tap the cell again to cancel.`
            : waiting.length > 0
              ? `No heat yet · ${waiting.length} — tap a swimmer, then a cell${desktop ? ' (or drag)' : ''}.`
              : 'Everyone who is racing has a heat.'}
        </div>
        {waiting.length > 0 && <div className="flex flex-wrap gap-1.5">{waiting.map((id) => renderChip(id))}</div>}
      </div>
      {children}
    </section>
  );
}

export default HeatGridEditor;
