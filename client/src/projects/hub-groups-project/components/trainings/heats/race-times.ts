import type { RaceStart, RaceTime, RaceTimeEntry, RaceTimes } from '../../../types';
import { parseRaceTime } from './race-time-input';

/**
 * Результаты заплывов в сетке (потоки занятия, этап 4; docs/plans/trainings-coach-flow-plan.md,
 * §5.5) — чистые функции, без React. Старты и времена отдаёт сервер (`GET …/race-times`): старт —
 * строка сета «Timed» потока «заплывы», время принадлежит ПЛОВЦУ (клетку сервер не знает) — сетка
 * находит его по тому, кто стоит в клетке. Здесь — выбор стартов потока, строки шторки ввода, что из
 * них слать на сервер и «следующая дорожка». Тесты — `race-times.test.mjs`.
 */

/** Стили результата: имя таблицы `Styles` (как у сервера, `RaceTimesRules.Styles`) и подпись в списке. */
export const STROKES: readonly { key: string; label: string }[] = [
  { key: 'freestyle', label: 'Free' },
  { key: 'backstroke', label: 'Back' },
  { key: 'breaststroke', label: 'Breast' },
  { key: 'butterfly', label: 'Fly' },
  { key: 'individual_medley', label: 'IM' },
];

export const DEFAULT_STROKE = 'freestyle';
const BACKSTROKE = 'backstroke';

/** Подпись стиля; незнакомое имя (строка ручной заливки) — как есть. */
export function strokeLabel(style: string | null | undefined): string {
  return STROKES.find((s) => s.key === style)?.label ?? (style || '');
}

/** Старты одного потока «заплывы» по порядку. */
export function startsOfStream(times: RaceTimes | null | undefined, streamKey: string): RaceStart[] {
  return (times?.starts ?? []).filter((s) => s.stream === streamKey).sort((a, b) => a.no - b.no);
}

/** «2 · 100 m» — старт в переключателе над сеткой и в строке шторки. */
export function startLabel(start: RaceStart): string {
  return `${start.no} · ${start.distance} m`;
}

const key = (swimmerId: number, setNo: number, orderNo: number) => `${swimmerId}:${setNo}:${orderNo}`;

/** Времена по ключу «пловец + сет + порядок». */
export type TimesIndex = ReadonlyMap<string, RaceTime>;

export function indexTimes(times: RaceTimes | null | undefined): TimesIndex {
  return new Map((times?.times ?? []).map((t) => [key(t.swimmer_id, t.set, t.order), t]));
}

/** Время пловца на старте; null — не введено (или имя в клетке скрыто — пловца не знаем). */
export function timeOf(index: TimesIndex, swimmerId: number | null | undefined, start: RaceStart | null | undefined): RaceTime | null {
  if (swimmerId == null || !start) return null;
  return index.get(key(swimmerId, start.set, start.order)) ?? null;
}

/** Сколько из этих пловцов уже с временем на старте — «7 / 12 entered». */
export function enteredCount(index: TimesIndex, swimmerIds: readonly number[], start: RaceStart | null | undefined): number {
  return swimmerIds.filter((id) => timeOf(index, id, start) != null).length;
}

/**
 * Строка шторки ввода — один старт пловца. `dive: null` — тренер его не трогал: берётся как у
 * предыдущего старта (`rowDive`). У сохранённого результата прыжок известен и стоит явно.
 */
export interface SheetRow {
  start: RaceStart;
  /** Как набрано в поле (у сохранённого — его запись). */
  time: string;
  style: string;
  dive: boolean | null;
  saved: RaceTime | null;
}

export function sheetRows(starts: readonly RaceStart[], index: TimesIndex, swimmerId: number): SheetRow[] {
  return starts.map((start) => {
    const saved = timeOf(index, swimmerId, start);
    return {
      start,
      time: saved?.time ?? '',
      style: saved && STROKES.some((s) => s.key === saved.style) ? saved.style : DEFAULT_STROKE,
      dive: saved ? saved.dive : null,
      saved,
    };
  });
}

/** На спине прыжка нет (Р131): переключатель выключен и недоступен. */
export const canDive = (row: SheetRow): boolean => row.style !== BACKSTROKE;

/**
 * Старт с прыжка у строки: на спине — нет; отмечен тренером — как отмечен; не тронут — как у
 * ближайшего предыдущего старта этого пловца не на спине (01.12: первая сотня из воды, вторая с
 * прыжка — отметил на второй, дальше идёт само). У первого старта — из воды.
 */
export function rowDive(rows: readonly SheetRow[], i: number): boolean {
  const row = rows[i];
  if (!row || !canDive(row)) return false;
  if (row.dive != null) return row.dive;
  for (let j = i - 1; j >= 0; j -= 1) {
    if (!canDive(rows[j])) continue;
    return rowDive(rows, j);
  }
  return false;
}

/** Номер старта первой строки, где набрано не время; null — все поля годятся (пустое — годится). */
export function firstInvalid(rows: readonly SheetRow[]): number | null {
  const bad = rows.find((r) => r.time.trim() !== '' && !parseRaceTime(r.time));
  return bad ? bad.start.no : null;
}

/**
 * Что слать на сервер: только изменённые строки. Пустое поле у сохранённого результата — стереть
 * (`time: null`); пустое у несохранённого — ничего. Сравнение — по миллисекундам, стилю и прыжку:
 * строка ручной заливки «32.3» и набранное «0:32.3» — одно и то же время, не правка.
 */
export function changedEntries(rows: readonly SheetRow[]): RaceTimeEntry[] {
  const entries: RaceTimeEntry[] = [];
  rows.forEach((row, i) => {
    const typed = row.time.trim();
    if (typed === '') {
      if (row.saved) entries.push({ no: row.start.no, time: null });
      return;
    }
    const parsed = parseRaceTime(typed);
    const dive = rowDive(rows, i);
    // Стиль строки ручной заливки не из списка (в поле он показан вольным) правкой не считается.
    const savedStyle = row.saved && STROKES.some((s) => s.key === row.saved!.style) ? row.saved.style : DEFAULT_STROKE;
    const same = row.saved != null && parsed != null && parsed.ms === row.saved.time_ms
      && row.style === savedStyle && dive === row.saved.dive;
    if (!same) entries.push({ no: row.start.no, time: typed, style: row.style, dive });
  });
  return entries;
}

/**
 * Следующая занятая клетка — «Next lane ›»: по дорожкам заплыва слева направо, после последней —
 * первая занятая следующего заплыва (плывут с первого). null — дальше никого.
 */
export function nextCell(
  lanes: readonly number[], heats: number, occupant: (laneNo: number, heatNo: number) => number | null,
  laneNo: number, heatNo: number,
): { laneNo: number; heatNo: number } | null {
  for (let heat = heatNo; heat <= heats; heat += 1) {
    const from = heat === heatNo ? lanes.indexOf(laneNo) + 1 : 0;
    for (let i = from; i < lanes.length; i += 1) {
      if (occupant(lanes[i], heat) != null) return { laneNo: lanes[i], heatNo: heat };
    }
  }
  return null;
}
