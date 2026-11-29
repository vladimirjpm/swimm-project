import Helper from '../../utils/helpers/data-helper';
import { Result } from '../../utils/interfaces/results';

/**
 * Параметры поиска строки в справочнике рекордов — для бейджа «HOLDER» (пловец ДЕРЖИТ рекорд,
 * сверка по имени). Эстафетам этот бейдж не ставится, поэтому эстафетных правил здесь нет.
 *
 * Бейдж «рекорд побит здесь» клиент больше НЕ считает: он приезжает в строке (`res.record`)
 * с сервера — тот же детектор, что у карточки «New records», по всему соревнованию
 * (вариант A, 29.11.2026; docs/competition-overview-cards.md, «Бейдж рекорда в строке»).
 */
export function recordParamsOf(res: Result, isMastersSource: boolean) {
  const isMaster = Helper.isResultMasters(isMastersSource, res.event_style_age);
  const resolvedGender = Helper.resolveGender(res.event_style_gender);
  // Пол из названия события (поля gender в данных нет), затем 'male'.
  const rowGender = Helper.resolveGenderFromEvent(res.event_name || res.event, res.event_style_gender);
  const genderForRecord = resolvedGender !== 'none' ? resolvedGender : (rowGender !== 'none' ? rowGender : 'male');

  return {
    gender: genderForRecord,
    poolType: res.pool_type,
    styleName: res.event_style_name,
    distance: `${res.event_style_len}m`,
    // Ключ поиска в справочнике — по оси RecordAgeAxis, а не возраст пловца:
    // иначе бейдж строки разойдётся с карточкой «New records» (её считает сервер).
    age: Helper.recordStepAge(res),
    isMasters: isMaster,
  };
}
