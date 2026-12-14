import React from 'react';
import { lineDir } from '../../workout-format';
import { PrintChip, PrintIntensity } from '../parts/print-intensity';
import { PrintRichText } from '../parts/print-rich-text';
import { PrintSetNo } from '../parts/print-set-no';
import { PrintText } from '../parts/print-text';
import type { SheetCube, SheetLine } from '../print-types';
import { NUM_BELOW_ATTR, NUM_DIST_ATTR, NUM_LINE_ATTR, NUM_SET_ATTR, NUM_TEXT_ATTR } from '../numbers-fit-measure';
import { FIT_X_ATTR } from '../sheet-fit-measure';
import { numbersLineKey } from './numbers-pages';
import { blocksTextClass } from './blocks-pages';

/**
 * Сет вида `blocks` (хендофф 14.12, §5): подпись сета и строки «блок дистанции | текст | время в пилюле».
 * Колонки — общие на весь лист: сет и строка — `subgrid` сетки `.wpb-body`, поэтому все блоки одной
 * ширины (по самой широкой дистанции), а времена стоят в одну колонку. Обычный сет — блок с тонкой
 * рамкой, главный (`is-main`) — серый блок (`--wp-fill`) с толстой. Стили — `blocks-sheet.css`.
 */

/**
 * Подпись сета — одна строка, при длинном названии переносится: номер(а) в квадрате → «×2» в рамке →
 * слово главного на сером → название → линейка на всё свободное место → метры. Номеров несколько — у
 * заглушки двустраничного вида (`blocks-stub.tsx`: номера всех сетов группы). Вид главного (серый номер, толстая
 * линейка) — от `.wpb-set.is-main` вокруг.
 */
export const BlocksCaption: React.FC<{
  nos: number[];
  repeat?: number;
  mainWord: string | null;
  title: string | null;
  metersLabel: string | null;
}> = ({ nos, repeat = 1, mainWord, title, metersLabel }) => (
  <div className="wpb-cap" {...{ [FIT_X_ATTR]: '' }}>
    {nos.map((n) => <PrintSetNo key={n} n={n} className="wpb-no" />)}
    {repeat > 1 && <bdi dir="ltr" className="wpb-rep">×{repeat}</bdi>}
    {mainWord && <PrintChip label={mainWord} className="wpb-tag" dir={lineDir(mainWord)} />}
    {title && <bdi dir={lineDir(title)} className="wpb-title"><PrintText text={title} /></bdi>}
    <span className="wpb-rule" aria-hidden />
    {metersLabel && <bdi dir="ltr" className="wpb-metres">{metersLabel}</bdi>}
  </div>
);

const BlocksLine: React.FC<{ line: SheetLine; lineKey: string; below: boolean }> = ({ line, lineKey, below }) => {
  const { rich } = line;
  const hasText = rich.parts.length > 0 || !!rich.chips || !!line.intensityText;
  return (
    <div className="wpb-line" {...{ [NUM_LINE_ATTR]: lineKey }} {...(below ? { [NUM_BELOW_ATTR]: '' } : {})}>
      {line.head && (
        <div className="wpb-dist" {...{ [NUM_DIST_ATTR]: '' }}>
          <bdi dir="ltr">{line.head}</bdi>
        </div>
      )}
      {hasText && (
        // FIT_X: слово шире колонки и после правила «под блок» — лист не влез.
        <div className={blocksTextClass(line)} {...{ [NUM_TEXT_ATTR]: '', [FIT_X_ATTR]: '' }}>
          <PrintRichText rich={rich} chipClassName="wpb-chip wpb-chip-in-text" nowrapClassName="wpb-nowrap" />
          <PrintIntensity
            chips={rich.chips}
            text={line.intensityText}
            className="wpb-chips"
            chipClassName="wpb-chip"
            textClassName="wpb-intensity-text"
          />
        </div>
      )}
      {line.time && (
        <div className="wpb-time">
          <bdi dir="ltr">{line.time}</bdi>
        </div>
      )}
    </div>
  );
};

/** Сет целиком: подпись и строки. `below` — ключи строк (`numbersLineKey`) с текстом под блоком. */
export const BlocksSet: React.FC<{ cube: SheetCube; below: ReadonlySet<string> }> = ({ cube, below }) => (
  <section className={`wpb-set${cube.main ? ' is-main' : ''}`} {...{ [NUM_SET_ATTR]: '' }}>
    {/* «Set N» не печатается — у сета без названия только номер, линейка и метры. */}
    <BlocksCaption
      nos={[cube.no]}
      repeat={cube.repeat}
      mainWord={cube.mainWord}
      title={cube.titleRest}
      metersLabel={cube.metersLabel}
    />
    {cube.lines.map((line, i) => {
      const key = numbersLineKey(cube, i);
      return <BlocksLine key={key} line={line} lineKey={key} below={below.has(key)} />;
    })}
  </section>
);
