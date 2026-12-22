/**
 * Какие источники питают показанные записи справочника рекордов — чистые функции без импортов
 * (их гоняет `node --test`, record-sources.test.mjs).
 */

/**
 * Порядок источников в подписи — как в `RecordSources.Order` на сервере плюс прогон по
 * странам. Экспортируется, потому что по нему строят список и другие экраны.
 */
export const RECORD_SOURCE_ORDER = [
  'worldrecords', 'worldrecords-countries', 'wa-masters', 'wa-junior',
  'isrorg-age', 'isrorg-masters', 'rus-junior',
];

/** Домашняя страна: её рекорды пишут ДВОЕ — World Aquatics и федерация (И-13). */
const HOME = 'ISR';

/**
 * Источники — по региону и категории строки. Правила ровно те, по которым импорт раскладывает
 * данные:
 * • `world` + open → отчёт мировых рекордов; masters/junior → свои мировые источники;
 * • `country` ИЗРАИЛЯ → федерация (возрастные, мастерские), а open у него двухозяйный (И-13);
 * • юношеские РОССИИ (`country/RUS/junior`) → страница её федерации;
 * • остальное у других стран → прогон по странам, и только он.
 *
 * Общая, потому что список рекордов показывают четыре экрана (страница пловца, стена клуба,
 * попапы, сравнение стран), и считать источники в каждом заново — это четыре шанса разойтись.
 */
export function recordSources(rows: Array<{
  regionType?: string | null;
  regionCode?: string | null;
  category?: string | null;
  /** Мировой эталон рядом со строкой (карточки «рекорд против мирового»). */
  worldKind?: 'masters' | 'junior' | null;
}>): string[] {
  const used = new Set<string>();

  for (const r of rows) {
    const region = (r.regionType ?? 'country').toLowerCase();
    const category = (r.category ?? 'open').toLowerCase();
    const code = (r.regionCode ?? HOME).toUpperCase();

    if (region === 'world') {
      if (category === 'masters') used.add('wa-masters');
      else if (category === 'junior' || category === 'age') used.add('wa-junior');
      else used.add('worldrecords');
    } else if (code === HOME) {
      if (category === 'age') used.add('isrorg-age');
      else if (category === 'masters') used.add('isrorg-masters');
      else { used.add('worldrecords'); used.add('isrorg-age'); }
    } else if (code === 'RUS' && category === 'junior') {
      used.add('rus-junior');
    } else {
      used.add('worldrecords-countries');
    }

    if (r.worldKind) used.add(r.worldKind === 'junior' ? 'wa-junior' : 'wa-masters');
  }

  return RECORD_SOURCE_ORDER.filter((s) => used.has(s));
}
