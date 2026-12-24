// Клубный зачёт без очков (решение 24.12.2026): в протоколе очков нет — чемпиона нет.
// Правила — docs/competition-overview-cards.md, «Top clubs». Тест — top-clubs-model.test.mjs.

/** Есть ли в списке хоть один клуб с очками. Нет — список стоит по медалям (так его отдаёт сервер). */
export function hasClubPoints(clubs: readonly { points: number }[]): boolean {
  return clubs.some((c) => c.points > 0);
}

interface LeaderFields { points: number; gold: number; silver: number; bronze: number }

/** Кто стоит в витрине справа и за что: чемпион по очкам или первые в медальном зачёте. */
export interface ClubLeaders<T> { by: 'points' | 'medals'; clubs: T[] }

/** Больше стольких равных по медалям — лидера нет: витрина стала бы вторым списком. */
const MAX_TIED_LEADERS = 3;

/**
 * Очки есть — чемпион, первый в зачёте. Очков нет ни у кого — первые по медалям (золото, серебро,
 * бронза); равные стоят вместе. Нет золота, наград (`hasAwards`) или равных слишком много — null.
 */
export function clubLeaders<T extends LeaderFields>(clubs: readonly T[], hasAwards: boolean): ClubLeaders<T> | null {
  if (hasClubPoints(clubs)) return { by: 'points', clubs: [clubs[0]] };

  const first = clubs[0];
  if (!hasAwards || !first?.gold) return null;
  const tied = clubs.filter((c) =>
    c.gold === first.gold && c.silver === first.silver && c.bronze === first.bronze);
  return tied.length <= MAX_TIED_LEADERS ? { by: 'medals', clubs: tied } : null;
}
