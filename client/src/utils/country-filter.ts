import React from 'react';
import { HOME_REGION } from './constants/home-region';

/*
 * Фильтр страны витрины (решение Влада 21.12.2026, docs/data-integrity.md Р142): сайт общий,
 * страна — фильтр. Значение одно на весь сайт: alpha-3 (`ISR`, `RUS`) или `all`.
 *
 * Где живёт: `?country=` в адресе (ссылкой можно поделиться), а между страницами — sessionStorage,
 * чтобы выбор не сбрасывался при переходе. Умолчание — своя страна (HOME_REGION); оно в адрес и в
 * хранилище не пишется. Серверу значение уходит ВСЕГДА явно: у старых ручек пустой параметр значит
 * «все страны», у новых — «своя», а явный код одинаков везде. «Израиль» на сервере включает и дни
 * без страны (CountryScope) — так лежит почти вся старая база.
 */

export const COUNTRY_ALL = 'all';
const STORAGE_KEY = 'swimm.country';
const CODE_RE = /^[A-Za-z]{3}$/;

const normalize = (raw: string | null | undefined): string | null => {
  const v = (raw ?? '').trim();
  if (v.toLowerCase() === COUNTRY_ALL) return COUNTRY_ALL;
  return CODE_RE.test(v) ? v.toUpperCase() : null;
};

const readStorage = (): string | null => {
  try {
    return normalize(window.sessionStorage.getItem(STORAGE_KEY));
  } catch {
    return null;
  }
};

const readInitial = (): string => {
  if (typeof window === 'undefined') return HOME_REGION;
  return normalize(new URLSearchParams(window.location.search).get('country')) ?? readStorage() ?? HOME_REGION;
};

let current = readInitial();
const listeners = new Set<() => void>();

/** Текущая страна фильтра: alpha-3 или `all`. */
export const getCountry = (): string => current;

export function setCountry(next: string): void {
  const value = normalize(next) ?? HOME_REGION;
  if (value === current) return;
  current = value;
  try {
    if (value === HOME_REGION) window.sessionStorage.removeItem(STORAGE_KEY);
    else window.sessionStorage.setItem(STORAGE_KEY, value);
  } catch {
    /* хранилище недоступно — выбор живёт до перезагрузки */
  }
  const url = new URL(window.location.href);
  if (value === HOME_REGION) url.searchParams.delete('country');
  else url.searchParams.set('country', value);
  window.history.replaceState(window.history.state, '', `${url.pathname}${url.search}${url.hash}`);
  listeners.forEach((l) => l());
}

const subscribe = (l: () => void) => {
  listeners.add(l);
  return () => {
    listeners.delete(l);
  };
};

/** Страна фильтра как состояние React: компонент перерисуется при смене. */
export const useCountry = (): string => React.useSyncExternalStore(subscribe, getCountry, () => HOME_REGION);

export interface CountryOption {
  code: string;
  name: string;
  competitions: number;
}

let countriesPromise: Promise<CountryOption[]> | null = null;
let countriesCache: CountryOption[] | null = null;

const loadCountries = (): Promise<CountryOption[]> => {
  countriesPromise ??= fetch('/api/countries', { credentials: 'same-origin' })
    .then((r) => (r.ok ? (r.json() as Promise<CountryOption[]>) : []))
    .catch((e) => {
      console.error('Error loading /api/countries', e);
      return [];
    })
    .then((list) => {
      countriesCache = list;
      return list;
    });
  return countriesPromise;
};

/** Страны, у которых есть соревнования (`GET /api/countries`), своя — первой. Пусто, пока грузится. */
export function useCountries(): CountryOption[] {
  const [list, setList] = React.useState<CountryOption[]>(countriesCache ?? []);
  React.useEffect(() => {
    let cancelled = false;
    loadCountries().then((l) => {
      if (!cancelled) setList(l);
    });
    return () => {
      cancelled = true;
    };
  }, []);
  return list;
}
