import React, { useMemo } from 'react';
import UI_SwimCard from '../../../components/swim-card/swim-card';
import UI_SwimCardRow from '../../../components/swim-card/swim-card-row';
import UI_SwimCardDay from '../../../components/swim-card/swim-card-day';
import type { SwimCardSwim } from '../../../components/swim-card/swim-card-swim';
import { isoToDmy, sameDay, swimsByDay } from '../../../components/swim-card/swim-card-helpers';
import { competitionTileData } from '../../../../utils/helpers/competition-source';
import { courseShortLabel } from '../../../../utils/helpers/course';
import { routes } from '../../../../utils/routes';

/**
 * Карточка соревнования попапов Medals и Level — `UI_SwimCard` из общего `swim-card/` (только
 * чтение). Ссылки (Р4, решение Влада 04.12.2026): название соревнования → его заплывы пловца
 * (`competitionSwims` с `swimmerId` и `eventId`), иконка стиля → тот же адрес с `resultId`.
 * `swims` — заплывы ОДНОЙ карточки (одно соревнование или одно событие многодневки).
 */
export default function SwimmerSwimCard({ swims, swimmerId, countLabel, right }: {
  swims: SwimCardSwim[];
  swimmerId: number;
  /** Хвост мета-строки: «2 medals», «1 swim». */
  countLabel: (n: number) => string;
  /** Слот справа в строке (попап Level — дуга разряда). */
  right?: (swim: SwimCardSwim) => React.ReactNode;
}) {
  const first = swims[0];
  const days = useMemo(() => swimsByDay(swims), [swims]);
  const multiDay = days.length > 1;
  const showDate = !multiDay && swims.some((s) => !sameDay(first.competition_date, s.date));
  const earliest = days[days.length - 1].swims[0];
  const headerDate = multiDay
    ? `${isoToDmy(days[days.length - 1].date)} – ${isoToDmy(days[0].date)}`
    : first.competition_date;
  const tile = competitionTileData({
    name: first.competition_name,
    date: first.competition_date,
    category: first.category,
    is_championship: first.is_championship,
    emblem_url: first.emblem_url,
  });

  return (
    <UI_SwimCard
      tile={tile}
      name={first.competition_name}
      isChampionship={first.is_championship}
      competitionHref={routes.competitionSwims(earliest.competition_id, { swimmerId, eventId: earliest.event_id })}
      meta={<>{headerDate} · {courseShortLabel(first.pool_type)} · {countLabel(swims.length)}</>}
    >
      {days.map((day, dayIdx) => (
        <React.Fragment key={day.date}>
          {multiDay && <UI_SwimCardDay date={day.date} count={day.swims.length} />}
          {day.swims.map((s, i) => (
            <UI_SwimCardRow
              key={s.result_id}
              swim={s}
              first={i === 0 && (multiDay || dayIdx === 0)}
              showDate={showDate}
              swimHref={routes.competitionSwims(s.competition_id, { swimmerId, resultId: s.result_id })}
              right={right?.(s)}
            />
          ))}
        </React.Fragment>
      ))}
    </UI_SwimCard>
  );
}
