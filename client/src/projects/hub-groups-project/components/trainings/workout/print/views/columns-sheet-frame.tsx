import React, { type ReactNode } from 'react';
import { lineDir } from '../../workout-format';
import { COL_BODY_ATTR } from '../columns-fit-measure';
import { PrintSetNo } from '../parts/print-set-no';
import type { SheetModel } from '../print-types';
import { FIT_AREA_ATTR, FIT_BOX_ATTR } from '../sheet-fit-measure';
import type { MainStub, NumbersPage } from './numbers-pages';
import { ColumnsSetColumn } from './columns-set';

/**
 * Один альбомный лист вида `columns` (хендофф 14.12 §6): шапка (группа · ② уровень · км · метка «1 / 2»),
 * заметка тренера, ряд колонок в порядке сетов, внизу — `foot` (полоса возврата двустраничного вида) и
 * подпись «R = מנוחה · @ = יציאה». Страница — `NumbersPage` (`numbers-pages.ts`): то же разбиение,
 * что у `numbers` / `numbers-main-apart`, без своей копии.
 *
 * Тот же компонент рисует видимый лист и скрытую копию замера (`probe`): разметка обязана совпадать, и
 * в копии колонки тоже растянуты на всю высоту — замер (`columns-fit-measure.ts`) меряет их содержимое.
 * `size` — основной шрифт, px (у копии его ставит замер); без `size` и не копия — пустой белый лист.
 *
 * Заглушку главных (`MainStub`, двустраничный вид) рисует `renderStub` — узкая колонка на `ColumnsColumn`;
 * у одиночного листа заглушек нет.
 */
export const ColumnsSheetFrame: React.FC<{
  model: SheetModel;
  page: NumbersPage;
  probe?: boolean;
  size?: number;
  overflow?: boolean;
  renderStub?: (stub: MainStub) => ReactNode;
  foot?: ReactNode;
}> = ({ model, page, probe = false, size, overflow = false, renderStub, foot }) => {
  const { header } = model;
  return (
    <div className="wprint-sheet wprc" dir={model.dir} data-orientation="landscape" {...(probe ? { 'data-probe': '' } : {})}>
      <div className="wprc-area" {...{ [FIT_AREA_ATTR]: '' }}>
        {(probe || size != null) && (
          <div
            className={`wprc-fit${overflow ? ' wprc-floor' : ''}`}
            style={size != null ? { fontSize: `${size}px` } : undefined}
            {...{ [FIT_BOX_ATTR]: '' }}
          >
            <div className="wprc-head">
              <bdi dir={lineDir(header.groupName)} className="wprc-group">{header.groupName}</bdi>
              {header.level && (
                <span className="wprc-level" dir="ltr">
                  <PrintSetNo n={header.level.rank} className="wprc-rank" />
                  <span>{header.level.name}</span>
                </span>
              )}
              <bdi dir="ltr" className="wprc-km">{header.kmLabel}</bdi>
              {page.pageMark && <bdi dir="ltr" className="wprc-page">{page.pageMark}</bdi>}
            </div>
            {page.note && <div className="wprc-note" dir={lineDir(page.note)}>{page.note}</div>}
            <div className="wprc-body" {...{ [COL_BODY_ATTR]: '' }}>
              {page.items.map((item) =>
                item.kind === 'stub' ? (
                  <React.Fragment key={`stub-${item.nos[0]}`}>{renderStub?.(item)}</React.Fragment>
                ) : (
                  <ColumnsSetColumn key={item.cube.no} cube={item.cube} />
                ),
              )}
            </div>
            {foot}
            {page.legend.length > 0 && (
              <div className="wprc-legend">
                {page.legend.map((part, i) => (
                  <React.Fragment key={part.sign}>
                    {i > 0 && <span className="wprc-legend-sep">·</span>}
                    {/* «=» — нейтральный знак по направлению листа: в иврите «R» справа, слово слева. */}
                    <bdi dir="ltr" className="wprc-legend-sign">{part.sign}</bdi> ={' '}
                    <bdi dir={lineDir(part.word)}>{part.word}</bdi>
                  </React.Fragment>
                ))}
              </div>
            )}
          </div>
        )}
      </div>
      {overflow && (
        // Предупреждение предпросмотра — общий стиль `.wprn-warn` (`numbers-sheet.css`), в печать не идёт.
        <div className="wprint-noprint wprn-warn" role="alert">
          Too long for one page — the bottom is cut off
        </div>
      )}
    </div>
  );
};
