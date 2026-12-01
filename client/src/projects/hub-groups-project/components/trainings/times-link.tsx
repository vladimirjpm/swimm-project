import React from 'react';
import { routes } from '../../../../utils/routes';
import { useTrainingsTab } from './trainings-context';

/**
 * «⏱ Sets & times ↗» — заметная ссылка на таблицу времён одной тренировки
 * (`/groups/{slug}/results?tab=trainings&date=…`; просьба Влада 01.12.2026). Одна и в карточке
 * ленты Trainings, и в шапке прошедшего занятия. Настоящая ссылка, а не кнопка: открывается в новой
 * вкладке средней кнопкой и копируется.
 */
function TimesLink({ date, className = '' }: {
  /** День тренировки, `yyyy-MM-dd`. */
  date: string;
  className?: string;
}) {
  const { group } = useTrainingsTab();
  return (
    <a
      href={routes.groupTrainingTimes(group.slug, date)}
      className={`inline-flex h-8 flex-none items-center gap-1.5 rounded-full border px-3 text-[12px] font-extrabold no-underline ${className}`}
      style={{ borderColor: 'var(--deep-accent)', background: 'var(--deep-accent-chip)', color: 'var(--deep-accent)' }}
    >
      <span aria-hidden="true">⏱</span>
      Sets &amp; times
      <span aria-hidden="true">↗</span>
    </a>
  );
}

export default TimesLink;
