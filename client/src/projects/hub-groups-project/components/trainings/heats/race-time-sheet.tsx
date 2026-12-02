import React, { useRef, useState } from 'react';
import { DeepSheet, SHEET_FIELD_BASE_CLS, SheetButton, SheetError } from '../../../../components/deep/deep-sheet';
import type { RaceStart, RaceTimeEntry } from '../../../types';
import { parseRaceTime } from './race-time-input';
import {
  STROKES, canDive, changedEntries, firstInvalid, rowDive, sheetRows, startLabel, type SheetRow, type TimesIndex,
} from './race-times';

/**
 * Шторка ввода результатов пловца (потоки занятия, этап 4; решение Влада 02.12.2026): все старты его
 * потока строками — дистанция, время, стиль, «Dive». Годится и с бортика (кнопка «Next lane ›» ведёт
 * по заплыву дорожка за дорожкой, Enter — то же), и после занятия по записям (заполнить пловцу все
 * старты разом).
 *
 * Время — цифровая клавиатура без двоеточия (`race-time-input.ts`): «129» → 1:29, под полем видно, как
 * оно прочитано. Пустое поле у записанного результата стирает его. «Dive» — у каждого результата; не
 * тронут — как у предыдущего старта пловца; на спине выключен (Р131). На сервер уходят только
 * изменённые строки (`changedEntries`). Пересоздаётся ключом на каждого пловца — состояние строк своё.
 */
function RaceTimeSheet({
  name, place, swimmerId, starts, index, focusNo, hasNext, onSave, onNext, onClose,
}: {
  /** Имя пловца — заголовок. */
  name: string;
  /** «Heat 2 · Lane 6». */
  place: string;
  swimmerId: number;
  /** Старты потока пловца. */
  starts: readonly RaceStart[];
  index: TimesIndex;
  /** Старт, выбранный над сеткой: его поле в фокусе. */
  focusNo: number;
  /** Есть следующая занятая клетка — показываем «Save · Next lane ›». */
  hasNext: boolean;
  /** Записать; вернул текст ошибки или null. */
  onSave: (entries: RaceTimeEntry[]) => Promise<string | null>;
  /** Перейти к следующей клетке (после успешной записи). */
  onNext: () => void;
  onClose: () => void;
}) {
  const [rows, setRows] = useState<SheetRow[]>(() => sheetRows(starts, index, swimmerId));
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const focusRef = useRef<HTMLInputElement>(null);

  const patch = (i: number, change: Partial<SheetRow>) => {
    setError(null);
    setRows((list) => list.map((r, j) => (j === i ? { ...r, ...change } : r)));
  };

  const save = async (next: boolean) => {
    if (busy) return;
    const bad = firstInvalid(rows);
    if (bad != null) { setError(`Start ${bad}: this is not a time — type 129 for 1:29 or 32.5 for 0:32.5.`); return; }
    const entries = changedEntries(rows);
    if (entries.length > 0) {
      setBusy(true);
      const e = await onSave(entries);
      setBusy(false);
      if (e) { setError(e); return; }
    }
    if (next) onNext(); else onClose();
  };

  return (
    <DeepSheet
      title={<bdi dir="auto">{name}</bdi>}
      sub={`${place} · an empty time removes the result`}
      tone="coach"
      busy={busy}
      onClose={onClose}
      onSubmit={() => { void save(hasNext); }}
      initialFocusRef={focusRef}
      footer={(
        <div className="flex flex-col gap-2.5">
          <SheetError error={error} />
          {hasNext && <SheetButton tone="coach" disabled={busy}>{busy ? 'Saving…' : 'Save · Next lane ›'}</SheetButton>}
          <div className="grid gap-2.5" style={{ gridTemplateColumns: '1fr 2fr' }}>
            <SheetButton kind="cancel" onClick={onClose} disabled={busy}>Cancel</SheetButton>
            {hasNext
              ? <SheetButton kind="cancel" onClick={() => { void save(false); }} disabled={busy}>Save and close</SheetButton>
              : <SheetButton tone="coach" disabled={busy}>{busy ? 'Saving…' : 'Save'}</SheetButton>}
          </div>
        </div>
      )}
    >
      <div className="flex min-w-0 flex-col gap-2.5">
        {rows.map((row, i) => {
          const typed = row.time.trim();
          const parsed = typed === '' ? null : parseRaceTime(typed);
          const invalid = typed !== '' && !parsed;
          const dive = rowDive(rows, i);
          const diveOff = !canDive(row);
          return (
            <div
              key={row.start.no}
              className="grid min-w-0 items-start gap-x-2 gap-y-1"
              style={{ gridTemplateColumns: 'minmax(64px, auto) minmax(72px, 1fr) auto auto' }}
            >
              <span className="hp-mono flex h-11 items-center text-[12.5px] font-extrabold" style={{ color: 'var(--t-text-2)' }}>
                {startLabel(row.start)}
              </span>
              <div className="flex min-w-0 flex-col gap-0.5">
                <input
                  ref={row.start.no === focusNo ? focusRef : undefined}
                  value={row.time}
                  onChange={(e) => patch(i, { time: e.target.value })}
                  inputMode="decimal"
                  autoComplete="off"
                  enterKeyHint={hasNext ? 'next' : 'done'}
                  maxLength={10}
                  placeholder="1:29"
                  aria-label={`Time of start ${startLabel(row.start)}`}
                  aria-invalid={invalid}
                  className={`${SHEET_FIELD_BASE_CLS} hp-mono h-11 font-extrabold`}
                  style={invalid ? { borderColor: 'var(--deep-danger)' } : undefined}
                />
                <span
                  className="hp-mono min-h-[14px] text-[10.5px] font-bold"
                  style={{ color: invalid ? 'var(--deep-danger)' : 'var(--t-text-3)' }}
                >
                  {invalid ? 'not a time' : parsed && parsed.text !== typed ? `= ${parsed.text}` : ''}
                </span>
              </div>
              <select
                value={row.style}
                onChange={(e) => patch(i, { style: e.target.value })}
                aria-label={`Stroke of start ${startLabel(row.start)}`}
                className={`${SHEET_FIELD_BASE_CLS} h-11 cursor-pointer font-bold`}
                style={{ width: 'auto', paddingInline: 6 }}
              >
                {STROKES.map((s) => <option key={s.key} value={s.key}>{s.label}</option>)}
              </select>
              <button
                type="button"
                aria-pressed={dive}
                disabled={diveOff}
                onClick={() => patch(i, { dive: !dive })}
                title={diveOff ? 'Backstroke starts in the water' : 'Dive start (from the block)'}
                className="h-11 flex-none cursor-pointer rounded-[10px] border px-2.5 text-[11px] font-extrabold uppercase tracking-[.04em] disabled:cursor-not-allowed disabled:opacity-40"
                style={dive
                  ? { borderColor: 'var(--deep-accent)', background: 'var(--deep-accent-chip)', color: 'var(--deep-accent)' }
                  : { borderColor: 'var(--deep-card-border)', background: 'transparent', color: 'var(--t-text-3)' }}
              >
                Dive
              </button>
            </div>
          );
        })}
      </div>
    </DeepSheet>
  );
}

export default RaceTimeSheet;
