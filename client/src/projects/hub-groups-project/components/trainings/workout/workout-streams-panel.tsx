import React, { useState } from 'react';
import { SHEET_FIELD_BASE_CLS } from '../../../../components/deep/deep-sheet';
import ConfirmDialog from '../../../../components/confirm-dialog/confirm-dialog';
import type { Workout } from '../../../types';
import {
  addStream, isRaceStream, laneOwner, MAX_HEATS, MAX_STREAMS, removeStream, renameStream, setsInStream, setStreamHeats,
  setStreamRace, streamLabel, toggleStreamLane,
} from './workout-streams';

/**
 * Панель потоков в редакторе workout (§5.5 «Потоки занятия», этап 2; 01.12.2026). Поток — название
 * и дорожки: дорожка плывёт сеты своего потока и сеты «All streams». Потоков нет — одна строка с
 * кнопкой: обычной тренировке панель не мешает. Кто в каком потоке, решает дорожка, а не уровень
 * (решение Влада), поэтому выбор здесь — номерами дорожек плана; сет ставится в поток в своей карточке.
 *
 * Удаление потока, в котором есть сеты, — через `ConfirmDialog`: сеты не пропадают, становятся
 * «All streams».
 *
 * Этап 3: поток можно пометить «Races» и задать число заплывов (строка под дорожками потока). На
 * дорожках такого потока в бассейне — сетка «заплыв × дорожка» (`heats/heat-grid-editor.tsx`), людей
 * в клетки ставят там же.
 */
