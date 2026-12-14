import React, { useCallback, useEffect, useMemo } from 'react';
import { fitBlocksSheet, sameBlocksFits } from '../blocks-fit-measure';
import type { NumbersFit } from '../numbers-fit-measure';
import { sheetsCaption } from '../print-fit';
import { toSheetModel } from '../print-sheet-model';
import type { PrintSheetFit, SheetModel, WorkoutPrintSource } from '../print-types';
import { useProbeFit } from '../use-probe-fit';
import type { MainStub, NumbersPage } from './numbers-pages';
import { BlocksSheetFrame } from './blocks-sheet-frame';

/**
 * Листы вида `blocks` (хендофф 14.12, §5, §8). Шрифт подбирается ДЛЯ КАЖДОГО листа отдельно
 * (`fitBlocksSheet` по скрытой копии, `useProbeFit`); подпись в окне — «Blocks · 32 pt», у двустраничного
 * — оба размера; «не влезло» — если не влез хоть один лист.
 *
 * Какие листы — решает `pagesOf` (модуль-уровневая функция, ссылка стабильна): `blocksPages` — один лист;
 * `Blocks apart` (`blocks-main-apart-view.tsx`) подставляет разбиение `numbersPages(…, 'numbers-main-apart')`, свою заглушку
 * (`renderStub`) и полосу возврата (`renderFoot`) — всё остальное здесь общее.
 */
export const BlocksSheets: React.FC<{
  source: WorkoutPrintSource;
  label: string;
  pagesOf: (model: SheetModel) => NumbersPage[];
  renderStub?: (stub: MainStub) => React.ReactNode;
  renderFoot?: (page: NumbersPage) => React.ReactNode;
  onFit?: (fit: PrintSheetFit) => void;
}> = ({ source, label, pagesOf, renderStub, renderFoot, onFit }) => {
  const model = useMemo(() => toSheetModel(source), [source]);
  const pages = useMemo(() => pagesOf(model), [model, pagesOf]);
  const keys = useMemo(() => pages.map((p) => p.key), [pages]);
  const renderProbe = useCallback(
    (key: string) => {
      const page = pages.find((p) => p.key === key)!;
      return <BlocksSheetFrame model={model} page={page} probe renderStub={renderStub} foot={renderFoot?.(page)} />;
    },
    [model, pages, renderStub, renderFoot],
  );
  const measure = useCallback(
    (get: (key: string) => HTMLElement | null) => {
      const fits = pages.map((p) => {
        const el = get(p.key);
        return el ? fitBlocksSheet(el) : null;
      });
      return fits.every((f): f is NumbersFit => f != null) ? fits : null;
    },
    [pages],
  );
  const { result, probe } = useProbeFit(keys, renderProbe, measure, sameBlocksFits, pages);

  useEffect(() => {
    if (result && result.length > 0) {
      onFit?.({ caption: sheetsCaption(label, result.map((r) => r.size)), overflow: result.some((r) => r.overflow) });
    }
  }, [result, label, onFit]);

  return (
    <>
      {probe}
      {pages.map((page, i) => (
        <BlocksSheetFrame
          key={page.key}
          model={model}
          page={page}
          size={result?.[i]?.size}
          below={result?.[i] ? new Set(result[i].below) : undefined}
          overflow={result?.[i]?.overflow}
          renderStub={renderStub}
          foot={renderFoot?.(page)}
        />
      ))}
    </>
  );
};
