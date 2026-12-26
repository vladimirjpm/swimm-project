import React from 'react';
import type { OverviewClubDivisionLine } from '../types';
import UI_ClubNowHint from '../../../../components/mix/club-now/club-now';

// Таблица одного зачёта (юниоры или взрослые) на табе Clubs — столбцы итоговой таблицы
// федерации «ניקוד נוער/בוגרים סופי»: мужчины, женщины, всего. Медалей нет: федерация их в
// этих таблицах не печатает, а медали протокола к зачёту не привязаны (юниор в вечернем
// финале приносит очки в оба зачёта). Строка кликается, как в общем зачёте, — разбор клуба.

const ROW_SELECTED_BG = 'color-mix(in srgb, var(--theme-primary) 8%, transparent)';

interface Props {
  lines: OverviewClubDivisionLine[];
  selectedClub: string | null;
  onSelect(club: string): void;
}

export default function ClubDivisionTable({ lines, selectedClub, onSelect }: Props) {
  if (lines.length === 0) {
    return (
      <div className="py-6 text-center text-[12.5px] font-semibold" style={{ color: 'var(--theme-mode-text-muted)' }}>
        No points in this standing yet.
      </div>
    );
  }

  return (
    <table className="w-full border-collapse text-[12.5px]">
      <thead>
        <tr className="text-left text-[10px] font-extrabold uppercase tracking-wide" style={{ color: 'var(--theme-mode-text-muted)' }}>
          <th className="py-1 pr-2">#</th>
          <th className="py-1 pr-2">Club</th>
          <th className="py-1 pr-2 text-right" title="Men">♂</th>
          <th className="py-1 pr-2 text-right" title="Women">♀</th>
          <th className="py-1 text-right" title="Total, including mixed relays">Points</th>
        </tr>
      </thead>
      <tbody>
        {lines.map((l, i) => (
          <tr
            key={l.club}
            className={`cursor-pointer border-t ${selectedClub === l.club ? 'font-extrabold' : ''}`}
            style={{
              borderColor: 'var(--theme-mode-border)',
              background: selectedClub === l.club ? ROW_SELECTED_BG : undefined,
            }}
            onClick={() => onSelect(l.club)}
          >
            <td className="py-1.5 pr-2 font-bold" style={{ color: 'var(--theme-mode-text-muted)' }}>{i + 1}</td>
            <td className="py-1.5 pr-2 font-bold">
              <span dir="auto">{l.club}</span>{' '}
              <UI_ClubNowHint printed={l.club} clubId={l.club_id} now={l.club_now} />
            </td>
            <td className="py-1.5 pr-2 text-right">{l.men}</td>
            <td className="py-1.5 pr-2 text-right">{l.women}</td>
            <td className="py-1.5 text-right font-extrabold" style={{ color: 'var(--theme-primary)' }}>{l.points}</td>
          </tr>
        ))}
      </tbody>
    </table>
  );
}
