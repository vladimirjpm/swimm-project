import Helper from '../../utils/helpers/data-helper';
import HelperNormative from '../../utils/helpers/helper-normative';
import { Result } from '../../utils/interfaces/results';
import { pickRecordMarks, RecordMarkLike } from './record-best-marks-model';

/**
 * Параметры поиска строки в справочнике рекордов. Одни и те же для бейджа «держатель» и для
 * бейджа «время рекорда», и для прохода по всей таблице (`recordTimeMarksOf`) — поэтому вынесены.
 *
 * Эстафета (Э4б): пол — только известный (male/female/mixed), «none» = не знаем, и бейджа нет;
 * ступень — по старшему участнику. Мастерс-эстафет в справочнике нет. Всё — зеркало сервера,
 * иначе строка спорит с «New records».
 */
export function recordParamsOf(res: Result, isMastersSource: boolean) {
  const isMaster = Helper.isResultMasters(isMastersSource, res.event_style_age);
  const resolvedGender = Helper.resolveGender(res.event_style_gender);
  // Пол из названия события (поля gender в данных нет), затем 'male'.
  const rowGender = Helper.resolveGenderFromEvent(res.event_name || res.event, res.event_style_gender);
  const genderForRecord = resolvedGender !== 'none' ? resolvedGender : (rowGender !== 'none' ? rowGender : 'male');
  const relayGender = res.is_relay && ['male', 'female', 'mixed'].includes(res.event_style_gender)
    ? res.event_style_gender
    : null;
  const relayNoRecord = !!res.is_relay && (relayGender == null || isMaster);

  return {
    relayNoRecord,
    params: {
      gender: relayGender ?? genderForRecord,
      poolType: res.pool_type,
      styleName: res.event_style_name,
      distance: `${res.event_style_len}m`,
      // Ключ поиска в справочнике — по оси RecordAgeAxis, а не возраст пловца:
      // иначе бейдж строки разойдётся с карточкой «New records» (её считает сервер).
      age: res.is_relay ? Helper.relayRecordStepAge(res) : Helper.recordStepAge(res),
      isMasters: isMaster,
    },
  };
}

/**
 * Бейдж «время рекорда» для каждой строки таблицы: рекорд держит только самое быстрое время
 * среди строк с тем же рекордом (см. `pickRecordMarks`). Помеченный админом заплыв (ошибка
 * протокола) рекорда не держит и в сравнении не участвует — как на сервере.
 */
export function recordTimeMarksOf(rows: Result[], isMastersSource: boolean): Map<Result, RecordMarkLike> {
  return pickRecordMarks(rows.flatMap((res) => {
    if (res.suspect_reason) return [];
    const { relayNoRecord, params } = recordParamsOf(res, isMastersSource);
    if (relayNoRecord) return [];
    const beaten = HelperNormative.recordMarksForTime({ time: res.time, ...params });
    if (beaten.length === 0) return [];
    return [{ id: res, seconds: Helper.parseTimeToSeconds(res.time), beaten }];
  }));
}
