// Клубный зачёт без очков (решение 24.12.2026): в протоколе очков нет — чемпиона нет.
// Правила — docs/competition-overview-cards.md, «Top clubs». Тест — top-clubs-model.test.mjs.

/** Есть ли в списке хоть один клуб с очками. Нет — список стоит по медалям (так его отдаёт сервер). */
export function hasClubPoints(clubs: readonly { points: number }[]): boolean {
  return clubs.some((c) => c.points > 0);
}

/** Клуб-чемпион: первый в зачёте, но только если очки вообще есть. */
export function championClub<T extends { points: number }>(clubs: readonly T[]): T | null {
  return hasClubPoints(clubs) ? clubs[0] : null;
}
