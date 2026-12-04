import React from 'react';

/**
 * Иконка дисциплины — ссылка на заплыв в протоколе. Ссылка именно она, а не время: у
 * помеченного времени `UI_SwimTime` рисует КНОПКУ-объяснялку, а кнопка внутри `<a>`
 * невалидна и отдавала бы клик по «⚠» в переход. Адрес приходит пропом — у My media и у
 * попапов он разный.
 */
export default function UI_SwimLink({ href, discipline, children }: {
  href: string;
  /** «50m free» — для подписи ссылки. */
  discipline: string;
  children: React.ReactNode;
}) {
  const label = `${discipline} — open this swim in the results`;
  return (
    <a
      href={href}
      title={label}
      aria-label={label}
      className="block w-fit rounded-[8px] transition-shadow hover:shadow-[0_0_0_2px_var(--t-accent-border)] focus-visible:shadow-[0_0_0_2px_var(--t-accent)] focus-visible:outline-none"
    >
      {children}
    </a>
  );
}
