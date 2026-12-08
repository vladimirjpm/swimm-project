import React from 'react';
import type { RsvpNote, TrainingLanePerson, TrainingLaneView } from '../types';
import { levelInk } from './level-color';

/**
 * Общие кирпичи вида по дорожкам на занятие (хендофф group-club-changes §6, вариант 3b; план
 * docs/plans/entity-hero-roles-plan.md §5, Ш3.3): кружок человека `PoolCircle`, подпись источника
 * раскладки `sourceCaption` и быстрые заметки к ответу `RsvpNotes`. Сами бассейны — `trainings/next/lane-block.tsx`
 * (участник, Т5; тренер, Т6); раскладку считает сервер (`lane_view` в личном ответе RSVP).
 *
 * Цвета — роли темы: вода `--deep-pool-*`, иду `--deep-live`, не уверен `--deep-gold*`, не приду
 * `--deep-danger`; заливка плашки — цвет уровня дорожки. Свой кружок — с кольцом `--deep-live-border`.
 */

const NOTE_LABEL: Record<RsvpNote, string> = {
  late: 'Late ~10 min', 'first-hour': '1st hour only', 'leaving-early': 'Leaving early',
};
const NOTES: RsvpNote[] = ['late', 'first-hour', 'leaving-early'];

/** Подпись источника раскладки: «Coach's plan» / «Who is in the water» / «Auto · by level». */
function sourceCaption(view: TrainingLaneView): string {
  if (view.source === 'plan') return "Coach's plan";
  if (view.source === 'water') return 'Who is in the water';
  return view.lanes.some((l) => l.level) ? 'Auto · by level' : 'Auto';
}

function personTitle(p: TrainingLanePerson): string {
  const parts = [p.name ?? 'Member', p.answer === 'maybe' ? 'not sure' : 'going'];
  if (p.note) parts.push(NOTE_LABEL[p.note].toLowerCase());
  if (p.claims > 1) parts.push(`${p.claims} accounts say this is them`);
  return parts.join(' · ');
}

/**
 * Плашка человека высотой 26px (или 20px в мини-бассейне вида Next, `size={20}`): сплошная — идёт,
 * пунктир золотом — не уверен; своя — с кольцом. Внутри — имя без фамилии (`first_name`, решение Влада
 * 08.12.2026: «имена полностью, но без фамилий»; раньше была первая буква), полное имя — в подсказке.
 * Имя скрыто («Who's coming: coach only») — пустой кружок, как раньше.
 * Заливка — цвет уровня дорожки (`color` = `levelColor`, как кружки доски тренера; решение Влада
 * 08.12.2026 «сделай цвета по уровням», раньше был пол); нет уровня — `--deep-text-mute`.
 */
/** Подпись плашки: имя без фамилии; сервер его не прислал — полное имя. */
function shortName(p: TrainingLanePerson): string {
  return (p.first_name ?? p.name ?? '').trim() || '?';
}

function PoolCircle({ p, size = 26, color = null }: { p: TrainingLanePerson; size?: 20 | 26; color?: string | null }) {
  const hidden = p.name == null;
  const maybe = p.answer === 'maybe';
  const style: React.CSSProperties = maybe
    ? {
      background: 'color-mix(in srgb, var(--deep-card-bg) 70%, transparent)',
      color: 'var(--deep-gold)',
      border: '2px dashed var(--deep-gold-bar)',
    }
    : {
      background: hidden ? 'var(--deep-text-ghost)' : color ?? 'var(--deep-text-mute)',
      color: !hidden && color ? levelInk(color) : 'var(--deep-accent-ink)',
      border: '2px solid var(--deep-card-bg)',
    };
  if (p.is_me) style.boxShadow = '0 0 0 3px var(--deep-live-border)';
  else if (!maybe) style.boxShadow = '0 1px 3px rgba(8,60,84,.18)';

  return (
    <span className="relative flex-none" title={personTitle(p)}>
      <span
        className={`flex items-center justify-center whitespace-nowrap rounded-full font-extrabold ${size === 20
          ? `h-[20px] text-[10px] ${hidden ? 'w-[20px]' : 'min-w-[20px] px-1.5'}`
          : `h-[26px] text-[11.5px] ${hidden ? 'w-[26px]' : 'min-w-[26px] px-2'}`}`}
        style={style}
      >
        {!hidden && <bdi>{shortName(p)}</bdi>}
      </span>
      {p.claims > 1 && (
        <span
          aria-label={`${p.claims} accounts claim this swimmer`}
          className="hp-mono absolute -right-1 -top-1 flex h-[13px] min-w-[13px] items-center justify-center rounded-full px-[2px] text-[8.5px] font-extrabold"
          style={{ background: 'var(--deep-ow)', color: 'var(--deep-accent-ink)' }}
        >
          {p.claims}
        </span>
      )}
    </span>
  );
}

/** Быстрые заметки к «иду / не уверен» — одна на выбор; повторный тап снимает. */
function RsvpNotes({
  current, onPick, disabled,
}: {
  current: RsvpNote | null;
  onPick: (next: RsvpNote | null) => void;
  disabled?: boolean;
}) {
  return (
    <div className="flex flex-wrap gap-1.5" role="group" aria-label="Add a note">
      {NOTES.map((n) => {
        const on = current === n;
        return (
          <button
            key={n}
            type="button"
            disabled={disabled}
            aria-pressed={on}
            onClick={() => onPick(on ? null : n)}
            className="h-[30px] cursor-pointer rounded-full border px-2.5 text-[11.5px] font-extrabold disabled:cursor-default disabled:opacity-50"
            style={on
              ? { background: 'var(--deep-accent-chip)', borderColor: 'var(--deep-accent-border)', color: 'var(--deep-accent)' }
              : { background: 'var(--deep-card-bg)', borderColor: 'var(--deep-card-border)', color: 'var(--deep-text-mute)' }}
          >
            {NOTE_LABEL[n]}
          </button>
        );
      })}
    </div>
  );
}

export { RsvpNotes, PoolCircle, sourceCaption };
