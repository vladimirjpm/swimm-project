// Кто из строк таблицы ДЕРЖИТ рекорд, а не просто быстрее старого.
//
// Каждое время сверяется со справочником (рекорд до старта), и раньше бейдж получала каждая
// строка, которая его бьёт. В одном заплыве так выходило два «NR»: эстафета 600 у 16862
// (26.11.2026) — 4:17.52 и 4:18.62 обе быстрее старого 4:43.23. Рекорд же один — за самое
// быстрое время; так считает и сервер (`CompetitionRecordsDetector.DetectBest`, карточка
// New records и таб Records). Здесь то же правило для бейджа строки.
//
// Чистая функция без зависимостей: на входе строки со списком рекордов, которые бьёт их время
// (от старшего класса к младшему), на выходе — бейдж строки.

export type RecordMarkKind = 'national' | 'age' | 'masters';

export interface RecordMarkLike {
  kind: RecordMarkKind;
  scope: string | null;
}

/** Рекорд, который бьёт время строки: класс, ступень и ключ оси (пол|бассейн|стиль|дистанция|ступень). */
export interface BeatenRecord extends RecordMarkLike {
  key: string;
}

export interface RecordEntry<Id> {
  id: Id;
  /** Время строки в секундах. */
  seconds: number;
  /** Побитые рекорды от старшего класса к младшему (как отдаёт `recordMarksForTime`). */
  beaten: BeatenRecord[];
}

/**
 * Бейдж строки: первый (старший) класс из побитых, где строка — самая быстрая среди всех
 * строк с тем же рекордом. Ничья с лучшим временем — бейдж у обеих: рекорд повторён.
 * Строка, которую по классу обогнали, может держать младший: 3-я команда в своей
 * возрастной ступени — рекорд ступени, даже если открытый ушёл другой.
 */
export function pickRecordMarks<Id>(entries: RecordEntry<Id>[]): Map<Id, RecordMarkLike> {
  const best = new Map<string, number>();
  for (const e of entries) {
    if (!Number.isFinite(e.seconds)) continue;
    for (const b of e.beaten) {
      const cur = best.get(b.key);
      if (cur === undefined || e.seconds < cur) best.set(b.key, e.seconds);
    }
  }

  const marks = new Map<Id, RecordMarkLike>();
  for (const e of entries) {
    if (!Number.isFinite(e.seconds)) continue;
    const held = e.beaten.find((b) => e.seconds <= (best.get(b.key) ?? -Infinity));
    if (held) marks.set(e.id, { kind: held.kind, scope: held.scope });
  }
  return marks;
}
