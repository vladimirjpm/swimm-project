import React from 'react';
import Helper from '../../../utils/helpers/data-helper';
import { useRegionRecords, RegionRecord } from '../../../hooks/useRegionRecords';
import UI_RecordsChecked, { recordSources } from '../../components/mix/records-checked/records-checked';
import { RECORD_PENDING_LABEL } from '../../components/mix/record-pending-chip/record-pending-chip';
import { recordBandLabel } from '../../../utils/helpers/record-band';
import UI_GenderAgeTable, { GenderAgeEntry, GenderAgeRow } from '../../components/mix/gender-age-table/gender-age-table';

/**
 * Рекорд страны над результатами ЧУЖОГО (не израильского) старта: «🏅 RUS Records».
 *
 * Стоит на месте «ISR Age Records» (docs/plans/rus-age-records-handoff.md). Блоки сверху вниз,
 * каждый рисуется, только если у страны есть такие строки по этой дисциплине:
 *  • абсолютный рекорд — `open`;
 *  • юношеский, один на полосу — `junior` (Россия: девушки ≤17, юноши ≤18);
 *  • по возрастам — `age`. Сейчас их нет ни у одной чужой страны: появятся в справочнике —
 *    покажутся сами.
 * Нет ни одной строки — карточки нет; выдавать израильские рекорды за чужие нельзя.
 */

interface NationalRecordsCardProps {
  /** Страна соревнования, alpha-3. */
  region: string;
  gender: string;
  poolType: string;
  styleName: string;
  styleLen: string | number;
}

function toEntry(r: RegionRecord): GenderAgeEntry {
  return {
    firstName: r.holder_name ?? '',
    club: r.club ?? undefined,
    value: r.time,
    date: r.record_date ?? undefined,
    quality: r.issue_reason ? { kind: 'record', reason: r.issue_reason } : null,
    // Рекорд страны медленнее мирового своего же пловца — источник ещё не обновил.
    note: r.pending_update ? RECORD_PENDING_LABEL : null,
  };
}

function NationalRecordsCard({ region, gender, poolType, styleName, styleLen }: NationalRecordsCardProps) {
  const enabled = !!styleName && !!styleLen;
  // Без категории: у чужой страны записей немного (Россия — 180), одного запроса хватает на всё.
  const { data } = useRegionRecords(region, null, enabled);
  if (!enabled || !data) return null;

  // Бассейн не выбран — по строке на каждый: время в 25 и 50 м несравнимо.
  const pools = poolType === 'all'
    ? ['50m', '25m']
    : [Helper.resolvePoolType(poolType) === '25m_pool' ? '25m' : '50m'];
  const selectedGender = Helper.resolveGender(gender);
  const showsGender = (g: string) => gender === 'all' || selectedGender === 'none' || selectedGender === g;

  const discipline = data.filter((r) => r.region_code === region && pools.includes(r.pool_type)
    && showsGender(r.gender) && r.style === styleName && r.distance === `${styleLen}m`);

  const toRow = (label: string, records: RegionRecord[]): GenderAgeRow => {
    const male = records.find((r) => r.gender === 'male');
    const female = records.find((r) => r.gender === 'female');
    return { age: label, male: male && toEntry(male), female: female && toEntry(female) };
  };
  const byPool = (records: RegionRecord[]) => pools
    .map((pool) => toRow(pool, records.filter((r) => r.pool_type === pool)))
    .filter((r) => r.male || r.female);

  const open = discipline.filter((r) => r.category === 'open');
  const junior = discipline.filter((r) => r.category === 'junior');
  const byAge = discipline.filter((r) => r.category === 'age');
  const shown = [...open, ...junior, ...byAge].filter((r) => r.gender === 'male' || r.gender === 'female');
  if (shown.length === 0) return null;

  // Полосы у юношей и девушек разные, поэтому они в заголовках колонок, а не в строке.
  const juniorLabel = (g: 'male' | 'female') => {
    const band = junior.find((r) => r.gender === g)?.age_key;
    return `${g === 'male' ? '♂' : '♀'} JUNIOR${band ? ` ${recordBandLabel(band)}` : ''}`;
  };
  const table = { showDate: true, ageColWidth: 52, ageColWidthMobile: 34 };

  return (
    <div
      className="bg-white dark:bg-[#161b24] border border-[#e9edf3] dark:border-[#28344a] rounded-2xl mb-4 p-3.5 sm:p-5"
      style={{ boxShadow: '0 1px 3px rgba(20,28,45,0.05)' }}
    >
      <div className="mb-3 flex items-center gap-2">
        <span className="text-[15px] sm:text-lg shrink-0">🏅</span>
        <span className="text-[13.5px] sm:text-[16px] font-extrabold text-[#1a1a1a] dark:text-[#dbe8fb]">{`${region} Records`}</span>
        {/* Рядом есть юношеские — «all ages» относилось бы и к ним. */}
        {shown.length === open.length && (
          <span className="text-[10px] sm:text-[11px] font-bold text-[#aab0bd]">all ages</span>
        )}
      </div>
      <div className="flex flex-col gap-3">
        <UI_GenderAgeTable {...table} rows={byPool(open)} menLabel="♂ MAN" womenLabel="♀ WOMAN" ageLabel="POOL" />
        <UI_GenderAgeTable
          {...table}
          rows={byPool(junior)}
          menLabel={juniorLabel('male')}
          womenLabel={juniorLabel('female')}
          ageLabel="POOL"
        />
        {pools.map((pool) => {
          const inPool = byAge.filter((r) => r.pool_type === pool);
          const ages = [...new Set(inPool.map((r) => r.age_key))].sort((a, b) => parseInt(a, 10) - parseInt(b, 10));
          return (
            <UI_GenderAgeTable
              key={pool}
              {...table}
              rows={ages.map((age) => toRow(age, inPool.filter((r) => r.age_key === age)))}
              // Два бассейна — две таблицы, и бассейн подписан у каждой.
              ageLabel={pools.length > 1 ? `AGE ${pool}` : 'AGE'}
            />
          );
        })}
      </div>
      <UI_RecordsChecked
        sources={recordSources(shown.map((r) => ({ regionType: 'country', regionCode: region, category: r.category })))}
        className="mt-2.5 text-[10px] sm:text-[11px] text-[#aab0bd]"
      />
    </div>
  );
}

export default NationalRecordsCard;
