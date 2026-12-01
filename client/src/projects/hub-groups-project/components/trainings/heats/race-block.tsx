import React, { useState } from 'react';
import type { TrainingRsvp } from '../../../types';
import type { TrainingRsvpState } from '../../../use-training-rsvp';
import { useTrainingsTab } from '../trainings-context';
import { cellLabel } from './heat-grid';
import HeatGridView from './heat-grid-view';
import { canToggleRacing, myCell, raceStatus } from './race-view';

/**
 * Блок «Races» участника (потоки занятия, этап 3; образец поведения — приложение тренера): метка
 * потока, строка «Heat 2 · Lane 6», кнопка «Not racing» и сетка заплывов на чтение. В виде Next и в
 * прошедшем занятии (там — без кнопки: `roll` не передан или окно ответа закрыто).
 *
 * «Not racing» (решение Влада 01.12.2026): человек сам уходит из клетки на дорожку обычного потока
 * своего уровня и остаётся «Going» — тренеру ничего делать не нужно. «Race after all» возвращает его
 * в участники заплывов; клетку ему даёт тренер или «Auto-fill». Всё двигает сервер — здесь только
 * кнопка и то, что пришло в ответе.
 *
 * Занятие без сетки (поток «заплывы» без единой клетки или плана без заплывов) блока не рисует —
 * экран как до этапа 3.
 */
function RaceBlock({ r, roll = null }: {
  r: TrainingRsvp;
  /** Ответы занятия с действиями; нет — блок только для чтения (прошедшее занятие). */
  roll?: TrainingRsvpState | null;
}) {
  const { isDesktop } = useTrainingsTab();
  const [busy, setBusy] = useState(false);
  const status = raceStatus(r);
  if (status === 'hidden') return null;

  const races = r.lane_view?.races ?? [];
  const mine = myCell(races);
  const title = (mine?.race ?? races[0])?.title?.trim() || 'Races';
  const canToggle = roll != null && canToggleRacing(r);
  const toggle = async (racing: boolean) => {
    if (!roll || busy) return;
    setBusy(true);
    await roll.setRacing(racing);
    setBusy(false);
  };

  return (
    <section
      className="flex min-w-0 flex-col gap-2.5 rounded-[12px] border p-3"
      style={{ borderColor: 'var(--deep-card-border)', background: 'var(--deep-card-bg)' }}
      aria-label="Races"
    >
      <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
        <div className="min-w-0 flex-1 basis-[180px]">
          <span
            className="inline-flex max-w-full items-center rounded-full border px-2 py-[2px] text-[10px] font-extrabold uppercase tracking-[.07em]"
            style={{ borderColor: 'var(--deep-accent-border)', background: 'var(--deep-accent-chip)', color: 'var(--deep-accent)' }}
          >
            <bdi className="truncate">{title}</bdi>
          </span>
          {status !== 'grid' && (
            <>
              <div className="mt-1 text-[18px] leading-tight" style={{ fontFamily: 'var(--deep-font-display)', color: 'var(--deep-text)' }}>
                {status === 'cell' && mine && cellLabel(mine.cell.heat_no, mine.cell.lane_no)}
                {status === 'opted-out' && 'Not racing'}
                {status === 'waiting' && 'No heat yet'}
              </div>
              <div className="text-[11.5px] font-bold" style={{ color: 'var(--t-text-3)' }}>
                {status === 'cell' && 'Your heat and lane in the races.'}
                {status === 'opted-out' && 'You swim the regular workout on your lane. You are still going.'}
                {status === 'waiting' && 'The coach places you in a heat.'}
              </div>
            </>
          )}
        </div>
        {canToggle && (
          <button
            type="button"
            onClick={() => { void toggle(status === 'opted-out'); }}
            disabled={busy}
            className="h-[40px] flex-none cursor-pointer rounded-[10px] border bg-transparent px-3.5 text-[12.5px] font-extrabold disabled:cursor-default disabled:opacity-50"
            style={status === 'opted-out'
              ? { borderColor: 'var(--deep-accent-border)', color: 'var(--deep-accent)' }
              : { borderColor: 'var(--deep-card-border)', color: 'var(--t-text-2)' }}
          >
            {busy ? 'Saving…' : status === 'opted-out' ? 'Race after all' : 'Not racing'}
          </button>
        )}
      </div>

      {races.map((race) => (
        <div key={race.key} className="flex min-w-0 flex-col gap-1.5">
          {races.length > 1 && (
            <div className="text-[10px] font-extrabold uppercase tracking-[.07em]" style={{ color: 'var(--t-text-3)' }}>
              <bdi>{race.title?.trim() || 'Races'}</bdi>
            </div>
          )}
          <HeatGridView race={race} desktop={isDesktop} />
        </div>
      ))}
      {races.length > 0 && (
        <p className="m-0 text-[11px] font-bold" style={{ color: 'var(--t-text-3)' }}>
          Heats go by level — the fastest swim in the last heat. The coach may still change them before the training.
        </p>
      )}
    </section>
  );
}

export default RaceBlock;
