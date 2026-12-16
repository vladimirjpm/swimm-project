import React, { useEffect, useState } from 'react';
import RecordsHelper, { maxUpdatedAtLabel } from '../../../utils/helpers/records-helper';
import { HOME_REGION, HOME_REGION_LABEL } from '../../../utils/constants/home-region';
import { routes, type NormativesQuery } from '../../../utils/routes';
import UI_RecordsChecked from '../../components/mix/records-checked/records-checked';
import { type Gender, type PoolType, strokeLabel, fmt } from '../../components/popup/normative/normative-model';
import {
  CAT_LIGHT, CAT_DARK, UI_LIGHT, UI_DARK, STROKES, medStyle,
} from '../../components/popup/normative/normative-tokens';
import { useNormativeTable } from '../../components/popup/normative/use-normative-table';

/**
 * Карточка страницы `/normatives`: фильтры (бассейн, обычные/мастерсы, стиль, полоса) и матрица
 * «дистанция × уровень» с рекордами WR/NR. Всё считает `useNormativeTable` — общий с попапом
 * «Normative Info»; здесь нет «своего» пловца, поэтому ни подсветки YOU, ни пейджера уровней.
 * На телефоне матрица листается вбок, колонка дистанции остаётся на месте.
 */

/** Полоса мастерсов по умолчанию — та же, что у попапа. */
const DEFAULT_AGE_GROUP = '25-29';

/** Что значит подпись уровня — строка под таблицей. */
const LEVEL_NOTES: [string, string][] = [
  ['MSMK', 'Master of Sport, International Class'],
  ['MS', 'Master of Sport'],
  ['KMS', 'Candidate for Master of Sport'],
  ['I · II · III', 'adult classes'],
  ['1y · 2y · 3y', 'youth classes'],
];

/** Источники рекордов в колонках WR/NR — для подписи «checked …» (pre-push правило 12). */
const SOURCES_OPEN = ['worldrecords', 'isrorg-age'];
const SOURCES_MASTERS = ['wa-masters', 'isrorg-masters'];

