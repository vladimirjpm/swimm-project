import React, { useMemo } from 'react';
import { toSheetModel } from '../print-sheet-model';
import type { WorkoutPrintSource } from '../print-types';
import '../workout-print.css';

/**
 * ВРЕМЕННАЯ заглушка видов `blocks*` / `columns*` (хендофф 14.12, этап 2): правильное число листов A4
 * в правильной ориентации, шапка «группа · уровень · км» и строка «not implemented yet». Подгонки шрифта
 * нет (`onFit` не зовём). Каждый вид заменит её своей раскладкой; после этого файл удалить.
 */
export const PlaceholderSheets: React.FC<{
  source: WorkoutPrintSource;
  label: string;
  orientation: 'portrait' | 'landscape';
  sheets: number;
}> = ({ source, label, orientation, sheets }) => {
  const { header, dir } = useMemo(() => toSheetModel(source), [source]);
  return (
    <>
      {Array.from({ length: sheets }, (_, i) => (
        <div
          key={i}
          className="wprint-sheet"
          dir={dir}
          data-orientation={orientation}
          style={{ padding: '14mm', fontFamily: 'sans-serif', fontSize: '14pt' }}
        >
          <div style={{ display: 'flex', gap: '1em', fontWeight: 800 }}>
            <span>{header.groupName}</span>
            {header.level && <span dir="ltr">{header.level.rank} {header.level.name}</span>}
            <span dir="ltr">{header.kmLabel}</span>
            {sheets > 1 && <span dir="ltr">{i + 1} / {sheets}</span>}
          </div>
          <p dir="ltr">{label}: not implemented yet</p>
        </div>
      ))}
    </>
  );
};
