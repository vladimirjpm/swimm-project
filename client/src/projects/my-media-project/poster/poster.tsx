import React from 'react';
import type { PhotoOptions } from '../print/dialog/photo-controls';
import type { PosterData, PosterLayout } from './poster-data';
import { posterFrame } from './poster-theme';
import PosterA from './layouts/poster-a';
import PosterB from './layouts/poster-b';
import PosterC from './layouts/poster-c';
import PosterD from './layouts/poster-d';
import '../print/print.css';

// Плакат выбранной раскладки (хендофф `!design_handoff/my-media-handoff-nov2026`, задача 2).
// Рисуется в ФИКСИРОВАННОМ размере 1414×2000 (D — 2000×1414): предпросмотр уменьшает его transform-ом
// (`print/dialog/print-preview.tsx`), экспорт снимает как есть (`print/print-export.ts`).
// `forwardRef` — экспорту нужен именно этот узел.

/** У раскладок B и D фото нет (макеты). */
export const POSTER_HAS_PHOTO: Record<PosterLayout, boolean> = { A: true, B: false, C: true, D: false };

function Layout({ layout, data, options }: { layout: PosterLayout; data: PosterData; options: PhotoOptions }) {
  if (layout === 'B') return <PosterB data={data} />;
  if (layout === 'D') return <PosterD data={data} />;
  return layout === 'A' ? <PosterA data={data} options={options} /> : <PosterC data={data} options={options} />;
}

const Poster = React.forwardRef<HTMLDivElement, { layout: PosterLayout; data: PosterData; options: PhotoOptions }>(
  (props, ref) => (
    <div ref={ref} style={posterFrame(props.layout)}>
      <Layout {...props} />
    </div>
  ),
);
Poster.displayName = 'Poster';

export default Poster;
