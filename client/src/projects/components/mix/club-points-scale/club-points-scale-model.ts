// Подпись шкалы клубных очков рядом с кнопкой «Points system» — на Top clubs (Overview) и на
// табе Clubs (решение Влада 29.11.2026: «добавь подпись шкалы на Clubs и Overview»). Строится
// ТОЛЬКО из данных правила (`club_points_rules` overview) — чисел в коде нет.
// Тест — club-points-scale-model.test.mjs (`npm --prefix client test`).

/** Минимум полей правила, нужный подписи (подмножество `ClubPointsRule` overview). */
export interface ScaleRule {
  version: string;
  description: string | null;
  default_points: number;
  max_scoring_place: number | null;
  relay_multiplier: number;
  points_by_place: { place: number; points: number }[];
  /** Способ зачёта: 'places' (по умолчанию) | 'swimmer-points' — сумма очков пловцов из протокола. */
  method?: string;
  /** Пояснение правила для посетителя (из чего сложены очки); пусто — стандартное. */
  note?: string | null;
}

/** Правило складывает очки пловцов из протокола — шкалы «место → очки» у него нет. */
export function isSwimmerPointsRule(rule: ScaleRule | null | undefined): boolean {
  return rule?.method === 'swimmer-points';
}

/** Пояснение единственного правила выборки (`note`) — для чипа «Unofficial». */
export function unofficialRuleNote(rules: readonly ScaleRule[] | null | undefined): string | null {
  if (!rules || rules.length !== 1) return null;
  return rules[0].note?.trim() || null;
}

/** Сколько первых значений шкалы показывать в подписи. */
const HEAD = 3;

/**
 * «30-28-26 … top 24 · relays ×2». Несколько правил (сезонная выборка с разными
 * регламентами) — «2 scales»: склеивать их в одну строку значило бы соврать. Правила нет —
 * null (подписи и кнопки нет: очки не начисляются).
 */
export function clubPointsScaleLabel(rules: readonly ScaleRule[] | null | undefined): string | null {
  if (!rules || rules.length === 0) return null;
  if (rules.length > 1) return `${rules.length} scales`;

  const rule = rules[0];
  // Способ задаёт правило страны: у «суммы очков пловцов» шкалы нет вовсе.
  if (isSwimmerPointsRule(rule)) return 'sum of swimmers\' points';
  const places = [...rule.points_by_place].sort((a, b) => a.place - b.place);
  const parts: string[] = [];

  if (places.length === 0) {
    parts.push(`${rule.default_points} pts per swim`);
  } else {
    const head = places.slice(0, HEAD).map((p) => p.points).join('-');
    const top = rule.max_scoring_place ?? places[places.length - 1].place;
    parts.push(`${places.length > HEAD ? `${head} …` : head} top ${top}`);
  }

  if (rule.relay_multiplier !== 1) parts.push(`relays ×${rule.relay_multiplier}`);
  return parts.join(' · ');
}

/**
 * Пояснение к неофициальному зачёту (чип «Unofficial»): шкалу выбрали мы, это наша шкала по
 * умолчанию. Откуда она — из описания самого правила (`/Admin/PointsRules`), а не строкой
 * в коде: поменяли регламент — поменялось и пояснение.
 */
export function unofficialScaleNote(rules: readonly ScaleRule[] | null | undefined): string | null {
  if (!rules || rules.length !== 1) return null;
  const own = rules[0].note?.trim();
  if (own) return own;
  const desc = rules[0].description?.trim();
  return desc
    ? `Unofficial — scored by our default scale (${desc}).`
    : `Unofficial — scored by our default scale (${rules[0].version}).`;
}
