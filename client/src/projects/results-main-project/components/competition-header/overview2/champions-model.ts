// Лидер плитки Champions: чьё имя стоит на ней и за что.
// Правила — docs/competition-overview-cards.md, «Плитка Champions». Тест — champions-model.test.mjs.

import type { CompetitionOverview, OverviewBestSwim, OverviewMedalist } from '../types';

type ChampionsSource = Pick<
  CompetitionOverview, 'best_swim' | 'best_swim_male' | 'best_swim_female' | 'top_medalists'
>;

export type ChampionsLeader =
  | { by: 'points'; swim: OverviewBestSwim }
  /** `tied` — у скольких ещё пловцов ровно такой же набор медалей. */
  | { by: 'medals'; swimmer: OverviewMedalist; tied: number };

/**
 * Есть международные очки — лучший заплыв по ним. Нет ни у кого — первый из самых титулованных
 * (их порядок и ничьи считает сервер). Медалей не вручали (`hasAwards`) — лидера нет.
 */
export function championsLeader(overview: ChampionsSource, hasAwards: boolean): ChampionsLeader | null {
  const [swim] = [overview.best_swim_male, overview.best_swim_female, overview.best_swim]
    .filter((s): s is OverviewBestSwim => s != null)
    .sort((a, b) => b.international_points - a.international_points);
  if (swim) return { by: 'points', swim };

  const [swimmer, ...tied] = (hasAwards && overview.top_medalists) || [];
  return swimmer ? { by: 'medals', swimmer, tied: tied.length } : null;
}
