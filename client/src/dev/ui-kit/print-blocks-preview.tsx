/**
 * Стенд вида печати `blocks` (хендофф дизайнера 14.12.2026, §5): лист на фикстурах стенда листа кубов
 * (`NUMBERS_FIXTURES`, те же тренировки, что в макетах) в масштабе 0.5 и подпись подгонки; `Open print dialog`
 * — НАСТОЯЩЕЕ окно печати с прод-реестром `PRINT_VIEWS`, открытое на виде Blocks, — с него снимается PDF.
 * `scale=1` — лист без уменьшения (для снимка экрана).
 */
import React, { useMemo, useState } from 'react';
import { workoutForLevel } from '../../projects/hub-groups-project/components/trainings/workout/workout-for-level';
import type { PrintSheetFit, WorkoutPrintSource } from '../../projects/hub-groups-project/components/trainings/workout/print/print-types';
import { BlocksSheet } from '../../projects/hub-groups-project/components/trainings/workout/print/views/blocks-view';
import { WorkoutPrintDialog } from '../../projects/hub-groups-project/components/trainings/workout/print/workout-print-dialog';
import { FIXTURE_GROUP, FIXTURE_LEVEL, FIXTURE_LEVEL_ID } from './print-fixtures';
import { NUMBERS_FIXTURES } from './print-numbers-preview';

export const BLOCKS_FIXTURES = NUMBERS_FIXTURES;

const PrintBlocksPreview: React.FC<{ fixture: string; scale: string }> = ({ fixture, scale }) => {
  const [open, setOpen] = useState(false);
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
        <span className="text-sm font-semibold" data-testid="wprint-caption">
          {fit ? fit.caption : '…'}
          {fit?.overflow && ' · Too long for one page'}
        </span>
      </div>
      {/* Лист — 210×297 мм в масштабе 0.5 (или 1 для снимка). */}
      <div className="flex flex-wrap gap-4" style={{ ['--wpb-zoom' as string]: scale === '1' ? 1 : 0.5 }}>
        <div className="flex flex-wrap gap-4 [&>.wprint-sheet]:[zoom:var(--wpb-zoom)]" data-testid="wprint-sheets">
          <BlocksSheet key={fixture} source={source} onFit={setFit} />
        </div>
      </div>
      {open && <WorkoutPrintDialog source={source} defaultView="blocks" remember={false} onClose={() => setOpen(false)} />}
    </div>
  );
};

export default PrintBlocksPreview;
