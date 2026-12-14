import React, { type CSSProperties, type ReactNode } from 'react';
import { lineDir } from '../../workout-format';
import { COL_ATTR, COL_FILL_ATTR } from '../columns-fit-measure';
import { PrintIntensity } from '../parts/print-intensity';
import { PrintRichText } from '../parts/print-rich-text';
import { PrintText } from '../parts/print-text';
import type { SheetCube, SheetLine } from '../print-types';
import { FIT_X_ATTR } from '../sheet-fit-measure';
import { columnFlex, columnWeight } from './columns-weight';

/**
 * Колонка вида `columns` (хендофф 14.12 §6). Стили — `columns-sheet.css`.
 *
 * `ColumnsColumn` — оболочка любой колонки ряда: рамка (у главного толще), шапка (`head`, мерится
 * целиком) и растянутая часть (`children`, мерится по содержимому — `COL_FILL_ATTR`). Ширина — `flex`:
 * у колонки сета — её вес (`columnWeight`), у узкой заглушки двустраничного вида — `0 0 auto`.
 * `ColumnsSetColumn` — колонка сета: шапка «номер · слово главного · название / метры · ×2» и пункты.
 */
export const ColumnsColumn: React.FC<{
  main?: boolean;
  /** Дополнительный класс колонки (например, `is-stub`). */
  className?: string;
  flex: CSSProperties['flex'];
  head: ReactNode;
  /** Класс растянутой части: `wprc-items` у сета. */
  fillClassName: string;
  children: ReactNode;
}> = ({ main = false, className, flex, head, fillClassName, children }) => (
  <section
    className={`wprc-col${main ? ' is-main' : ''}${className ? ` ${className}` : ''}`}
    style={{ flex }}
    {...{ [COL_ATTR]: '' }}
  >
    {/* FIT_X: номер, метры или «×2» шире колонки — лист не влез. */}
    <div className="wprc-colhead" {...{ [FIT_X_ATTR]: '' }}>{head}</div>
    <div className={fillClassName} {...{ [COL_FILL_ATTR]: '' }}>{children}</div>
  </section>
);

/** Первая строка шапки колонки: «слово главного · название»; у не главного — своё название; нечего — null. */
export function columnTitle(cube: Pick<SheetCube, 'mainWord' | 'titleRest'>): string | null {
  const parts = [cube.mainWord, cube.titleRest].filter((p): p is string => !!p);
  return parts.length > 0 ? parts.join(' · ') : null;
}

/** Пункт колонки: «дистанция … время» строкой (время переносится под дистанцию, если тесно), текст под ними. */
const ColumnsItem: React.FC<{ line: SheetLine }> = ({ line }) => {
  const { rich } = line;
  const hasText = rich.parts.length > 0 || !!rich.chips || !!line.intensityText;
  return (
    <div className="wprc-item">
      {(line.head || line.time) && (
        <div className="wprc-row" {...{ [FIT_X_ATTR]: '' }}>
          {line.head && <bdi dir="ltr" className="wprc-dist" {...{ [FIT_X_ATTR]: '' }}>{line.head}</bdi>}
          {line.time && <bdi dir="ltr" className="wprc-time">{line.time}</bdi>}
        </div>
      )}
      {hasText && (
        // FIT_X: слово шире колонки — лист не влез (переносов посреди слова нет, `PrintText`).
        <div className="wprc-text" {...{ [FIT_X_ATTR]: '' }}>
          <PrintRichText rich={rich} chipClassName="wprc-chip wprc-chip-in-text" nowrapClassName="wprc-nowrap" />
          <PrintIntensity
            chips={rich.chips}
            text={line.intensityText}
            className="wprc-chips"
            chipClassName="wprc-chip"
            textClassName="wprc-intensity-text"
          />
        </div>
      )}
    </div>
  );
};

export const ColumnsSetColumn: React.FC<{ cube: SheetCube }> = ({ cube }) => {
  const title = columnTitle(cube);
  return (
    <ColumnsColumn
      main={cube.main}
      flex={columnFlex(columnWeight(cube.lines))}
      fillClassName="wprc-items"
      head={
        <>
          <bdi dir="ltr" className="wprc-bigno">{cube.no}</bdi>
          {(title || cube.metersLabel) && (
            <span className="wprc-meta">
              {title && <bdi dir={lineDir(title)}><PrintText text={title} /></bdi>}
              {cube.metersLabel && <bdi dir="ltr" className="wprc-metres">{cube.metersLabel}</bdi>}
            </span>
          )}
          {cube.repeat > 1 && <bdi dir="ltr" className="wprc-rep">×{cube.repeat}</bdi>}
        </>
      }
    >
      {cube.lines.map((line, i) => <ColumnsItem key={i} line={line} />)}
    </ColumnsColumn>
  );
};
