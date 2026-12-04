/**
 * Курс соревнования — то, что приезжает с сервера в `pool_type`: `25m` | `50m` | `openwater`.
 * Чистый модуль без зависимостей (его тестирует `course.test.mjs`); наружу методы торчат через
 * `HelperNormative` / `Helper`.
 *
 * Площадка у соревнования — отдельное поле БД (`Competitions.WaterKind`), но на проводе едет
 * один токен: см. docs/plans/open-water-course-plan.md.
 */

export type PoolType = '25m_pool' | '50m_pool';

/** Бассейн известной длины или «не бассейн» (открытая вода, пусто, мусор). */
export type CourseKind = PoolType | 'not_pool';

/**
 * ⚠ Возвращает `CourseKind`, а не `PoolType`: третий член `'not_pool'` нормативное дерево и
 * справочник рекордов НЕ принимают по типу, поэтому забыть исключение нельзя — `tsc` укажет
 * каждое место, где уровень или рекорд берут без проверки бассейна. Раньше пустое и незнакомое
 * значение молча становилось «50 м», и морской заплыв получил бы уровни 50-метрового бассейна.
 */
export function resolveCourse(poolType: unknown): CourseKind {
  const value = poolType === null || poolType === undefined ? '' : String(poolType).trim().toLowerCase();
  if (value === '25' || value === '25m' || value === '25m_pool') return '25m_pool';
  if (value === '50' || value === '50m' || value === '50m_pool') return '50m_pool';
  return 'not_pool';
}

/** Курс — бассейн известной длины (сужает тип до `PoolType`). */
export function isPool(course: CourseKind): course is PoolType {
  return course !== 'not_pool';
}

/** Токен курса — открытая вода. */
export function isOpenWater(poolType: unknown): boolean {
  return String(poolType ?? '').trim().toLowerCase() === 'openwater';
}

/**
 * Длина бассейна ТРЕНИРОВКИ. Открытой воды у тренировочных таблиц нет, а пустое и незнакомое
 * значение там исторически читалось как 50 м — сохраняем это только здесь.
 * Для соревнований не использовать.
 */
export function resolveTrainingPool(poolType: unknown): PoolType {
  const course = resolveCourse(poolType);
  if (course !== 'not_pool') return course;
  return String(poolType ?? '').includes('25') ? '25m_pool' : '50m_pool';
}

/**
 * Подпись курса для витрины: «Open water», «25m pool», «50m pool»; пусто — пустая строка.
 * Единственное место, где курс превращается в текст (как время — только через UI_SwimTime):
 * сырое «pool_type + pool» у открытой воды дало бы «openwater pool».
 */
/**
 * Короткая подпись курса для мест, где бассейн пишется токеном («25m», «50m»): открытая вода —
 * «Open water», остальное как есть. Сырой `openwater` в видимый интерфейс не выводим нигде.
 */
export function courseShortLabel(poolType: unknown): string {
  const value = poolType === null || poolType === undefined ? '' : String(poolType).trim();
  return isOpenWater(value) ? 'Open water' : value;
}

export function poolLabel(poolType: unknown): string {
  const value = poolType === null || poolType === undefined ? '' : String(poolType).trim();
  if (!value) return '';
  if (isOpenWater(value)) return 'Open water';
  const course = resolveCourse(value);
  if (course === 'not_pool') return value;
  return course === '25m_pool' ? '25m pool' : '50m pool';
}
