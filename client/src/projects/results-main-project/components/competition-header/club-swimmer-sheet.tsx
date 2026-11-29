import React, { useRef } from 'react';
import ThemeSheet from '../../../components/theme-sheet/theme-sheet';
import SwimRow from '../../../components/swim-row/swim-row';
import type { Result } from '../../../../utils/interfaces/results';

// Окно пловца из панели клуба таба Clubs (Влад, 29.11.2026: «поставь попап на пловцов, а в
// нём линк на их профиль или линк на заплывы на этом соревновании или cancel… и чтобы был
// список заплывов и места за них»). Заплывы — те же строки, что видит панель (день и
// возрастная категория уже применены вызывающим), без нового запроса. Строка — общая
// `SwimRow` (время через UI_SwimTime, место медальным кружком, как в протоколе); очки клубу —
// подписью во второй линии. Эстафета, в которой он плыл, — строкой команды с составом.

interface Props {
  open: boolean;
  onClose(): void;
  name: string;
  club: string;
  /** Его заплывы в рамках панели: личные + эстафеты, где он в составе. */
  rows: Result[];
  placeOf(r: Result): number | null;
  pointsOf(r: Result): number;
  profileHref: string | null;
  swimsHref: string | null;
}

const actionBase =
  'flex w-full items-center justify-center rounded-[12px] px-4 py-3 text-[14px] font-extrabold no-underline sm:py-2 sm:text-[13px]';

export default function ClubSwimmerSheet({ open, onClose, name, club, rows, placeOf, pointsOf, profileHref, swimsHref }: Props) {
  const firstActionRef = useRef<HTMLAnchorElement>(null);
  const swims = [...rows].sort((a, b) => (a.day_number ?? 0) - (b.day_number ?? 0));
  const clubPoints = swims.reduce((s, r) => s + pointsOf(r), 0);

  return (
    <ThemeSheet
      open={open}
      onClose={onClose}
      title={name}
      subtitle={<><span dir="auto">{club}</span> · {swims.length} {swims.length === 1 ? 'swim' : 'swims'}{clubPoints > 0 ? ` · ${clubPoints} club pts` : ''}</>}
      initialFocusRef={firstActionRef}
      footer={(
        <div className="flex flex-col gap-2">
          {profileHref && (
            <a ref={firstActionRef} href={profileHref} className={actionBase}
              style={{ background: 'var(--theme-primary)', color: 'var(--theme-mode-accent-text)' }}>
              Swimmer profile
            </a>
          )}
          {swimsHref && (
            <a href={swimsHref} className={actionBase}
              style={{ background: 'var(--theme-mode-surface-alt)', color: 'var(--theme-mode-accent-on-surface)',
                boxShadow: 'inset 0 0 0 1px var(--theme-mode-border)' }}>
              Swims at this competition
            </a>
          )}
          <button type="button" onClick={onClose} className={`${actionBase} cursor-pointer bg-transparent`}
            style={{ color: 'var(--theme-mode-text-muted)' }}>
            Cancel
          </button>
        </div>
      )}
    >
      {swims.length === 0 ? (
        <div className="py-3 text-[12.5px] font-semibold" style={{ color: 'var(--theme-mode-text-muted)' }}>
          No swims in the loaded results.
        </div>
      ) : (
        <ul className="m-0 flex list-none flex-col gap-1.5 p-0">
          {swims.map((r, i) => {
            const pts = pointsOf(r);
            return (
              <li key={r.id ?? i}>
                <SwimRow
                  className="src-club-swimmer-sheet"
                  stroke={r.event_style_name}
                  distance={String(r.event_style_len ?? '')}
                  poolType={r.pool_type}
                  time={r.time}
                  quality={r.suspect_reason ? { kind: 'protocol', reason: r.suspect_reason } : null}
                  timeFail={r.time_fail}
                  timeFailNote={r.time_fail_note}
                  // Рекорд, побитый этим заплывом, — с сервера, как в протоколе (вариант A).
                  record={r.record ? { ...r.record, isNew: true } : null}
                  heatType={r.heat_type}
                  place={{ kind: 'medal', value: placeOf(r), isAward: r.is_award ?? true }}
                  swimmer={r.is_relay
                    ? { name: r.relay_team_name?.trim() || club, club: r.relay_team_name?.trim() || club, isRelay: true,
                        relaySwimmersName: r.relay_swimmers_name ?? null, showClubIcon: false }
                    : null}
                  date={r.date}
                  extras={pts > 0 ? (
                    <span className="whitespace-nowrap font-extrabold" style={{ color: 'var(--theme-mode-accent-on-surface)' }}>
                      +{pts} club pts
                    </span>
                  ) : null}
                />
              </li>
            );
          })}
        </ul>
      )}
    </ThemeSheet>
  );
}
