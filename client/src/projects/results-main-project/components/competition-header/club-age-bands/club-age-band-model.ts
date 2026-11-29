// Чистая логика ряда возрастных категорий таба Clubs (решения Влада 28–29.11.2026).
// Категорию строки и список кнопок считает СЕРВЕР (AgeBandRule): `age_band` у строки
// /api/results, `club_age_bands` у overview. Клиент только выбирает и фильтрует по ключу.
// Тест — club-age-band-model.test.mjs (`npm --prefix client test`).

/** Минимум, что модели нужно от кнопки (`ClubAgeBand` overview). */
export interface AgeBandOption {
  key: string;
}

/** Чтение ?band= (null — нет). */
export function readBandParam(search: string): string | null {
  const v = new URLSearchParams(search).get('band');
  return v && v.trim() ? v.trim() : null;
}

/** Адрес с ?band= (null — убрать); остальные параметры не трогаются. */
export function withBandParam(href: string, band: string | null): string {
  const url = new URL(href);
  if (band) url.searchParams.set('band', band);
  else url.searchParams.delete('band');
  return url.toString();
}

/**
 * Выбранная категория, если она есть среди кнопок этой выборки; иначе «All» (null).
 * Так ?band= из ссылки на другое соревнование или день без такой категории не оставляет
 * пустой зачёт без видимой причины.
 */
export function effectiveBand(bands: readonly AgeBandOption[] | undefined, band: string | null): string | null {
  if (!band || !bands || bands.length === 0) return null;
  return bands.some((b) => b.key === band) ? band : null;
}

/** Строка результата в категории: «All» (null) — любая; иначе только с тем же `age_band`. */
export function inBand(row: { age_band?: string | null }, band: string | null): boolean {
  return band == null || row.age_band === band;
}
