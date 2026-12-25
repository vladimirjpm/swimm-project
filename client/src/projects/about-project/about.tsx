import React from 'react';
import '../home-project/home.css';
import '../components/deep/deep-theme.css';
import HomeHeader from '../home-project/components/home-header';
import HomeAbout from '../home-project/components/home-about';
import { useDeepThemeClass } from '../components/deep/use-deep-theme-class';
import { routes } from '../../utils/routes';

// Страница `/about` — рассказ о сайте для человека. До 25.12.2026 здесь стояла заглушка
// («ABOUT 11 : …»), хотя страница есть в sitemap и в меню.
//
// Главное содержимое — тот же блок «Что умеет сайт», что на главной (`HomeAbout`): текст
// согласован с Владом и живёт в одном месте, второй копии нет. Ниже — разделы сайта ссылками.
// Серверный текст для поисковиков и ИИ-агентов собирается отдельно (`SeoText.AboutBody`).

const SECTIONS: { title: string; body: string; href: string }[] = [
  {
    title: 'Competitions',
    body: 'Results of Israeli swimming competitions: every event, heat and split, club standings and medals.',
    href: routes.competitionsList(),
  },
  {
    title: 'Season best',
    body: 'The fastest swims of the season by event, age and gender.',
    href: routes.seasonBest({}),
  },
  {
    title: 'Records',
    body: 'National records by country, world, junior and masters records.',
    href: routes.records({}),
  },
  {
    title: 'Head to head',
    body: 'National records of two countries side by side: who is faster in each event, and by how much.',
    href: routes.records({ tab: 'h2h' }),
  },
  {
    title: 'Normatives',
    body: 'Qualifying times for every level, by stroke, pool and age group.',
    href: routes.normatives(),
  },
  {
    title: 'Groups',
    body: 'A training group for a coach and swimmers: schedule, who is coming, lanes and results.',
    href: routes.groupsList(),
  },
];

const LEGAL_LINK = 'text-[var(--t-text-3)] no-underline hover:text-[var(--t-accent)]';

function About() {
  const deep = useDeepThemeClass();

  return (
    <div className={`home-page ${deep} relative min-h-screen overflow-x-clip pb-16 text-[var(--t-text)]`}>
      <div className="hp-shimmer" aria-hidden="true" />

      <HomeHeader active="about" />

      <section className="relative px-5 pt-[26px] lg:px-16 lg:pt-[46px]">
        <h1 className="text-[40px] font-black leading-[0.95] tracking-[-0.04em] text-[var(--t-text)] lg:text-[72px]">
          About SwimHub
        </h1>
        <p className="mt-4 max-w-[640px] text-[14.5px] leading-[1.55] text-[var(--t-text-2)] lg:text-[18px] lg:leading-[1.6]">
          Swimming results, records and normatives from Israel, with a video next to every swim.
        </p>
      </section>

      <HomeAbout />

      <section className="relative px-5 pt-10 lg:px-16 lg:pt-14" aria-labelledby="about-sections-title">
        <h2
          id="about-sections-title"
          className="text-[11px] font-extrabold uppercase tracking-[0.22em] text-[var(--t-accent-text)] lg:text-[15px]"
        >
          What is on the site
        </h2>
        <div className="mt-5 grid grid-cols-1 gap-3 sm:grid-cols-2 lg:grid-cols-3 lg:gap-[18px]">
          {SECTIONS.map((s) => (
            <a
              key={s.title}
              href={s.href}
              className="hp-about-solid flex flex-col gap-2 rounded-[18px] border border-[var(--t-border-2)] p-[18px] text-inherit no-underline shadow-[var(--t-shadow)] transition-colors hover:border-[var(--t-accent)] focus-visible:border-[var(--t-accent)] focus-visible:outline focus-visible:outline-[3px] focus-visible:outline-offset-[3px] focus-visible:outline-[var(--t-accent)] lg:rounded-[22px] lg:p-6"
            >
              <span className="text-[19px] font-black tracking-[-0.02em] text-[var(--t-text)] lg:text-[22px]">{s.title}</span>
              <span className="text-[13.5px] leading-[1.5] text-[var(--t-text-2)]">{s.body}</span>
            </a>
          ))}
        </div>
      </section>

      <nav aria-label="Legal" className="relative mt-10 flex flex-wrap gap-x-5 gap-y-2 px-5 text-[12.5px] font-semibold lg:px-16">
        <a href={routes.privacy()} className={LEGAL_LINK}>Privacy policy</a>
        <a href={routes.terms()} className={LEGAL_LINK}>Terms of use</a>
        <a href={routes.home()} className={LEGAL_LINK}>Home</a>
      </nav>
    </div>
  );
}

export default About;
