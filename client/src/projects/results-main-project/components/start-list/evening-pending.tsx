import React from 'react';
import { bandLabel } from './plan-model';
import { formatApproxTime, swimLabel } from './start-list-helpers';
import type { StartListEveningEvent } from './types';

/**
 * Вечер, стартового листа которого ещё нет (Влад, 23.12.2026). Финалы расставляют после
 * утренних предварительных, и до того лист кончается последним утренним заплывом — выглядело
 * так, будто вечера в этот день нет. Показываем программу и говорим, когда ждать пловцов.
 * Строки не кликаются: открывать нечего. Когда показывать — `showEveningPending`.
 */
export default function EveningPending({ events }: { events?: StartListEveningEvent[] | null }) {
  const list = events ?? [];
  // Времени нет ни у одного — колонку не рисуем: десять «time TBA» подряд ничего не говорят.
  const timed = list.some((e) => e.start_at != null);
  return (
    <div
      className="mb-2 rounded-[12px] border border-dashed p-3"
      style={{ background: 'var(--deep-card-bg)', borderColor: 'var(--deep-card-border)' }}
    >
      <div className="text-[13px] font-extrabold">Evening session</div>
      <div className="mt-0.5 text-[12px]" style={{ color: 'var(--deep-text-mute)' }}>
        Start lists are not available yet — they are published after the morning heats.
      </div>
      {list.map((e) => (
        <div
          key={`${e.event_number}|${e.distance}|${e.style_name}|${e.gender}`}
          className="mt-1.5 flex items-baseline gap-2"
          dir="ltr"
        >
          {timed && (
            <span
              className="w-[74px] shrink-0 text-[13px] font-black tabular-nums"
              style={{ fontFamily: 'var(--deep-font-display)' }}
            >
              {e.start_at ? formatApproxTime(e.start_at) : 'TBA'}
            </span>
          )}
          <span className="min-w-0 flex-1 text-[14px] font-bold">
            {swimLabel(e.distance, e.style_name)} · {bandLabel(e.gender, null)}
          </span>
          {e.event_number != null && (
            <span className="shrink-0 text-[11px] font-bold" style={{ color: 'var(--deep-text-mute)' }}>
              #{e.event_number}
            </span>
          )}
        </div>
      ))}
    </div>
  );
}
