import React, { useCallback, useEffect, type ReactNode } from 'react';
import { fitColumnsSheet } from '../columns-fit-measure';
import { sheetsCaption, type FitResult } from '../print-fit';
import type { PrintSheetFit, SheetModel } from '../print-types';
import { useProbeFit } from '../use-probe-fit';
import type { MainStub, NumbersPage } from './numbers-pages';
import { ColumnsSheetFrame } from './columns-sheet-frame';
import '../workout-print.css';
// `.wprn-warn` — общая красная плашка «не влезло» предпросмотра (единственный цвет вне параметров, исключение теста цветов).
import './numbers-sheet.css';
import './columns-sheet.css';

/**
 * Листы вида `columns` (хендофф 14.12 §6, §8): по листу на страницу `pages` (одиночный вид — одна).
 * Шрифт подбирается ДЛЯ КАЖДОГО листа отдельно (`fitColumnsSheet` по скрытой копии); подпись в окне —
 * «Columns · 29 pt», у двустраничного — «… · 33 pt / 44 pt»; «не влезло» — если не влез хоть один лист.
 * `renderStub` / `renderFoot` — заглушка главных и полоса внизу двустраничного вида.
 */

const sameFits = (a: FitResult[] | null, b: FitResult[] | null) =>
  a === b ||
  (!!a && !!b && a.length === b.length && a.every((x, i) => x.size === b[i].size && x.overflow === b[i].overflow));

export const ColumnsSheets: React.FC<{
  model: SheetModel;
  pages: NumbersPage[];
  label: string;
  onFit?: (fit: PrintSheetFit) => void;
  renderStub?: (stub: MainStub) => ReactNode;
  renderFoot?: (page: NumbersPage) => ReactNode;
}> = ({ model, pages, label, onFit, renderStub, renderFoot }) => {
  const keys = pages.map((p) => p.key);
  const renderProbe = useCallback(
    (key: string) => {
      const page = pages.find((p) => p.key === key)!;
      return <ColumnsSheetFrame model={model} page={page} probe renderStub={renderStub} foot={renderFoot?.(page)} />;
    },
    [model, pages, renderStub, renderFoot],
  );
  const measure = useCallback(
    (get: (key: string) => HTMLElement | null) => {
      const fits = pages.map((p) => {
        const el = get(p.key);
        return el ? fitColumnsSheet(el) : null;
      });
      return fits.every((f): f is FitResult => f != null) ? fits : null;
    },
    [pages],
  );
  const { result, probe } = useProbeFit(keys, renderProbe, measure, sameFits, pages);

  useEffect(() => {
    if (result && result.length > 0) {
      onFit?.({ caption: sheetsCaption(label, result.map((r) => r.size)), overflow: result.some((r) => r.overflow) });
    }
  }, [result, label, onFit]);

  return (
    <>
      {probe}
      {pages.map((page, i) => (
        <ColumnsSheetFrame
          key={page.key}
          model={model}
          page={page}
          size={result?.[i]?.size}
          overflow={result?.[i]?.overflow}
          renderStub={renderStub}
          foot={renderFoot?.(page)}
        />
      ))}
    </>
  );
};
