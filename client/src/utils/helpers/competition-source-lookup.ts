// Поиск соревнования в списке /api/competitions по тому, что названо в адресе страницы.
// Модуль без исполняемых импортов — ради юнит-теста (competition-source-lookup.test.mjs).

import type { CompetitionSource } from './competition-source';

type LookupSource = Pick<CompetitionSource, 'kind' | 'id' | 'day_ids'>;

/** Соревнование, названное в адресе: `/competitions/{id|last}` (легаси `?competitionId=`) или `?eventId=`. */
export type UrlCompetition = { competitionId: string | null; eventId: string | null };

/**
 * Источник для адреса `/competitions/{id}`. Однодневное — оно само. День многодневки в списке
 * отдельной записью не живёт (событие свёрнуто), поэтому его ищем по `day_ids` события и
 * открываем ВСЁ событие: адрес дня приходит из поиска, sitemap и по номеру isr.org.il
 * (OrgCompId лежит на одном дне), а один день читался как «не хватает заплывов» —
 * чемпионат 6594: день 1 = 43 строки из 3968 (08.11.2026).
 */
export const findSourceForCompetitionId = <T extends LookupSource>(
  sources: T[],
  competitionId: string,
): T | undefined =>
  sources.find((s) => s.kind === 'competition' && String(s.id) === competitionId)
  ?? sources.find((s) => s.kind === 'event' && (s.day_ids ?? []).some((d) => String(d) === competitionId));

/** Источник из адреса; `last` — первый в списке (он отсортирован по дате desc). */
export const findSourceFromUrl = <T extends LookupSource>(
  sources: T[],
  { competitionId, eventId }: UrlCompetition,
): T | undefined => {
  if (competitionId === 'last') return sources[0];
  if (eventId) return sources.find((s) => s.kind === 'event' && String(s.id) === eventId);
  return competitionId ? findSourceForCompetitionId(sources, competitionId) : undefined;
};
