import React, { useState } from 'react';
import type { LanePlan, Workout } from '../../../types';
import { useTrainingsTab } from '../trainings-context';
import { SegmentBar } from '../trainings-segments';
import { PrintButton } from './print/print-button';
import { levelAbbr } from './workout-format';
import { setSwumBy, workoutForStream } from './workout-for-level';
import { workoutSetNumbers } from './workout-set-numbers';
import type { WorkoutLevel } from './workout-level-tag';
import WorkoutLevelView from './workout-level-view';
import { streamLabel } from './workout-streams';
import { formatKm, levelMeters } from './workout-totals';

/**
 * Превью «что получит дорожка» (CF6, макет F6 справа): выбор уровня сегментом, версия уровня
 * (`workoutForLevel`) только для чтения, итог в км и какие дорожки плана её получат.
 * У workout с потоками (01.12.2026) — ещё выбор потока: дорожка получает сеты своего потока.
 */
function WorkoutPreview({ workout, levels, plan }: {
  workout: Workout;
  levels: WorkoutLevel[];
  plan: LanePlan | null;
}) {
  const { group } = useTrainingsTab();
  const [picked, setPicked] = useState<number | null>(null);
  const levelId = picked != null && levels.some((l) => l.id === picked) ? picked : levels[0]?.id ?? null;
  const level = levels.find((l) => l.id === levelId) ?? null;
  const streams = workout.streams ?? [];
  const [pickedStream, setPickedStream] = useState<string | null>(null);
  const stream = streams.length === 0 ? undefined : (streams.find((s) => s.key === pickedStream) ?? streams[0]).key;
  const streamLanes = streams.find((s) => s.key === stream)?.lanes ?? null;
  const version = workoutForStream(workout, levelId, stream);
  const numbers = workoutSetNumbers(workout.sets);
  const swum = workout.sets.map((set) => setSwumBy(set, levelId, stream));
  const ownNumbers = new Set(numbers.filter((_, i) => swum[i]));
  // «Не для этого уровня» — только сеты выбранного потока: чужой поток уровню не «спрятан», он просто
  // не его. И только ПРОПУЩЕННЫЕ блоки: параллельный сет другого уровня (номер тот же, что у своего)
  // пропуском не считается.
  const hidden = [...new Set(workout.sets
    .map((set, i) => ({ set, i }))
    .filter(({ set, i }) => (stream === undefined || set.stream == null || set.stream === stream) && !swum[i] && !ownNumbers.has(numbers[i]))
    .map(({ set, i }) => set.title?.trim() || `Set ${numbers[i]}`))];
  const lanes = plan?.lanes
    .filter((l) => l.level?.id === levelId && (streamLanes == null || streamLanes.includes(l.lane_no)))
    .map((l) => l.lane_no) ?? [];

  return (
    <div className="flex min-w-0 flex-col gap-3 rounded-[14px] p-3.5" style={{ background: 'var(--deep-card-bg-row)', border: '1px solid var(--deep-card-border)' }}>
      <div className="flex items-center justify-between gap-3">
        <span className="text-[10px] font-extrabold uppercase tracking-[.07em]" style={{ color: 'var(--t-text-3)' }}>
          Preview · what a lane gets
        </span>
        {version && (
          <PrintButton
            source={{
              workout: version,
              levelId,
              level: level ? { rank: level.rank, name: level.name } : null,
              groupName: group.name,
              // Номера — общие для всех уровней: параллельные сеты делят номер, пропущенный оставляет дырку (план §3.2).
              setNumbers: numbers.filter((_, i) => swum[i]),
            }}
          />
        )}
      </div>
      {levels.length > 1 && (
        <SegmentBar
          label="Level to preview"
          coach
          value={String(levelId)}
          onChange={(id) => setPicked(Number(id))}
          options={levels.map((l) => ({ id: String(l.id), label: levelAbbr(l.name) }))}
        />
      )}
      {streams.length > 1 && (
        <SegmentBar
          label="Stream to preview"
          coach
          value={String(stream)}
          onChange={(key) => setPickedStream(key)}
          options={streams.map((s) => ({ id: s.key, label: streamLabel(streams, s.key) }))}
        />
      )}
      {version ? <WorkoutLevelView workout={version} levelId={levelId} hiddenSets={hidden} /> : (
        <p className="m-0 text-[12.5px] font-bold" style={{ color: 'var(--t-text-3)' }}>Nothing for this level yet.</p>
      )}
      <div className="flex items-baseline justify-between gap-3 border-t pt-2" style={{ borderColor: 'var(--deep-divider)' }}>
        <span className="text-[12px] font-bold" style={{ color: 'var(--t-text-3)' }}>Total</span>
        <span className="hp-mono text-[13px] font-extrabold" style={{ color: 'var(--deep-text)' }}>{formatKm(levelMeters(workout, levelId, stream))}</span>
      </div>
      {level && (
        <p dir="auto" className="m-0 text-[11.5px] font-bold" style={{ color: 'var(--t-text-3)' }}>
          {lanes.length === 0 ? `No lane is ${level.name} in the plan yet.`
            : lanes.length === 1 ? `Lane ${lanes[0]} is ${level.name} and gets this version.`
              : `Lanes ${lanes.join(', ')} are ${level.name} and get this version.`}
        </p>
      )}
    </div>
  );
}

export default WorkoutPreview;