function WorkoutStreamsPanel({ workout, laneCount, onChange }: {
  workout: Workout;
  /** Число дорожек плана занятия; 0 — плана ещё нет, дорожки не выбрать. */
  laneCount: number;
  onChange: (next: Workout) => void;
}) {
  const streams = workout.streams ?? [];
  const [removing, setRemoving] = useState<string | null>(null);
  const laneNos = Array.from({ length: laneCount }, (_, i) => i + 1);

  const addButton = (label: string) => (
    <button
      type="button"
      onClick={() => onChange(addStream(workout))}
      className="h-8 flex-none cursor-pointer rounded-[9px] border px-3 text-[12px] font-extrabold"
      style={{ borderColor: 'var(--deep-ow-border)', background: 'var(--deep-ow-chip)', color: 'var(--deep-ow)' }}
    >
      {label}
    </button>
  );

  if (streams.length === 0) {
    return (
      <div className="flex min-w-0 flex-wrap items-center gap-x-3 gap-y-1">
        {addButton('+ Split into streams')}
        <span className="min-w-0 text-[11.5px] font-bold" style={{ color: 'var(--t-text-3)' }}>
          Two programmes in one training — e.g. races on lanes 3–7, a regular workout on the rest.
        </span>
      </div>
    );
  }

  return (
    <section
      className="flex min-w-0 flex-col gap-2 rounded-[12px] p-3"
      style={{ border: '1px solid var(--deep-ow-border)', background: 'var(--deep-ow-chip)' }}
      aria-label="Streams"
    >
      <div className="flex flex-wrap items-baseline gap-x-3 gap-y-0.5">
        <span className="text-[10px] font-extrabold uppercase tracking-[.07em]" style={{ color: 'var(--deep-ow)' }}>Streams</span>
        <span className="min-w-0 text-[11.5px] font-bold" style={{ color: 'var(--t-text-3)' }}>
          A lane gets the sets of its stream and the sets marked “All streams”. The level still picks the times.
        </span>
      </div>
      {streams.map((stream, index) => (
        <div key={stream.key} className="flex min-w-0 flex-wrap items-center gap-x-2 gap-y-1.5">
          <input
            value={stream.title ?? ''}
            onChange={(e) => onChange(renameStream(workout, stream.key, e.target.value))}
            dir="auto"
            maxLength={200}
            placeholder={`Stream ${index + 1} · e.g. Races`}
            aria-label={`Name of stream ${index + 1}`}
            className={`${SHEET_FIELD_BASE_CLS} h-9 font-extrabold`}
            style={{ flex: '1 1 160px', maxWidth: 260 }}
          />
          {/* Телефон: название и «×» одной строкой, дорожки — под ними; шире — всё в строку, «×» справа. */}
          <div className="order-3 flex min-w-0 basis-full flex-wrap items-center gap-1 sm:order-2 sm:basis-auto" role="group" aria-label={`Lanes of ${streamLabel(streams, stream.key)}`}>
            <span className="mr-0.5 text-[11px] font-bold" style={{ color: 'var(--t-text-3)' }}>Lanes</span>
            {laneNos.length === 0 && (
              <span className="text-[11.5px] font-bold" style={{ color: 'var(--t-text-3)' }}>no lane plan yet</span>
            )}
            {laneNos.map((no) => {
              const owner = laneOwner(streams, no);
              const mine = owner === stream.key;
              return (
                <button
                  key={no}
                  type="button"
                  onClick={() => onChange(toggleStreamLane(workout, stream.key, no))}
                  aria-pressed={mine}
                  title={mine ? `Lane ${no} is in this stream` : owner ? `Lane ${no} is in ${streamLabel(streams, owner)} — move it here` : `Add lane ${no}`}
                  className="hp-mono h-8 w-8 flex-none cursor-pointer rounded-[8px] border text-[12.5px] font-extrabold"
                  style={mine
                    ? { borderColor: 'var(--deep-ow)', background: 'var(--deep-ow)', color: 'var(--deep-accent-ink)' }
                    : { borderColor: 'var(--deep-card-border)', background: 'var(--deep-card-bg)', color: owner ? 'var(--deep-text-mute)' : 'var(--deep-text)' }}
                >
                  {no}
                </button>
              );
            })}
          </div>
          <button
            type="button"
            onClick={() => (setsInStream(workout, stream.key) > 0 ? setRemoving(stream.key) : onChange(removeStream(workout, stream.key)))}
            aria-label={`Remove ${streamLabel(streams, stream.key)}`}
            title="Remove stream"
            className="order-2 ml-auto h-8 w-8 flex-none cursor-pointer rounded-[8px] border-0 bg-transparent text-[16px] font-bold sm:order-3"
            style={{ color: 'var(--deep-text-mute)' }}
          >
            ×
          </button>
          {/* Этап 3: вид потока. «Races» — люди на этих дорожках стоят клетками «заплыв × дорожка». */}
          <div className="order-4 flex min-w-0 basis-full flex-wrap items-center gap-x-2 gap-y-1.5">
            <button
              type="button"
              onClick={() => onChange(setStreamRace(workout, stream.key, !isRaceStream(stream)))}
              aria-pressed={isRaceStream(stream)}
              title="Timed races: swimmers are placed in a heat × lane grid instead of a list"
              className="h-8 flex-none cursor-pointer rounded-[8px] border px-2.5 text-[12px] font-extrabold"
              style={isRaceStream(stream)
                ? { borderColor: 'var(--deep-ow)', background: 'var(--deep-ow)', color: 'var(--deep-accent-ink)' }
                : { borderColor: 'var(--deep-card-border)', background: 'var(--deep-card-bg)', color: 'var(--deep-text)' }}
            >
              Races
            </button>
            {isRaceStream(stream) ? (
              <div className="flex items-center gap-1" role="group" aria-label={`Heats of ${streamLabel(streams, stream.key)}`}>
                <span className="mr-0.5 text-[11px] font-bold" style={{ color: 'var(--t-text-3)' }}>Heats</span>
                <button
                  type="button"
                  onClick={() => onChange(setStreamHeats(workout, stream.key, (stream.heats ?? 1) - 1))}
                  disabled={(stream.heats ?? 1) <= 1}
                  aria-label="One heat less"
                  className="h-8 w-8 flex-none cursor-pointer rounded-[8px] border text-[15px] font-extrabold disabled:cursor-not-allowed disabled:opacity-40"
                  style={{ borderColor: 'var(--deep-card-border)', background: 'var(--deep-card-bg)', color: 'var(--deep-text)' }}
                >
                  −
                </button>
                <span className="hp-mono w-7 text-center text-[13px] font-extrabold" style={{ color: 'var(--deep-text)' }} aria-live="polite">
                  {stream.heats ?? 1}
                </span>
                <button
                  type="button"
                  onClick={() => onChange(setStreamHeats(workout, stream.key, (stream.heats ?? 1) + 1))}
                  disabled={(stream.heats ?? 1) >= MAX_HEATS}
                  aria-label="One heat more"
                  className="h-8 w-8 flex-none cursor-pointer rounded-[8px] border text-[15px] font-extrabold disabled:cursor-not-allowed disabled:opacity-40"
                  style={{ borderColor: 'var(--deep-card-border)', background: 'var(--deep-card-bg)', color: 'var(--deep-text)' }}
                >
                  +
                </button>
                <span className="ml-1 min-w-0 text-[11.5px] font-bold" style={{ color: 'var(--t-text-3)' }}>
                  the fastest swim in the last heat — fill the grid in Pool
                </span>
              </div>
            ) : (
              <span className="min-w-0 text-[11.5px] font-bold" style={{ color: 'var(--t-text-3)' }}>
                timed heats — one swimmer per lane in each heat
              </span>
            )}
          </div>
        </div>
      ))}
      {streams.length < MAX_STREAMS && <div>{addButton('+ Add stream')}</div>}
      {removing != null && (
        <ConfirmDialog
          title={`Remove ${streamLabel(streams, removing)}?`}
          confirmLabel="Remove stream"
          onConfirm={async () => { onChange(removeStream(workout, removing)); setRemoving(null); return { success: true }; }}
          onClose={() => setRemoving(null)}
        >
          <p className="m-0 mt-3 text-[13px] text-[var(--t-text-2)]">
            Its {setsInStream(workout, removing) === 1 ? 'set stays' : `${setsInStream(workout, removing)} sets stay`} in the workout
            and {setsInStream(workout, removing) === 1 ? 'goes' : 'go'} to every lane (“All streams”).
          </p>
        </ConfirmDialog>
      )}
    </section>
  );
}

export default WorkoutStreamsPanel;
