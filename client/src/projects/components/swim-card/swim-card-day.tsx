import React from 'react';
import UI_DateIcon from '../mix/date-icon/date-icon';
import './swim-card.css';

/** Полоса дня внутри карточки многодневки: день недели · дата · сколько заплывов. */
export default function UI_SwimCardDay({ date, count }: { date: string; count: number }) {
  const [y, m, d] = date.split('-').map(Number);
  const weekday = new Date(y, m - 1, d).toLocaleDateString('en-US', { weekday: 'short' });
  return (
    <div className="mmc-day">
      <span className="hp-mono text-[10.5px] font-extrabold uppercase tracking-[0.06em] text-[var(--t-text-2)]">
        {weekday}
      </span>
      <UI_DateIcon
        styleType="row-style-1"
        date={date}
        fontClassName="hp-mono text-[10.5px] font-extrabold text-[var(--t-text)]"
      />
      <span className="hp-mono text-[10.5px] font-extrabold text-[var(--t-text-2)]">
        · {count} {count === 1 ? 'swim' : 'swims'}
      </span>
    </div>
  );
}
