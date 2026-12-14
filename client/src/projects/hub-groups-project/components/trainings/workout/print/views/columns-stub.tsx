import React from 'react';
import { lineDir } from '../../workout-format';
import { PrintArrow } from '../parts/print-arrow';
import { FIT_X_ATTR } from '../sheet-fit-measure';
import type { MainStub } from './numbers-pages';
import { ColumnsColumn } from './columns-set';

/**
 * Заглушка главных вида `columns-main-apart` (хендофф 14.12 §7): узкая колонка по содержимому
 * (`flex: 0 0 auto`) вместо группы подряд идущих главных сетов. Шапка — серая, в ней номера сетов
 * группы столбиком; ниже по центру: слово главного на сером → метры группы → стрелка → «page 2» в рамке.
 * Стрелка ВСЕГДА LTR и вправо, и на ивритском листе (решение Влада 30.11); времён в заглушке нет.
 * Стили — `columns-sheet.css` (`.wprc-col.is-stub`, `.wprc-stub*`).
 */
export const ColumnsStub: React.FC<{ stub: MainStub }> = ({ stub }) => (
  <ColumnsColumn
    main
    className="is-stub"
    flex="0 0 auto"
    fillClassName="wprc-stub"
    head={
      <span className="wprc-nums">
        {stub.nos.map((n) => <bdi key={n} dir="ltr" className="wprc-bigno">{n}</bdi>)}
      </span>
    }
  >
    <span className="wprc-stub-tag" dir={lineDir(stub.word)} {...{ [FIT_X_ATTR]: '' }}>{stub.word}</span>
    {stub.metersLabel && <bdi dir="ltr" className="wprc-stub-metres">{stub.metersLabel}</bdi>}
    <span dir="ltr" className="wprc-stub-goto" aria-hidden>
      <PrintArrow dir="right" />
    </span>
    <bdi dir="ltr" className="wprc-page wprc-stub-page" {...{ [FIT_X_ATTR]: '' }}>page 2</bdi>
  </ColumnsColumn>
);

/** Полоса возврата внизу страницы 2 «← page 1 … Next ④» (§7): всегда LTR; без номера — полосы нет. */
export const ColumnsBackStrip: React.FC<{ nextNo: number | null }> = ({ nextNo }) =>
  nextNo == null ? null : (
    <div className="wprc-foot" dir="ltr">
      <PrintArrow dir="left" />
      <span>page 1</span>
      <span className="wprc-foot-next">Next</span>
      <bdi dir="ltr" className="wprc-foot-no">{nextNo}</bdi>
    </div>
  );
