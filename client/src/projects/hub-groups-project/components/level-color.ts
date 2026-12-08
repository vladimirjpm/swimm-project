import type { HubGroupLevel } from '../types';

/**
 * Цвет уровня по рангу, когда тренер свой не выбрал (docs/plans/lane-plans-plan.md).
 * Один источник для карточки Levels и будущей доски дорожек — чтобы «Advanced» был одного
 * цвета везде. Точки и полоски на обеих темах, поэтому насыщенные средние тона.
 */
const RANK_COLORS = [
  '#e53935', '#fb8c00', '#fdd835', '#43a047', '#1e88e5', '#8e24aa',
  '#00acc1', '#6d4c41', '#d81b60', '#7cb342', '#3949ab', '#546e7a',
];

export function rankColor(rank: number): string {
  return RANK_COLORS[(Math.max(rank, 1) - 1) % RANK_COLORS.length];
}

export function levelColor(level: Pick<HubGroupLevel, 'rank' | 'color'>): string {
  return level.color || rankColor(level.rank);
}

/**
 * Цвет текста на заливке цветом уровня: тёмный на светлой (жёлтый, салатовый), белый на тёмной.
 * Цвет уровня одинаков в обеих темах, поэтому и текст на нём от темы не зависит. Не «#rrggbb» —
 * `--deep-accent-ink`, как раньше.
 */
export function levelInk(color: string): string {
  const m = /^#([0-9a-f]{6})$/i.exec(color.trim());
  if (!m) return 'var(--deep-accent-ink)';
  const n = parseInt(m[1], 16);
  const lin = (c: number) => { const s = c / 255; return s <= 0.03928 ? s / 12.92 : ((s + 0.055) / 1.055) ** 2.4; };
  const lum = 0.2126 * lin((n >> 16) & 255) + 0.7152 * lin((n >> 8) & 255) + 0.0722 * lin(n & 255);
  // Порог по контрасту: с белым (1.05/(L+.05)) и с #04182b (~(L+.05)/.06) — какой выше.
  return 1.05 / (lum + 0.05) >= (lum + 0.05) / 0.06 ? '#ffffff' : '#04182b';
}
