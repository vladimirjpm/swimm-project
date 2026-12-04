import { useState, useEffect, useCallback, useRef } from 'react';
import { AllUserMediaDto } from './use-all-my-media';
import type { SwimCardSwim } from '../components/swim-card/swim-card-swim';

export type { SwimCardSwim };

// ── Types — DTO GET /api/me/swims (My media v3, swim-centric) ────────────────

/** Медиа в контексте страницы swims — тот же UserMediaDto + реакции. */
export interface SwimMediaDto extends AllUserMediaDto {
  likes_count: number;
  my_like: boolean;
}

export interface MySwimmerDto {
  id: number;
  name: string;
  is_primary: boolean;
}

/** Заплыв My media: поля общей карточки (`SwimCardSwim`) + реакции и медиа. */
export interface MySwimDto extends SwimCardSwim {
  congrats_count: number;
  my_cheer: boolean;
  media: SwimMediaDto[];
}

export interface MySwimsResponse {
  swimmers: MySwimmerDto[];
  /** Стартовые годы сезонов (сентябрь–август), по убыванию. */
  seasons: number[];
  /** Показаны все сезоны сразу (пункт «All» селектора). */
  all_seasons: boolean;
  season: number;
  swims: MySwimDto[];
  competition_media: SwimMediaDto[];
  unlinked_media: SwimMediaDto[];
}

const EMPTY: MySwimsResponse = {
  swimmers: [], seasons: [], all_seasons: false, season: 0, swims: [], competition_media: [], unlinked_media: [],
};

export { seasonLabel } from '../../utils/helpers/season-helper';

/**
 * Заплывы favorite-пловцов за сезон + медиа + реакции — GET /api/me/swims.
 * season=null → сервер берёт текущий; reload после add/remove медиа —
 * агрегат дешёвый, точечный merge не оправдан.
 */
export function useMySwims(season: number | 'all' | null) {
  const [data, setData] = useState<MySwimsResponse>(EMPTY);
  const [loading, setLoading] = useState(true);

  const mountedRef = useRef(true);
  useEffect(() => {
    mountedRef.current = true;
    return () => { mountedRef.current = false; };
  }, []);

  const load = useCallback(async () => {
    setLoading(true);
    try {
      const url = season != null ? `/api/me/swims?season=${season}` : '/api/me/swims';
      const r = await fetch(url, { credentials: 'include' });
      if (!r.ok) { if (mountedRef.current) { setData(EMPTY); setLoading(false); } return; }
      const d: MySwimsResponse = await r.json();
      if (mountedRef.current) { setData(d); setLoading(false); }
    } catch {
      if (mountedRef.current) { setData(EMPTY); setLoading(false); }
    }
  }, [season]);

  useEffect(() => { load(); }, [load]);

  return { data, loading, reload: load };
}

// ── Реакции: идемпотентные тогглы (сервер отвечает итогом {count, mine}) ─────

let cachedToken: string | null = null;

async function antiforgeryToken(): Promise<string | null> {
  if (cachedToken) return cachedToken;
  try {
    const r = await fetch('/api/antiforgery/token', { credentials: 'include' });
    if (!r.ok) return null;
    cachedToken = (await r.json()).token ?? null;
    return cachedToken;
  } catch {
    return null;
  }
}

async function toggleReaction(url: string, on: boolean): Promise<{ count: number; mine: boolean } | null> {
  const token = await antiforgeryToken();
  if (!token) return null;
  try {
    const r = await fetch(url, {
      method: on ? 'POST' : 'DELETE',
      credentials: 'include',
      headers: { 'X-XSRF-TOKEN': token },
    });
    if (!r.ok) { cachedToken = null; return null; }
    return await r.json();
  } catch {
    cachedToken = null;
    return null;
  }
}

export const toggleLike = (mediaId: number, on: boolean) => toggleReaction(`/api/media/${mediaId}/like`, on);
// Поздравить с заплывом — НЕ здесь: на `/my-media` 🎉 только показывается (страница про своих
// пловцов, решение Влада 08.09.2026). Кнопка живёт в протоколе и `SwimRow` — `UI_CheerButton`
// со своим хранилищем `hooks/useCheers.ts` (этап 1, 25.10.2026).
