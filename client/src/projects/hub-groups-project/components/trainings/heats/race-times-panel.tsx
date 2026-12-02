import React, { useEffect, useMemo, useState } from 'react';
import type { TrainingRace, TrainingRaceCell } from '../../../types';
import { cellLabel, heatRows, type RaceGrid } from './heat-grid';
import HeatGridView from './heat-grid-view';
import RaceStartTabs from './race-start-tabs';
import RaceTimeSheet from './race-time-sheet';
import { enteredCount, indexTimes, nextCell, startsOfStream, timeOf } from './race-times';
import { useRaceTimes } from './use-race-times';

/**
 * Режим «Times» сетки заплывов тренера (потоки занятия, этап 4; решения Влада 02.12.2026): плашки не
 * двигаются, над сеткой — выбор старта, в клетке под именем — время пловца на этом старте, тап по
 * клетке — шторка ввода его времён (`race-time-sheet.tsx`). Стоит на месте `HeatGridEditor`, пока в
 * шапке сетки выбран «Times».
 *
 * Старты и времена — с сервера (`use-race-times.ts`): старты — строки сета потока «заплывы» с галочкой
 * «Timed» в СОХРАНЁННОМ workout, время принадлежит пловцу. Рассадка — черновик редактора (она
 * автосохраняется; пока запись идёт, сервер может ещё не знать новую клетку — тогда он откажет словами).
 * Времена ложатся во времена тренировки группы и видны ей сразу — отдельной публикации нет.
 */
function RaceTimesPanel({
  groupId, planKey, grid, desktop, occupant, nameOf, fullNameOf, modeToggle, reloadKey,
}: {
  groupId: number;
  planKey: string;
  grid: RaceGrid;
  desktop: boolean;
  /** Кто стоит в клетке по черновику редактора; null — пусто. */
  occupant: (laneNo: number, heatNo: number) => number | null;
  /** Короткая подпись плашки (как в режиме Arrange) и полное имя для шторки. */
  nameOf: (swimmerId: number) => string;
  fullNameOf: (swimmerId: number) => string;
  /** Переключатель «Arrange · Times» — в шапку. */
  modeToggle: React.ReactNode;
  /** Меняется, когда редактор сохранил план или workout, — перечитать старты. */
  reloadKey: string;
}) {
  const state = useRaceTimes(groupId, planKey);
  const { reload } = state;
  const [startNo, setStartNo] = useState(1);
  const [open, setOpen] = useState<{ laneNo: number; heatNo: number } | null>(null);

  // Первый показ читает сам хук; дальше — когда редактор что-то сохранил (галочка «Timed», рассадка).
  const [loadedWith, setLoadedWith] = useState(reloadKey);
  useEffect(() => {
    if (loadedWith === reloadKey) return;
    setLoadedWith(reloadKey);
    reload();
  }, [reloadKey, loadedWith, reload]);

  const starts = useMemo(() => startsOfStream(state.data, grid.key), [state.data, grid.key]);
  const index = useMemo(() => indexTimes(state.data), [state.data]);
  const start = starts.find((s) => s.no === startNo) ?? starts[0] ?? null;

  const race: TrainingRace = useMemo(() => {
    const cells: TrainingRaceCell[] = [];
    heatRows(grid.heats).forEach((heatNo) => grid.lanes.forEach((laneNo) => {
      const id = occupant(laneNo, heatNo);
      if (id != null) cells.push({ heat_no: heatNo, lane_no: laneNo, swimmer_id: id, name: nameOf(id), is_me: false });
    }));
    return { key: grid.key, title: grid.label, heats: grid.heats, lanes: grid.lanes, cells };
  }, [grid, occupant, nameOf]);

  const swimmerIds = race.cells.map((c) => c.swimmer_id).filter((id): id is number => id != null);
  const canEnter = !!state.data?.can_enter && starts.length > 0;
  const openId = open ? occupant(open.laneNo, open.heatNo) : null;
  const next = open ? nextCell(grid.lanes, grid.heats, occupant, open.laneNo, open.heatNo) : null;

  const status = state.loading && !state.data ? 'Loading the times…'
    : state.error ? state.error
      : !state.data ? 'Save the lane plan first — the times belong to its session.'
        : starts.length === 0 ? 'No timed starts yet. Open Workout and tick “Timed” on the races set — each of its lines becomes a start.'
          : state.data.blocked ? state.data.blocked
            : `Start ${start ? start.no : 1}: ${enteredCount(index, swimmerIds, start)} / ${swimmerIds.length} entered. Tap a swimmer to enter the times — the group sees them right away in Sets & times.`;

  return (
    <section
      className="flex min-w-0 flex-col gap-2 rounded-[16px] border p-3"
      style={{ borderColor: 'var(--deep-ow-border)', background: 'var(--deep-pool-water)' }}
      aria-label={`Race times · ${grid.label}`}
    >
      <header className="flex flex-wrap items-center gap-x-3 gap-y-1.5">
        <div className="min-w-0">
          <div className="text-[10px] font-extrabold uppercase tracking-[.07em]" style={{ color: 'var(--deep-ow)' }}>
            Races · <bdi>{grid.label}</bdi>
          </div>
          <div className="hp-mono text-[11px] font-bold" style={{ color: 'var(--t-text-3)' }}>
            {starts.length} {starts.length === 1 ? 'start' : 'starts'} · {grid.heats} {grid.heats === 1 ? 'heat' : 'heats'}
          </div>
        </div>
        <span className="ml-auto flex-none">{modeToggle}</span>
      </header>

      {starts.length > 0 && start && (
        <RaceStartTabs starts={starts} selected={start.no} onSelect={setStartNo} tone="coach" desktop={desktop} />
      )}

      <HeatGridView
        race={race}
        desktop={desktop}
        timeOf={starts.length > 0 ? (cell) => timeOf(index, cell.swimmer_id, start) : undefined}
        onCell={canEnter ? (cell) => setOpen({ laneNo: cell.lane_no, heatNo: cell.heat_no }) : undefined}
      />

      <div
        className="text-[11px] font-bold"
        style={{ color: state.error ? 'var(--deep-danger)' : 'var(--t-text-3)' }}
        role={state.error ? 'alert' : undefined}
      >
        {status}
      </div>

      {open && openId != null && start && (
        <RaceTimeSheet
          key={`${openId}:${open.laneNo}:${open.heatNo}`}
          name={fullNameOf(openId)}
          place={cellLabel(open.heatNo, open.laneNo)}
          swimmerId={openId}
          starts={starts}
          index={index}
          focusNo={start.no}
          hasNext={next != null}
          onSave={(entries) => state.save(openId, entries)}
          onNext={() => setOpen(next)}
          onClose={() => setOpen(null)}
        />
      )}
    </section>
  );
}

export default RaceTimesPanel;
