/**
 * Уровень нагрузки чипа → класс цвета (хендофф 14.12 §3): `V1…V5` → `is-v1…is-v5`, любой другой
 * («V0», «V7», «Sprint») → базовый `is-v`. Цвет класса задают параметры `--wp-v1…--wp-v5`, `--wp-v`
 * в `workout-print.css`; здесь — только выбор класса. Слово главного сета («מרכזי» / «Main») — не V,
 * класса уровня не получает.
 */
const V_LABEL = /^V([1-5])$/;

export function vLevelClass(label: string): string {
  const m = V_LABEL.exec(label.trim());
  return m ? `is-v${m[1]}` : 'is-v';
}
