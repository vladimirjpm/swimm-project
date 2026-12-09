import React from 'react';
import { hasTileContent } from '../../../../utils/helpers/competition-source';
import CompetitionTile from '../../../results-main-project/components/competition-header/competition-tile';
import UI_ClubLogo from '../../../components/mix/club-logo/club-logo';
import Background from '../../print/parts/background';
import { printRoot } from '../../print/print-theme';
import type { PosterData } from '../poster-data';
import { fitGrid, type GridFit } from '../poster-fit';
import { POSTER_CLASS, POSTER_COLOR, POSTER_LANDSCAPE_H, POSTER_LANDSCAPE_W } from '../poster-theme';
import PosterEmblem, { hasEmblem } from '../parts/poster-emblem';
import { CompetitionName, SeasonLine, SwimmerName, Year } from '../parts/poster-text';
import ResultCell, { RESULT_CELL } from '../parts/result-cell';
import ResultsGrid from '../parts/results-grid';
import SeasonIcon from '../parts/season-icon';

// Раскладка D — горизонтальный плакат 2000×1414 (макет `PosterW.dc.html`, Влад 09.12.2026: «лэндскейп-
// постер» с лентой результатов наверху). На базе C: лента результатов в пять колонок сверху; строка
// «логотип клуба и имя пловца»; внизу значок соревнования, плашка с названием, сезоном и возрастом,
// год и плитка. Фото нет. Ячейка — та же, что у C (`ResultCell`), в масштабе ленты.

const W = POSTER_LANDSCAPE_W;
const H = POSTER_LANDSCAPE_H;
const PAD = { x: 64, y: 48 } as const;
const ROW_GAP = 36;
/** Лента: высота макета на один ряд; два ряда (больше пяти) — выше, за счёт значка внизу. */
const BAND = { oneRow: 520, twoRows: 640, padding: { x: 16, y: 28 }, radius: 44, perRow: 5 } as const;
const CELLS_GAP = { x: 12, y: 20 } as const;
/** Ячеек в ряду меньше четырёх — стоят кучкой по центру, а не разъезжаются по краям ленты. */
const LOOSE = { below: 4, gap: { x: 90, y: 20 } } as const;
/** Ячейка C ×1,45 — размеры макета D (плита 300, время 84, метка 38); меньше пяти — не крупнее. */
const MAX_SCALE = 1.45;
const NAME = { logo: 180, gap: 32, size: { max: 200, min: 110 } } as const;
const BOTTOM = { gap: 40, emblem: { oneRow: 420, twoRows: 380 }, radius: 40, name: { max: 92, min: 56 }, season: 58, year: 130, side: 20, seasonIcon: 150 } as const;

const INNER_W = W - 2 * PAD.x;
const BG_FOCUS = 'center 62%';

/** Лента: до пяти — один ряд по числу результатов; больше — два ряда поровну (6 → 3 + 3). */
const bandColumns = (count: number): number => (count > BAND.perRow ? Math.ceil(count / 2) : Math.max(1, count));
const bandGap = (count: number) => (bandColumns(count) < LOOSE.below ? LOOSE.gap : CELLS_GAP);

function bandFit(count: number, height: number): GridFit {
  return fitGrid({
    count, width: INNER_W - 2 * BAND.padding.x, height: height - 2 * BAND.padding.y,
    cell: RESULT_CELL, gap: bandGap(count), columns: [bandColumns(count)], maxScale: MAX_SCALE,
  });
}

/** Справа внизу: год и под ним плитка; несодержательная плитка — значок сезона (Р10). */
function YearTile({ data }: { data: PosterData }) {
  return (
    <div style={{ flex: 'none', display: 'flex', flexDirection: 'column', alignItems: 'center', gap: BOTTOM.side }}>
      <Year year={data.year} size={BOTTOM.year} />
      {hasTileContent(data.tile)
        ? <CompetitionTile {...data.tile} size="poster-xl" />
        : <SeasonIcon season={data.tile.season} size={BOTTOM.seasonIcon} />}
    </div>
  );
}

export default function PosterD({ data }: { data: PosterData }) {
  const twoRows = data.rows.length > BAND.perRow;
  const bandHeight = twoRows ? BAND.twoRows : BAND.oneRow;
  const fit = bandFit(data.rows.length, bandHeight);
  return (
    <div
      className={POSTER_CLASS}
      style={{ ...printRoot(W, H), padding: `${PAD.y}px ${PAD.x}px`, display: 'flex', flexDirection: 'column', gap: ROW_GAP }}
    >
      <Background width={W} height={H} focus={BG_FOCUS} />
      <ResultsGrid
        fit={fit}
        cellWidth={RESULT_CELL.width}
        gap={bandGap(data.rows.length)}
        stretch={bandColumns(data.rows.length) >= LOOSE.below}
        style={{
          flex: 'none', height: bandHeight, boxSizing: 'border-box', padding: `${BAND.padding.y}px ${BAND.padding.x}px`,
          borderRadius: BAND.radius, background: POSTER_COLOR.panel,
        }}
      >
        {data.rows.map((row) => <ResultCell key={row.id} row={row} scale={fit.scale} />)}
      </ResultsGrid>
      <div style={{ flex: 'none', display: 'flex', alignItems: 'center', justifyContent: 'center', gap: NAME.gap }}>
        {data.clubName && <UI_ClubLogo clubName={data.clubName} size={NAME.logo} />}
        <div style={{ flex: '0 1 auto', minWidth: 0, maxWidth: INNER_W - (data.clubName ? NAME.logo + NAME.gap : 0) }}>
          <SwimmerName name={data.swimmerName} size={NAME.size} />
        </div>
      </div>
      <div style={{ flex: '1 1 0', minHeight: 0, display: 'flex', alignItems: 'center', gap: BOTTOM.gap }}>
        {hasEmblem(data.emblem) && <PosterEmblem emblem={data.emblem} size={twoRows ? BOTTOM.emblem.twoRows : BOTTOM.emblem.oneRow} />}
        <div
          style={{
            flex: '1 1 0', minWidth: 0, boxSizing: 'border-box', padding: '30px 24px 34px', borderRadius: BOTTOM.radius,
            background: POSTER_COLOR.panel, display: 'flex', flexDirection: 'column', alignItems: 'center', gap: 14,
          }}
        >
          <CompetitionName name={data.competitionName} size={BOTTOM.name} />
          <SeasonLine data={data} size={BOTTOM.season} />
        </div>
        <YearTile data={data} />
      </div>
    </div>
  );
}
