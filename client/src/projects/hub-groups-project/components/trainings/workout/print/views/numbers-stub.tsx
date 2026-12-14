import React from 'react';
import { lineDir } from '../../workout-format';
import { PrintChip } from '../parts/print-intensity';
import { PrintSetNo } from '../parts/print-set-no';
import { NUM_SET_ATTR } from '../numbers-fit-measure';
import { FIT_X_ATTR } from '../sheet-fit-measure';
import type { MainStub } from './numbers-pages';

/**
 * Заглушка вида `numbers-main-apart` (хендофф 30.11 §3): куб главного сета из двух строк — подпись
 * (кружки номеров вплотную · метры группы · слово главного в рамке по центру) и большая стрелка «page 2».
 * Стрелка ВСЕГДА LTR и вправо, и на ивритском листе (решение Влада 30.11). Стили — `numbers-sheet.css`.
 */
export const NumbersStub: React.FC<{ stub: MainStub }> = ({ stub }) => (
  <section className="wprn-set is-main is-stub" {...{ [NUM_SET_ATTR]: '' }}>
    <div className="wprn-set-head" {...{ [FIT_X_ATTR]: '' }}>
      <span className="wprn-set-start">
        {stub.nos.map((n) => <PrintSetNo key={n} n={n} className="wprn-num" />)}
        {stub.metersLabel && <bdi dir="ltr" className="wprn-metres">{stub.metersLabel}</bdi>}
      </span>
      <span className="wprn-set-mid">
        <PrintChip label={stub.word} className="wprn-chip wprn-main-word" dir={lineDir(stub.word)} />
      </span>
      <span className="wprn-set-end" />
    </div>
    <div className="wprn-goto" dir="ltr" aria-hidden>
      {/* Древко — рамка, а не SVG: рамка печатается всегда; наконечник — как у `PrintArrow`. */}
      <span className="wprn-goto-line" />
      <svg viewBox="0 0 14 18" aria-hidden>
        <path d="M1 1 13 9 1 17Z" fill="currentColor" />
      </svg>
      <span className="wprn-goto-page">page 2</span>
    </div>
  </section>
);
