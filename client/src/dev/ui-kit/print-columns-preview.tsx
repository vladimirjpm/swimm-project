/**
 * Стенд вида печати `columns` (хендофф дизайнера 14.12.2026, §6, §8): альбомный лист на фикстурах
 * `print-fixtures.ts` (и английском листе макета `columns-english-ltr-test`), подпись подгонки
 * «Columns · 29 pt». `scale` — масштаб листа на стенде (1 — для скриншота в натуральную величину).
 * `Open print dialog` — НАСТОЯЩЕЕ окно печати с прод-реестром `PRINT_VIEWS`, открытое на `columns`.
 */
import React, { useMemo, useState } from 'react';
import { workoutForLevel } from '../../projects/hub-groups-project/components/trainings/workout/workout-for-level';
import type { PrintSheetFit, WorkoutPrintSource } from '../../projects/hub-groups-project/components/trainings/workout/print/print-types';
import { ColumnsSheet } from '../../projects/hub-groups-project/components/trainings/workout/print/views/columns-view';
import { WorkoutPrintDialog } from '../../projects/hub-groups-project/components/trainings/workout/print/workout-print-dialog';
import type { Workout, WorkoutLine } from '../../projects/hub-groups-project/types';
import {
  ENGLISH, FIXTURE_GROUP, FIXTURE_LEVEL, FIXTURE_LEVEL_ID, HUGE_224, SHEET_2211, SHEET_2411, SHEET_2611, SHEET_2911_TWO_PART_MAIN,
  withMain,
} from './print-fixtures';

type Level = { rank: number; name: string };

const line = (reps: number, distance: number, text: string, sendOff: string | null, intensity: string | null = null): WorkoutLine => ({
  reps, distance, text, intensity, per_level: sendOff ? { [String(FIXTURE_LEVEL_ID)]: { send_off: sendOff, reps: null } } : null,
});

/** Английский лист макетов хендоффа 14.12 (`columns-english-ltr-test.html`): 4 сета, главный ③ ×2, 2.3 km. */
const ENGLISH_1412: Workout = {
  note: null,
  sets: [
    { title: null, repeat: 1, level_ids: null, lines: [line(1, 400, 'easy free, every 4th length back', null)] },
    {
      title: 'Paddles', repeat: 1, level_ids: null,
      lines: [line(8, 50, 'free: 4 forearm paddles, 4 regular', 'rest :20', 'V2'), line(4, 100, 'pull', '1:55')],
    },
    {
      title: 'Main · second round with fins', repeat: 2, level_ids: null, main: true,
      lines: [line(1, 200, 'free', null, 'V2'), line(2, 100, 'free 1-3V, 1-1V', 'rest :20'), line(2, 25, '1 hard no breath, 1 easy on back', ':35')],
    },
    { title: null, repeat: 1, level_ids: null, lines: [line(1, 200, 'loosen', null)] },
  ],
};

export const COLUMNS_FIXTURES: Record<string, { label: string; workout: Workout; level?: Level | null; group?: string }> = {
  'mid-main': { label: '26.11 · Intermediate · main ④', workout: withMain(SHEET_2611, [4]) },
  // В макете 30.11 уровня в шапке нет (распечатка без уровней).
  'two-part-main': { label: '30.11 · main ②③ (two parts)', workout: SHEET_2911_TWO_PART_MAIN, level: null },
  'long-main': { label: '24.11 · Advanced · main ④', workout: withMain(SHEET_2411, [4]), level: { rank: 1, name: 'Advanced' } },
  short: { label: '22.11 · no main', workout: SHEET_2211 },
  english: { label: 'English · ltr · main ③ (mockup 14.12)', workout: ENGLISH_1412 },
  'english-note': { label: 'English · ltr · coach note · main ④', workout: withMain(ENGLISH, [4]), group: 'Dolphin Masters' },
  huge: { label: '224 lines · 16 columns', workout: HUGE_224 },
};

const PrintColumnsPreview: React.FC<{ fixture: string; scale: string }> = ({ fixture, scale }) => {
  const [open, setOpen] = useState(false);
  const [fit, setFit] = useState<PrintSheetFit | null>(null);
  const fx = COLUMNS_FIXTURES[fixture] ?? COLUMNS_FIXTURES['mid-main'];
  const source = useMemo<WorkoutPrintSource>(
    () => ({
      workout: workoutForLevel(fx.workout, FIXTURE_LEVEL_ID) ?? { sets: [] },
      levelId: FIXTURE_LEVEL_ID,
      level: fx.level === undefined ? FIXTURE_LEVEL : fx.level,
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
          data-testid="wprint-columns-open"
        >
          Open print dialog
        </button>
        <span className="text-sm font-semibold" data-testid="wprint-columns-caption">
          {fit ? fit.caption : '…'}
          {fit?.overflow && ' · Too long for one page'}
        </span>
      </div>
      {/* Лист — 297×210 мм в масштабе `scale`. */}
      <div className="flex flex-wrap gap-4" style={{ ['--wprc-zoom' as string]: Number(scale) || 0.5 }}>
        <div className="flex flex-wrap gap-4 [&>.wprint-sheet]:[zoom:var(--wprc-zoom)]" data-testid="wprint-columns-sheet">
          <ColumnsSheet key={fixture} source={source} onFit={setFit} />
        </div>
      </div>
      {open && <WorkoutPrintDialog source={source} defaultView="columns" remember={false} onClose={() => setOpen(false)} />}
    </div>
  );
};

export default PrintColumnsPreview;
