import React from 'react';
import { HOME_REGION, HOME_REGION_LABEL } from '../../../utils/constants/home-region';
import { COUNTRY_ALL, useCountries, useCountry } from '../../../utils/country-filter';
import { seasonLabel, seasonStartYear } from '../../../utils/helpers/season-helper';

/*
 * Заголовок /competitions. Десктоп (≥ lg, хендофф competitions_home-3, 2b) — одна строка ≤ 48px:
 * «Competitions» 28px + надзаголовок сезона по базовой линии, чтобы мини-месяц и кубы начинались
 * сразу под ним. Телефон — надзаголовок над крупным h1 (как было, Б12).
 */
function CompetitionsHero() {
  // Подпись страны следует общему фильтру витрины (utils/country-filter.ts).
  const country = useCountry();
  const countries = useCountries();
  const countryLabel =
    country === COUNTRY_ALL
      ? 'All countries'
      : country === HOME_REGION
        ? HOME_REGION_LABEL
        : (countries.find((c) => c.code === country)?.name ?? country);
  return (
    <section className="relative flex flex-col-reverse gap-2 lg:flex-row lg:items-baseline lg:gap-[14px]">
      <h1 className="m-0 text-[44px] font-black leading-[0.92] tracking-[-0.045em] text-[var(--t-text)] lg:text-[28px] lg:leading-tight lg:tracking-[-0.02em]">
        Competitions
      </h1>
      <p className="m-0 text-[11px] font-extrabold uppercase tracking-[0.28em] text-[var(--t-accent-text)] lg:tracking-[0.2em]">
        {`Season ${seasonLabel(seasonStartYear())} · ${countryLabel}`}
      </p>
    </section>
  );
}

export default CompetitionsHero;
