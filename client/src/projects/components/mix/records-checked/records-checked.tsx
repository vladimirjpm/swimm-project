import React from 'react';
import { useRecordsFreshness } from '../../../../hooks/useRecordsFreshness';
import { checkedLines, lineText, lineTitle } from './records-checked-model';

/**
 * Подпись «Records checked: World Aquatics 3 days ago · Israel Swimming Association yesterday» — когда справочник рекордов сверяли с
 * его источниками (docs/plans/records-freshness-plan.md, U6).
 *
 * Сначала «checked», потом «updated» (решение Влада 16.11.2026; до того было только checked,
 * §2 плана): одно «updated 2024» читалось бы как заброшенный справочник, а одно «checked»
 * не говорит, когда записи менялись. И «checked» — не любая сверка, а та, после которой наши
 * данные совпадают с источником: нашли изменения и не применили — дата не сдвигается.
 *
 * Дата — ПО КАЖДОМУ источнику, который питает экран (`sources`), без свёртки в минимум
 * (решение Влада 21.09.2026): даже у одного издателя источники проверяются порознь, и
 * упавший World Junior не должен состарить мастерсов. Порогов и тревоги на витрине нет:
 * просто дата; «пора проверить» — дело админки. Источник, который ещё ни разу не сверяли,
 * не подписывается вовсе.
 */

/** Как источник подписан на витрине. */
const LABEL: Record<string, string> = {
  worldrecords: 'World Aquatics',
  // Прогон по странам — ОТДЕЛЬНЫЙ тип: страновые NR приезжают своим прогоном на час-два,
  // а отчёт мировых сверяется обычной проверкой. Подписывать первые датой второго значит
  // врать о свежести (замечание Влада 23.09.2026).
  'worldrecords-countries': 'World Aquatics national records',
  'wa-masters': 'World Aquatics masters',
  'wa-junior': 'World Aquatics juniors',
  'isrorg-age': 'Israel Swimming Association',
  'isrorg-masters': 'Israel Swimming Association masters',
  'rus-junior': 'Russian Swimming Federation juniors',
};

// Расчёт строк — в records-checked-model.ts (без импортов, под node --test).
export { checkedAgo } from './records-checked-model';

// Кто питает экран — в record-sources.ts (тоже без импортов).
export { RECORD_SOURCE_ORDER, recordSources } from './record-sources';

/** Источники, требующие ссылку на себя при перепечатке: подпись ведёт на их страницу. */
const LINK: Record<string, string> = {
  'rus-junior': 'https://russwimming.ru/records/junior/',
};

interface Props {
  /** Ключи источников, которые питают экран. */
  sources: string[];
  /** Слово перед «checked»: «Records», «World records»… */
  subject?: string;
  className?: string;
}

const UI_RecordsChecked: React.FC<Props> = ({ sources, subject = 'Records', className = '' }) => {
  const freshness = useRecordsFreshness();
  if (!freshness) return null;
  const lines = checkedLines(freshness, sources, LABEL);
  if (lines.length === 0) return null;

  // «Records — World Aquatics masters: checked today, updated 16 Sep 2026 · …» (решение
  // Влада 16.11.2026: checked — только сверка без неприменённых изменений, рядом — updated).
  return (
    <div className={`records-checked ${className}`}>
      {subject} —{' '}
      {lines.map((l, i) => (
        <span key={l.source} title={lineTitle(l)}>
          {i > 0 && ' · '}
          {LINK[l.source]
            ? <a href={LINK[l.source]} target="_blank" rel="noopener noreferrer" className="underline">{l.label}</a>
            : l.label}
          : {lineText(l)}
        </span>
      ))}
    </div>
  );
};

export default UI_RecordsChecked;
