import React from 'react';
import { PrintArrow } from '../parts/print-arrow';
import { PrintSetNo } from '../parts/print-set-no';
import { NUM_SET_ATTR } from '../numbers-fit-measure';
import type { MainStub, NumbersPage } from './numbers-pages';
import { BlocksCaption } from './blocks-set';

/**
 * Заглушка главных сетов страницы 1 вида `blocks-main-apart` (хендофф 14.12, §7): обычная подпись главного
 * (номера всех сетов группы в серых квадратах → слово главного → линейка → метры группы) и под ней ОДИН
 * широкий серый блок: древко на всю ширину, наконечник, «page 2». Стрелка ВСЕГДА LTR и вправо — и на
 * ивритском листе (решение Влада 30.11). Времён нет. Стили — `blocks-sheet.css`.
 */
export const BlocksStub: React.FC<{ stub: MainStub }> = ({ stub }) => (
  <section className="wpb-set is-main is-stub" {...{ [NUM_SET_ATTR]: '' }}>
    <BlocksCaption nos={stub.nos} mainWord={stub.word} title={null} metersLabel={stub.metersLabel} />
    <div className="wpb-goto" dir="ltr" aria-hidden>
      {/* Древко — рамка, а не SVG: рамка печатается всегда; наконечник — SVG-треугольник. */}
      <span className="wpb-goto-line" />
      <svg viewBox="0 0 14 18" aria-hidden>
        <path d="M1 1 13 9 1 17Z" fill="currentColor" />
      </svg>
      <span className="wpb-goto-page">page 2</span>
    </div>
  </section>
);

/** Заглушки для `BlocksSheets`: модуль-уровневая функция — ссылка стабильна. */
export const renderBlocksStub = (stub: MainStub): React.ReactNode => <BlocksStub stub={stub} />;

/**
 * Полоса возврата внизу страницы 2: «← page 1 ……… Next ④». Всегда LTR (английский текст интерфейса).
 * Номер — первый обычный сет после последнего главного (`backNextNo`); нет — полосы нет.
 */
export const renderBlocksFoot = (page: NumbersPage): React.ReactNode =>
  page.backNextNo == null ? null : (
    <div className="wpb-foot" dir="ltr">
      <PrintArrow dir="left" />
      <span>page 1</span>
      <span className="wpb-foot-next">Next</span>
      <PrintSetNo n={page.backNextNo} className="wpb-foot-no" />
    </div>
  );
