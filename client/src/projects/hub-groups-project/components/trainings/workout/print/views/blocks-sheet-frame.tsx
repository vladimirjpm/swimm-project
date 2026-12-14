import React from 'react';
import { lineDir } from '../../workout-format';
import { PrintSetNo } from '../parts/print-set-no';
import type { SheetModel } from '../print-types';
import { BLOCKS_BODY_ATTR } from '../blocks-fit-measure';
import { FIT_AREA_ATTR, FIT_BOX_ATTR } from '../sheet-fit-measure';
import type { MainStub, NumbersPage } from './numbers-pages';
import { BlocksSet } from './blocks-set';
// Rubik (хендофф 14.12 §5, §10.1; решение Влада 14.12) — только для листов Blocks: 600 текст, 700 основа,
// 800 подписи и чипы, 900 блоки и номера. Каждый файл весов — все подмножества с unicode-range, браузер
// скачивает только нужные (иврит, латиница) и только когда на странице есть текст этим шрифтом.
import '@fontsource/rubik/600.css';
import '@fontsource/rubik/700.css';
import '@fontsource/rubik/800.css';
import '@fontsource/rubik/900.css';
import '../workout-print.css';
// Плашка «не влезло» в предпросмотре — общая с листом кубов (`.wprn-warn`), своей копии красного нет.
import './numbers-sheet.css';
import './blocks-sheet.css';

const NO_BELOW: ReadonlySet<string> = new Set();

/**
 * Один лист вида `blocks` (хендофф 14.12, §5): шапка (группа · ② уровень · км в рамке · метка «1 / 2»),
 * заметка тренера, тело — одна сетка «блок | текст | время» на весь лист, свободная высота — между
 * сетами; внизу — слот `foot` (полоса возврата двустраничного вида) и мелкая подпись «R = … · @ = …».
 * Тот же компонент рисует видимый лист и скрытую копию замера (`probe`): разметка обязана совпадать.
 *
 * `size` — основной шрифт, px (у копии его ставит замер); без `size` и не копия — пустой белый лист
 * (ещё не подогнан). `below` — строки с текстом под блоком при этом размере. `renderStub` — заглушка
 * главных сетов (`MainStub` страницы 1 двустраничного вида, `blocks-stub.tsx`); у одиночного листа их нет.
 */
export const BlocksSheetFrame: React.FC<{
  model: SheetModel;
  page: NumbersPage;
  probe?: boolean;
  size?: number;
  below?: ReadonlySet<string>;
  overflow?: boolean;
  renderStub?: (stub: MainStub) => React.ReactNode;
  foot?: React.ReactNode;
}> = ({ model, page, probe = false, size, below = NO_BELOW, overflow = false, renderStub, foot }) => {
  const { header } = model;
  return (
    <div
      className="wprint-sheet wpb"
      dir={model.dir}
      data-orientation="portrait"
      {...(probe ? { 'data-probe': '' } : {})}
    >
      <div className="wpb-area" {...{ [FIT_AREA_ATTR]: '' }}>
        {(probe || size != null) && (
          <div
            className={`wpb-fit${overflow ? ' wpb-floor' : ''}`}
            style={size != null ? { fontSize: `${size}px` } : undefined}
            {...{ [FIT_BOX_ATTR]: '' }}
          >
            <div className="wpb-head">
              <bdi dir={lineDir(header.groupName)} className="wpb-group">{header.groupName}</bdi>
              {header.level && (
                <span className="wpb-level" dir="ltr">
                  <PrintSetNo n={header.level.rank} className="wpb-rank" />
                  <span>{header.level.name}</span>
                </span>
              )}
              <bdi dir="ltr" className="wpb-km">{header.kmLabel}</bdi>
              {page.pageMark && <bdi dir="ltr" className="wpb-page">{page.pageMark}</bdi>}
            </div>
            {page.note && <div className="wpb-note" dir={lineDir(page.note)}>{page.note}</div>}
            <div className="wpb-body" {...{ [BLOCKS_BODY_ATTR]: '' }}>
              {page.items.map((item) => item.kind === 'stub'
                ? <React.Fragment key={`stub-${item.nos[0]}`}>{renderStub?.(item)}</React.Fragment>
                : <BlocksSet key={item.cube.no} cube={item.cube} below={below} />)}
            </div>
            {foot}
            {page.legend.length > 0 && (
              <div className="wpb-legend">
                {page.legend.map((part, i) => (
                  <React.Fragment key={part.sign}>
                    {i > 0 && <span className="wpb-legend-sep">·</span>}
                    {/* «=» — нейтральный знак по направлению листа: в иврите «R» справа, слово слева. */}
                    <bdi dir="ltr" className="wpb-legend-sign">{part.sign}</bdi> ={' '}
                    <bdi dir={lineDir(part.word)}>{part.word}</bdi>
                  </React.Fragment>
                ))}
              </div>
            )}
          </div>
        )}
      </div>
      {overflow && (
        <div className="wprint-noprint wprn-warn" role="alert">
          Too long for one page — the bottom is cut off
        </div>
      )}
    </div>
  );
};
