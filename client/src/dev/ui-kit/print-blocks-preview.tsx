/**
 * Стенд вида печати `blocks` (хендофф дизайнера 14.12.2026, §5): лист на фикстурах стенда листа кубов
 * (`NUMBERS_FIXTURES`, те же тренировки, что в макетах) в масштабе 0.5 и подпись подгонки; `Open print dialog`
 * — НАСТОЯЩЕЕ окно печати с прод-реестром `PRINT_VIEWS`, открытое на выбранном виде (Blocks / Blocks apart), — с него снимается PDF.
 * `scale=1` — лист без уменьшения (для снимка экрана).
 */
import React, { useMemo, useState } from 'react';
import { workoutForLevel } from '../../projects/hub-groups-project/components/trainings/workout/workout-for-level';
import type { PrintSheetFit, WorkoutPrintSource } from '../../projects/hub-groups-project/components/trainings/workout/print/print-types';
import { BlocksMainApartSheet } from '../../projects/hub-groups-project/components/trainings/workout/print/views/blocks-main-apart-view';
import { BlocksSheet } from '../../projects/hub-groups-project/components/trainings/workout/print/views/blocks-view';
import { WorkoutPrintDialog } from '../../projects/hub-groups-project/components/trainings/workout/print/workout-print-dialog';
import { FIXTURE_GROUP, FIXTURE_LEVEL, FIXTURE_LEVEL_ID } from './print-fixtures';
import { NUMBERS_FIXTURES } from './print-numbers-preview';

export const BLOCKS_FIXTURES = NUMBERS_FIXTURES;

type BlocksStandView = 'blocks' | 'blocks-main-apart';

/** Начальный вид — из hash `…&p.view=blocks-main-apart` (для снимков), иначе `blocks`; переключатель — рядом с кнопкой. */
const initialView = (): BlocksStandView =>
  /[?&]p\.view=blocks-main-apart\b/.test(window.location.hash) ? 'blocks-main-apart' : 'blocks';

const PrintBlocksPreview: React.FC<{ fixture: string; scale: string }> = ({ fixture, scale }) => {
  const [open, setOpen] = useState(false);
  const [view, setView] = useState<BlocksStandView>(initialView);
  const [fit, setFit] = useState<PrintSheetFit | null>(null);
  const fx = BLOCKS_FIXTURES[fixture] ?? BLOCKS_FIXTURES['mid-main'];
  const source = useMemo<WorkoutPrintSource>(
    () => ({
      workout: workoutForLevel(fx.workout, FIXTURE_LEVEL_ID) ?? { sets: [] },
      levelId: FIXTURE_LEVEL_ID,
      level: fx.level ?? FIXTURE_LEVEL,
      groupName: fx.group ?? FIXTURE_GROUP,
    }),
    [fx],
  );
  return (
    <div className="flex flex-col gap-2">
      <div className="flex flex-wrap items-center gap-3">
        <button
          type="button"
          className="rounded-md bg-sky-600 px-3 py-1.5 text-sm font-semibold text-white"
          onClick={() => setOpen(true)}
          data-testid="wprint-open"
        >
          Open print dialog
        </button>
        <select className="rounded-md border px-2 py-1 text-sm" value={view} onChange={(e) => setView(e.target.value as BlocksStandView)} data-testid="wprint-view">
          <option value="blocks">Blocks</option>
          <option value="blocks-main-apart">Blocks apart</option>
        </select>
        <span className="text-sm font-semibold" data-testid="wprint-caption">
          {fit ? fit.caption : '…'}
          {fit?.overflow && ' · Too long for one page'}
        </span>
      </div>
      {/* Лист — 210×297 мм в масштабе 0.5 (или 1 для снимка). */}
      <div className="flex flex-wrap gap-4" style={{ ['--wpb-zoom' as string]: scale === '1' ? 1 : 0.5 }}>
        <div className="flex flex-wrap gap-4 [&>.wprint-sheet]:[zoom:var(--wpb-zoom)]" data-testid="wprint-sheets">
          {view === 'blocks'
            ? <BlocksSheet key={`${fixture}-1`} source={source} onFit={setFit} />
            : <BlocksMainApartSheet key={`${fixture}-2`} source={source} onFit={setFit} />}
        </div>
      </div>
      {open && <WorkoutPrintDialog source={source} defaultView={view} remember={false} onClose={() => setOpen(false)} />}
    </div>
  );
};

export default PrintBlocksPreview;
