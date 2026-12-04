import React from 'react';

/** Группа строк попапа: подпись сезона (null — без подписи) и сами строки. */
export interface SeasonGroup<T> {
  key: string;
  /** «2025/26», «Season unknown»; null — одна группа выбранного сезона, подпись не нужна. */
  label: string | null;
  rows: T[];
}

/**
 * Строки блоков Records / Season bests попапа Activity: при сезоне — один список, при ∞ —
 * группы по сезонам с подписью `.deep-history-season__label`, как у блока Competitions.
 */
export default function SeasonGroups<T>({ groups, renderRow }: {
  groups: SeasonGroup<T>[];
  renderRow: (row: T) => React.ReactNode;
}) {
  return (
    <>
      {groups.map((g) => (
        <div key={g.key} className={g.label != null ? 'deep-history-season' : undefined}>
          {g.label != null && <div className="deep-history-season__label">{g.label}</div>}
          <div className="deep-list">{g.rows.map(renderRow)}</div>
        </div>
      ))}
    </>
  );
}
