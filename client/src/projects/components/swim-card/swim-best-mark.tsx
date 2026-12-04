import React from 'react';
import UI_RecordBadge, { type RecordKind } from '../mix/record-badge/record-badge';
import UI_SeasonBestBadge from '../mix/season-best-badge/season-best-badge';

/**
 * Метка достижения строки. Словарь и приоритет — ОБЩИЕ для продукта, здесь ничего своего:
 *  • `SB` — «быстрейший в стране в этом сезоне на своей ступени» (пол × возраст в сезоне ×
 *    стиль × дистанция × бассейн, порог peers>=2). Рисует общий `UI_SeasonBestBadge`;
 *  • `PB` — личный рекорд пловца за всё время на дистанции;
 *  • одна строка носит ОДИН чип, SB замещает PB — тот же приоритет, что у `SwimRowBadge`
 *    в `components/swim-row` («SB сильнее BEST и ЗАМЕЩАЕТ его»).
 *  • рекорд (`UI_RecordBadge`) старше обоих и замещает их.
 * Метка — свойство ЗАПЛЫВА, поэтому живёт только в строке; сводной метки «PB есть хоть где-то»
 * в шапке карточки нет (решение Влада 10.11.2026): она не говорила, какой заплыв.
 * Помеченной строке (`SuspectReason`, Р76) метки не рисуются — это наш вывод из времени
 * (`swimMarks` уже отдаёт `pb/sb/record` погашенными).
 */
const PB_CHIP =
  'inline-flex items-center rounded-full border border-[var(--t-accent-dim)] '
  + 'bg-[var(--t-accent-soft)] px-2 py-[1px] text-[10px] font-black leading-[1.4] text-[var(--t-accent)]';

export default function UI_SwimBestMark({ record = null, pb, sb, stacked = false }: {
  record?: { kind: RecordKind; scope?: string | null } | null;
  pb: boolean;
  sb: boolean;
  stacked?: boolean;
}) {
  const chip = record
    ? <UI_RecordBadge kind={record.kind} scope={record.scope} isNew />
    : sb
      ? <UI_SeasonBestBadge />
      : pb ? <span className={PB_CHIP} title="Personal best">PB</span> : null;
  if (chip == null) return null;
  return stacked ? <span className="mt-[3px] block">{chip}</span> : chip;
}
