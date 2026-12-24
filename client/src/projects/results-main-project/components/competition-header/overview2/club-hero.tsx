import React from 'react';
import type { OverviewClub } from '../types';
import UI_ClubIcon from '../../../../components/mix/club-icon/club-icon';
import UI_ClubNowHint from '../../../../components/mix/club-now/club-now';
import type { ClubLeaders } from './top-clubs-model';

// Витрина клуба-лидера карточки Top clubs. Кого в неё ставить, решает clubLeaders
// (top-clubs-model.ts); правила — docs/competition-overview-cards.md, «Top clubs».

interface Props {
  club: OverviewClub;
  /** points — чемпион по клубным очкам; medals — очков на старте нет, первый по медалям. */
  by: ClubLeaders<OverviewClub>['by'];
  /** Рядом стоит клуб с теми же медалями. */
  tied: boolean;
  showMedals: boolean;
  onOpenClub?(club: string): void;
}

function MedalCell({ icon, count }: { icon: string; count: number }) {
  return (
    <span className="flex flex-col gap-px rounded-[9px] py-1.5" style={{ background: 'var(--m-surface)' }}>
      <span className="text-[15px] font-black">{count}</span>
      <span className="text-[10px] font-bold" style={{ color: 'var(--theme-mode-text-secondary)' }}>{icon}</span>
    </span>
  );
}

export default function ClubHero({ club, by, tied, showMedals, onOpenClub }: Props) {
  const byPoints = by === 'points';
  const title = byPoints ? 'Champion club' : tied ? 'Medal table · tied' : 'Medal table leader';

  return (
    <button type="button" onClick={() => onOpenClub?.(club.club)} className="ov2-card__hero min-h-11">
      <span
        className="rounded-full px-[11px] py-[3px] text-[10px] font-extrabold uppercase tracking-[0.08em]"
        style={{ background: 'var(--m-solid)', color: 'var(--m-on-solid)' }}
      >
        {title}
      </span>
      <span
        className="flex h-24 w-24 flex-none items-center justify-center rounded-full"
        style={{ background: 'var(--m-surface)', border: '2px solid color-mix(in srgb, var(--m) 30%, transparent)', boxShadow: '0 6px 18px color-mix(in srgb, var(--m) 14%, transparent)' }}
      >
        {/* Лого клуба; UI_ClubIcon сам падает на no-club.png, полосатый плейсхолдер с
            инициалами остаётся подложкой. */}
        <span className="ov2-logo h-[76px] w-[76px] text-[15px]">
          <UI_ClubIcon clubName={club.club} clubId={club.clubId} iconWidth="full" />
        </span>
      </span>
      <span dir="auto" className="text-[17px] font-black leading-[1.25] text-wrap-pretty">{club.club}</span>
      <UI_ClubNowHint printed={club.club} clubId={club.clubId} now={club.clubNow} className="text-[12px]" />
      {byPoints && (
        <span className="flex items-baseline justify-center gap-1.5">
          <span className="ov2-card__value text-[30px] leading-none">{club.points}</span>
          <span className="text-[11px] font-extrabold tracking-[0.06em] opacity-70" style={{ color: 'var(--m-solid)' }}>
            POINTS
          </span>
        </span>
      )}
      {showMedals && (
        <span className="grid w-full grid-cols-3 gap-1.5">
          <MedalCell icon="🥇" count={club.gold} />
          <MedalCell icon="🥈" count={club.silver} />
          <MedalCell icon="🥉" count={club.bronze} />
        </span>
      )}
      {/* «scoring swims», а не «results»: successfulCount — заплывы, ПРИНЁСШИЕ очки, а не
          все заплывы клуба. С «results» падение цифры вдвое при Combine All Results
          читалось как потеря данных (у клуба 132 заплыва при 95 очковых). */}
      <span
        className="text-[11.5px] font-bold"
        style={{ color: 'var(--theme-mode-text-secondary)' }}
        title={byPoints ? "Swims that scored club points — not the club's total number of swims" : undefined}
      >
        {club.swimmerCount} swimmers{byPoints && ` · ${club.successfulCount} scoring swims`}
      </span>
      <span className="ov2-card__link">Club page →</span>
    </button>
  );
}
