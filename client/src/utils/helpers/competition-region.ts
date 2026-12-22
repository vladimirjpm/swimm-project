/**
 * Чья страна у открытого протокола — по ней выбирают рекорды над таблицей результатов.
 *
 * Правило Р142 п. 7: страна берётся у СОРЕВНОВАНИЯ, не у пловца; не задана — своя (`home`).
 * Источник знает страну сразу и при пустом срезе фильтров; строки — запас для группы и прямой
 * ссылки вне списка. В строках несколько стран (результаты группы) — тоже своя.
 *
 * Модуль без импортов — ради `node --test`.
 */
export function competitionRegion(
  sourceCountry: string | null | undefined,
  rows: ReadonlyArray<{ competition_country?: string | null }>,
  home: string,
): string {
  const code = (raw: string | null | undefined) => (raw ?? '').trim().toUpperCase() || home;

  if (sourceCountry != null) return code(sourceCountry);
  if (rows.length === 0) return home;

  const first = code(rows[0].competition_country);
  return rows.every((r) => code(r.competition_country) === first) ? first : home;
}
