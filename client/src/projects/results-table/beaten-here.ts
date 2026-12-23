/**
 * «Beaten here» в карточке ISR Age Records: рекорд ступени уже побит на открытом соревновании,
 * а справочник федерации ещё показывает старое время (Влад, 23.12.2026, 16923: вечерний финал
 * 01:00.18 быстрее табличного 01:01.29, но рекорд забрал утренний 01:00.01).
 *
 * Рекорды не пересчитываем: берём готовый список New records с сервера
 * (`CompetitionRecordsDetector`). Чистый модуль, без импортов — под юнит-тест.
 */

/** Нужные поля `OverviewRecord`. */
export interface BeatenRecordSource {
  kind: string;
  style_name: string;
  distance: string;
  gender: string;
  time: string;
  suspect_reason?: string | null;
  holder_name: string;
  result_id: number | null;
}

export interface BeatenHere {
  time: string;
  holder: string;
  /** Раунд заплыва словом; null — раунда нет или строка не загружена. */
  round: string | null;
}

const ROUND_WORDS: Record<string, string> = {
  prelim: 'prelim',
  'timed-final': 'age final',
  final: 'final',
};

const toMs = (time: string): number => {
  const ms = time.split(':').reduce((sum, part) => sum * 60 + Number(part), 0) * 1000;
  return Number.isFinite(ms) ? Math.round(ms) : NaN;
};

/**
 * Новый рекорд ступени `age` на этом соревновании; null — его нет, строка под вопросом (Р76)
 * или справочник уже обновлён (время не быстрее табличного).
 */
export function beatenHere(
  records: readonly BeatenRecordSource[],
  cell: { gender: string; styleName: string; styleLen: string | number; age: string; currentTime: string },
  roundByResultId: ReadonlyMap<number, string | null | undefined>,
): BeatenHere | null {
  const current = toMs(cell.currentTime);
  const hit = records.find((r) =>
    r.kind === `Age ${cell.age} record`
    && !r.suspect_reason
    && r.gender === cell.gender
    && r.style_name === cell.styleName
    && r.distance.replace(/m$/, '') === String(cell.styleLen).replace(/m$/, '')
    && toMs(r.time) < current);
  if (!hit) return null;

  const round = hit.result_id != null ? roundByResultId.get(hit.result_id) : null;
  return { time: hit.time, holder: hit.holder_name, round: (round && ROUND_WORDS[round]) || null };
}
