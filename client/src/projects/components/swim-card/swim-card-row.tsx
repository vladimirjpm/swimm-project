import React from 'react';
import { swimFlaggedRowProps } from '../mix/swim-time/swim-time';
import UI_PrelimLabel from '../mix/prelim-label/prelim-label';
import UI_DateIcon from '../mix/date-icon/date-icon';
import UI_SwimPlaceMark from './swim-place-mark';
import UI_SwimStylePlate from './swim-style-plate';
import UI_SwimTimeText from './swim-time-text';
import UI_SwimBestMark from './swim-best-mark';
import UI_RelayChip from './swim-relay-chip';
import UI_SwimLink from './swim-link';
import { styleLabel, swimMarks } from './swim-marks';
import type { SwimCardSwim } from './swim-card-swim';
import './swim-card.css';

/**
 * Строка заплыва карточки соревнования — только чтение, без медиа.
 *
 * Слева направо: место (`UI_SwimPlaceMark`) → иконка стиля с дистанцией (ссылка на заплыв, если
 * дан `swimHref`) → время (`UI_SwimTimeText`) и под ним одна метка достижения (рекорд > SB > PB)
 * либо RELAY, день заплыва → слот `right`. Время — только через `UI_SwimTime`; спорное время
 * (И11) несёт сама строка (`swimFlaggedRowProps`): caution-лента слева и полный текст в
 * title/aria-label. Р76: у помеченной строки `swimMarks` уже погасил PB/SB/рекорд.
 *
 * Сетка — `.mmc-row` в `swim-card.css`: четыре колонки, четвёртая (`auto`) — слот `right`.
 * Слот может быть несколькими элементами сетки: тогда вызывающий добавляет свой класс с
 * `grid-template-columns` (My media: `.mmc-row--ctl`, счётчики + кнопка). Раскладка идёт от
 * ШИРИНЫ КАРТОЧКИ (container query `mmc`), не окна, и не полагается на предков страницы —
 * строку можно рисовать в портале (`DeepSheet`).
 */
export default function UI_SwimCardRow({
  swim, first = false, selected = false, swimHref, showDate = false, placeSize = 'medal-32',
  lead, marks, right, className,
}: {
  swim: SwimCardSwim;
  /** Первая строка списка или дня — без верхнего разделителя. */
  first?: boolean;
  /** Подсветка выбранной строки (в My media — открыта панель медиа). */
  selected?: boolean;
  /** Адрес заплыва в протоколе — плита стиля становится ссылкой. Нет — просто плита. */
  swimHref?: string;
  /** День заплыва под временем — у однодневной карточки, где он разошёлся с шапкой. */
  showDate?: boolean;
  placeSize?: 'medal-32' | 'medal-40';
  /** Над временем, первой строкой ячейки: у My media — имя пловца в режиме All. */
  lead?: React.ReactNode;
  /** Дополнительные метки в линии под временем, после даты (My media: 🎉 и ❤). */
  marks?: React.ReactNode;
  /** Справа: элементы сетки (My media: счётчики и кнопка; попап Level — дуга разряда). */
  right?: React.ReactNode;
  /** Класс строки — для своей сетки колонок или стилей. */
  className?: string;
}) {
  const discipline = `${swim.distance}m ${styleLabel(swim.style)}`;
  const { quality, record, pb, sb } = swimMarks(swim);
  const flagged = swimFlaggedRowProps(quality);
  const plate = <UI_SwimStylePlate swim={swim} />;

  return (
    <div
      {...flagged}
      className={`mmc-row${first ? ' mmc-row--first' : ''}${selected ? ' mmc-row--on' : ''}${className ? ` ${className}` : ''}${flagged.className ? ` ${flagged.className}` : ''}`}
    >
      <span className="mmc-row__place">
        <UI_SwimPlaceMark swim={swim} size={placeSize} />
        {/* Место предварительного заплыва — не медальное, и молчать об этом нельзя:
            иначе «1» утром и «1» вечером читаются как два золота. */}
        <UI_PrelimLabel heatType={swim.heat_type} className="text-[8px] leading-none" />
      </span>
      {swimHref ? <UI_SwimLink href={swimHref} discipline={discipline}>{plate}</UI_SwimLink> : plate}
      <div className="flex min-w-0 flex-col items-start gap-[2px]">
        {lead}
        <span className="mmc-time"><UI_SwimTimeText swim={swim} quality={quality} /></span>
        {/* Под временем — одна метка достижения (рекорд > SB > PB) либо RELAY, и то, что есть
            не у каждой строки: день заплыва и слот `marks`. `empty:hidden` — пустой контейнер
            не должен раздвигать строку. */}
        <span className="flex flex-wrap items-center gap-1 empty:hidden">
          <UI_SwimBestMark record={record} pb={pb} sb={sb} />
          {swim.is_relay && <UI_RelayChip />}
          {/* Дата — общим `UI_DateIcon`: формат даты живёт в одном месте. */}
          {showDate && (
            <UI_DateIcon
              styleType="row-style-1"
              date={swim.date}
              fontClassName="hp-mono text-[10px] text-[var(--t-text-3)]"
            />
          )}
          {marks}
        </span>
      </div>
      {right}
    </div>
  );
}