function NormativesTable({ initial, dark }: { initial: NormativesQuery; dark: boolean }) {
  const C = dark ? CAT_DARK : CAT_LIGHT;
  const U = dark ? UI_DARK : UI_LIGHT;
  const accent = C.adult.accent;

  const [masters, setMasters] = useState(initial.masters);
  const {
    poolType, setPoolType,
    stroke, setStroke,
    selectedAgeGroup, setSelectedAgeGroup,
    availableAgeGroups,
    maleStyle, femaleStyle,
    allDistanceKeys,
    ladder,
    useMastersBandRecords, fmtRecord, recordsUpdatedLabel,
  } = useNormativeTable({
    styleName: initial.stroke ?? 'freestyle',
    poolType: initial.poolType ?? '25m',
    isMasters: masters,
    normativeAgeGroup: initial.ageGroup ?? DEFAULT_AGE_GROUP,
  });

  // Полоса из адреса, которой нет в справочнике, даёт пустую таблицу — берём первую настоящую.
  const ageGroup = masters
    ? ([selectedAgeGroup, DEFAULT_AGE_GROUP].find((ag) => availableAgeGroups.includes(ag)) ?? availableAgeGroups[0] ?? '')
    : '';
  useEffect(() => {
    if (masters && ageGroup && ageGroup !== selectedAgeGroup) setSelectedAgeGroup(ageGroup);
  }, [masters, ageGroup, selectedAgeGroup, setSelectedAgeGroup]);

  // Адрес — носитель среза: перезагрузка и присланная ссылка дают тот же экран.
  useEffect(() => {
    const next = routes.normatives({
      stroke, poolType: poolType === '50m_pool' ? '50m' : '25m', masters, ageGroup,
    });
    window.history.replaceState(null, '', next);
  }, [stroke, poolType, masters, ageGroup]);

  const hasMasters = Object.keys(RecordsHelper.getMastersStandards().normatives ?? {}).length > 0;

  const label: React.CSSProperties = {
    fontSize: 11, fontWeight: 800, letterSpacing: '.06em', color: U.label, textTransform: 'uppercase',
  };
  const chip = (active: boolean): React.CSSProperties => ({
    fontSize: 13, fontWeight: 700, padding: '7px 14px', borderRadius: 10, cursor: 'pointer',
    whiteSpace: 'nowrap', transition: 'all .18s ease',
    border: `1.5px solid ${active ? accent : U.cardBorder}`,
    background: active ? accent : U.subtle,
    color: active ? '#fff' : U.text,
  });
  const pill = (g: Gender): React.CSSProperties => ({
    borderRadius: 8, padding: '5px 4px', textAlign: 'center', fontSize: 13, fontWeight: 700,
    fontVariantNumeric: 'tabular-nums', whiteSpace: 'nowrap',
    background: g === 'male' ? U.menPill : U.womenPill,
    color: g === 'male' ? U.menText : U.womenText,
  });
  const th: React.CSSProperties = { padding: '8px 6px 10px', borderBottom: `1px solid ${U.grid}`, verticalAlign: 'bottom' };
  const td: React.CSSProperties = { padding: '7px 6px', borderBottom: `1px solid ${U.grid}` };

  const row = (title: string, children: React.ReactNode) => (
    <div className="flex flex-col gap-1.5 sm:flex-row sm:items-center sm:gap-3">
      <span style={{ ...label, flex: 'none', width: 64 }}>{title}</span>
      <div className="flex flex-wrap gap-2">{children}</div>
    </div>
  );

  return (
    <>
      <UI_RecordsChecked
        sources={masters ? SOURCES_MASTERS : SOURCES_OPEN}
        className="deep-on-hero mt-0.5 text-[11.5px] text-[var(--t-text-3)]"
      />

      <section
        className="mt-4 p-3 sm:p-5"
        style={{ background: U.card, border: `1px solid ${U.cardBorder}`, borderRadius: 18, boxShadow: U.cardShadow }}
        aria-label="Normatives table"
      >
        {/* ===== Фильтры ===== */}
        <div className="flex flex-col gap-3">
          {row('Pool', (['25m_pool', '50m_pool'] as PoolType[]).map((pt) => (
            <button key={pt} type="button" aria-pressed={poolType === pt} style={chip(poolType === pt)} onClick={() => setPoolType(pt)}>
              {pt === '25m_pool' ? '25m' : '50m'}
            </button>
          )))}
          {hasMasters && row('Group', [false, true].map((m) => (
            <button key={String(m)} type="button" aria-pressed={masters === m} style={chip(masters === m)} onClick={() => setMasters(m)}>
              {m ? 'Masters' : 'Open'}
            </button>
          )))}
          {row('Stroke', STROKES.map(([key, name]) => (
            <button key={key} type="button" aria-pressed={stroke === key} style={chip(stroke === key)} onClick={() => setStroke(key)}>
              {name}
            </button>
          )))}
          {masters && availableAgeGroups.length > 0 && row('Age', availableAgeGroups.map((ag) => (
            <button key={ag} type="button" aria-pressed={ageGroup === ag} style={chip(ageGroup === ag)} onClick={() => setSelectedAgeGroup(ag)}>
              {ag}
            </button>
          )))}
        </div>

        {/* ===== Матрица ===== */}
        <h2 className="m-0 mt-5" style={{ fontSize: 17, fontWeight: 800, color: U.text }}>
          {strokeLabel[stroke]} · {poolType === '25m_pool' ? '25m' : '50m'} pool
          {masters && ageGroup ? ` · Masters ${ageGroup}` : ''}
        </h2>

        {allDistanceKeys.length === 0 ? (
          <div className="mt-3" style={{ fontSize: 13, color: U.label }}>No normatives for this selection.</div>
        ) : (
          <div className="mt-1 overflow-x-auto">
            <table style={{ borderCollapse: 'separate', borderSpacing: 0, width: '100%', minWidth: 300 + ladder.length * 76 }}>
              <thead>
                <tr>
                  <th style={{ ...th, ...label, position: 'sticky', left: 0, zIndex: 3, background: U.card, textAlign: 'left', padding: '10px 12px' }}>
                    Distance
                  </th>
                  {(['WR', 'NR'] as const).map((kind) => (
                    <th key={kind} style={th}>
                      <div style={medStyle(C.rec)}>{kind === 'WR' ? 'WR' : HOME_REGION}</div>
                      <div style={{ fontSize: 9, fontWeight: 700, color: U.label, marginTop: 4, letterSpacing: '.04em' }}>
                        {kind === 'WR' ? 'World' : HOME_REGION_LABEL}
                        {useMastersBandRecords ? ` · ${ageGroup}` : ''}
                      </div>
                      {recordsUpdatedLabel && (
                        <div style={{ fontSize: 8, fontWeight: 600, color: U.label, marginTop: 2, opacity: 0.75 }}>
                          updated {recordsUpdatedLabel}
                        </div>
                      )}
                    </th>
                  ))}
                  {ladder.map((lv) => (
                    <th key={lv.key} title={lv.key} style={th}>
                      <div style={medStyle(C[lv.cat])}>{lv.label}</div>
                    </th>
                  ))}
                </tr>
              </thead>
              <tbody>
                {allDistanceKeys.map((d) => (
                  <tr key={d}>
                    <td style={{ ...td, position: 'sticky', left: 0, zIndex: 2, background: U.card, padding: '11px 12px', color: U.text, fontSize: 15, fontWeight: 800 }}>
                      {d}
                    </td>
                    {(['WR', 'NR'] as const).map((kind) => (
                      <td key={kind} style={td}>
                        <div className="flex flex-col gap-1">
                          {(['male', 'female'] as Gender[]).map((g) => {
                            const rec = fmtRecord(g, d, kind);
                            const updated = maxUpdatedAtLabel([rec.updatedAt]);
                            const title = [rec.holder, updated ? `updated ${updated}` : null].filter(Boolean).join(' · ');
                            return <div key={g} style={pill(g)} title={title || undefined}>{rec.text}</div>;
                          })}
                        </div>
                      </td>
                    ))}
                    {ladder.map((lv) => (
                      <td key={lv.key} style={td}>
                        <div className="flex flex-col gap-1">
                          <div style={pill('male')}>{fmt(maleStyle[d]?.[lv.key])}</div>
                          <div style={pill('female')}>{fmt(femaleStyle[d]?.[lv.key])}</div>
                        </div>
                      </td>
                    ))}
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        )}

        {/* ===== Легенда ===== */}
        <div className="mt-3 flex flex-wrap items-center gap-x-3 gap-y-1.5" style={{ fontSize: 12, color: U.label, fontWeight: 600 }}>
          In each cell:
          <span className="inline-flex items-center gap-1.5">
            <span style={{ width: 22, height: 14, borderRadius: 4, background: U.menPill }} /> top = <b style={{ color: U.menText }}>Men</b>
          </span>
          <span className="inline-flex items-center gap-1.5">
            <span style={{ width: 22, height: 14, borderRadius: 4, background: U.womenPill }} /> bottom = <b style={{ color: U.womenText }}>Women</b>
          </span>
        </div>
        {!masters && (
          <div className="mt-2 flex flex-wrap gap-x-4 gap-y-1" style={{ fontSize: 12, color: U.label }}>
            {LEVEL_NOTES.map(([key, text]) => (
              <span key={key}><b style={{ color: U.text }}>{key}</b> — {text}</span>
            ))}
          </div>
        )}
      </section>
    </>
  );
}

export default NormativesTable;
