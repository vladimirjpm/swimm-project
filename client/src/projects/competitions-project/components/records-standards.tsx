import React from 'react';
import { routes } from '../../../utils/routes';
import { IconArrowsLeftRight, IconFlag, IconGlobe, IconRuler, IconStar } from '../calendar/calendar-icons';

/*
 * Полоса «Records & standards» под календарём: четыре ссылки на рекорды и плитка Normatives.
 * Normatives — обычная ссылка на `/normatives` с 16.12.2026 (до того страницы не было и плитка
 * стояла «Soon», решение В7). Пути из макета (`· /records`) — пометки дизайнера, на витрину не идут.
 */

const LINKS: { title: string; hint: string; href: string; Icon: typeof IconFlag }[] = [
  { title: 'National records', hint: 'By country', href: routes.records(), Icon: IconFlag },
  { title: 'World records', hint: 'LCM · SCM', href: routes.records({ tab: 'world' }), Icon: IconGlobe },
  { title: 'World junior', hint: 'Under 18/19', href: routes.records({ tab: 'junior' }), Icon: IconStar },
  { title: 'H2H records', hint: 'Compare two countries', href: routes.recordsCompare(), Icon: IconArrowsLeftRight },
];

function RecordsStandards() {
  return (
    <section className="relative pt-[38px] lg:pt-16" aria-label="Records and standards">
      <h2 className="m-0 mb-3 text-[20px] font-extrabold text-[var(--t-text)]">Records &amp; standards</h2>

      <div className="grid grid-cols-2 gap-2 lg:grid-cols-5 lg:gap-3">
        {LINKS.map(({ title, hint, href, Icon }) => (
          <a
            key={title}
            href={href}
            className="cc-focus flex min-h-[96px] flex-col gap-[10px] rounded-[14px] border border-[var(--t-border-2)] bg-[var(--t-surface)] p-4 text-inherit no-underline shadow-[var(--t-shadow)] backdrop-blur-[14px] hover:border-[var(--t-accent)]"
          >
            <Icon size={22} className="text-[var(--t-accent)]" />
            <span className="flex flex-col gap-[2px]">
              <span className="text-[14px] font-semibold text-[var(--t-text)]">{title}</span>
              {/* На телефоне — только иконка и заголовок. */}
              <span className="hidden text-[12px] text-[var(--t-text-2)] lg:block">{hint}</span>
            </span>
          </a>
        ))}

        {/* Десктоп: пятая плитка в ряду. */}
        <a
          href={routes.normatives()}
          className="cc-focus hidden min-h-[96px] flex-col gap-[10px] rounded-[14px] border border-[var(--t-border-2)] bg-[var(--t-surface)] p-4 text-inherit no-underline shadow-[var(--t-shadow)] backdrop-blur-[14px] hover:border-[var(--t-accent)] lg:flex"
        >
          <IconRuler size={22} className="text-[var(--t-accent)]" />
          <span className="flex flex-col gap-[2px]">
            <span className="text-[14px] font-semibold text-[var(--t-text)]">Normatives</span>
            <span className="text-[12px] text-[var(--t-text-2)]">Qualifying times</span>
          </span>
        </a>
      </div>

      {/* Телефон: Normatives отдельной строкой во всю ширину. */}
      <a
        href={routes.normatives()}
        className="cc-focus mt-2 flex h-11 items-center gap-[10px] rounded-[14px] border border-[var(--t-border-2)] bg-[var(--t-surface)] px-4 text-inherit no-underline shadow-[var(--t-shadow)] backdrop-blur-[14px] lg:hidden"
      >
        <IconRuler size={18} className="text-[var(--t-accent)]" />
        <span className="text-[13px] font-semibold text-[var(--t-text)]">Normatives</span>
      </a>
    </section>
  );
}

export default RecordsStandards;
