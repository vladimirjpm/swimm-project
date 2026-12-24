import React, { useLayoutEffect, useRef, useState } from 'react';
import {
  ABOUT_COPY,
  ABOUT_DEFAULT_ACTIVE,
  ABOUT_IMAGES,
  ABOUT_LANGS,
  type AboutLang,
} from './home-about-copy';

// Блок «Что умеет сайт» на главной (вариант F, «Витрина»): слева плитка с заголовком и большим
// превью активного пункта, справа пять пунктов столбиком на линии с кружками, снизу чипы.
// Спека — `!design_handoff/design_handoff_home_about_block2/…/README.md`.
//
// Что здесь НЕ случайно:
//  · язык переключается только у этого блока и не запоминается — остальная главная английская;
//  · пункт меняется только нажатием: ни автосмены, ни переключения по наведению;
//  · кнопки действия нет — это рассказ;
//  · заливка линии меряется по реальному положению кружка, а не считается из равных высот:
//    в RU и HE карточки разной высоты.

const FOCUS_RING =
  'focus-visible:outline focus-visible:outline-[3px] focus-visible:outline-offset-[3px] focus-visible:outline-[var(--t-accent)]';

const USER_ICON = (
  <svg aria-hidden="true" width="14" height="14" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="3" strokeLinecap="round" strokeLinejoin="round">
    <circle cx="12" cy="8" r="4" />
    <path d="M4 21c0-4 4-6 8-6s8 2 8 6" />
  </svg>
);

function HomeAbout() {
  const [lang, setLang] = useState<AboutLang>('en');
  const [active, setActive] = useState(ABOUT_DEFAULT_ACTIVE);
  const [fillHeight, setFillHeight] = useState(0);
  const stepsRef = useRef<HTMLDivElement>(null);

  const t = ABOUT_COPY[lang];
  const preview = ABOUT_IMAGES[active];

  // Заливка линии — от верха до центра кружка активного пункта. ResizeObserver покрывает и
  // ресайз окна, и смену языка (высоты карточек меняются), и догрузку шрифта.
  useLayoutEffect(() => {
    const steps = stepsRef.current;
    if (!steps) return undefined;
    const place = () => {
      const on = steps.querySelector<HTMLElement>('[aria-pressed="true"]');
      if (on) setFillHeight(on.offsetTop + on.offsetHeight / 2);
    };
    place();
    if (typeof ResizeObserver === 'undefined') return undefined;
    const observer = new ResizeObserver(place);
    observer.observe(steps);
    return () => observer.disconnect();
  }, [lang, active]);

  return (
    <section
      className="relative flex flex-col gap-5 px-5 pt-10 lg:gap-7 lg:px-16 lg:pt-14"
      aria-labelledby="hp-about-title"
      dir={lang === 'he' ? 'rtl' : 'ltr'}
      lang={lang}
    >
      <div className="flex items-center justify-between gap-4">
        <p className="text-[11px] font-extrabold uppercase tracking-[0.22em] text-[var(--t-accent-text)] lg:text-[15px]">
          {t.eyebrow}
        </p>
        <div className="deep-seg flex-none" role="group" aria-label="Language">
          {ABOUT_LANGS.map((l) => (
            <button
              key={l.key}
              type="button"
              className={`${lang === l.key ? 'active' : ''} ${FOCUS_RING}`}
              aria-pressed={lang === l.key}
              onClick={() => setLang(l.key)}
            >
              {l.label}
            </button>
          ))}
        </div>
      </div>

      <div className="grid grid-cols-1 items-stretch gap-4 lg:grid-cols-2 lg:gap-6">
        <div className="hp-about-tile flex flex-col gap-[14px] rounded-[20px] border border-[var(--t-accent-border)] p-5 shadow-[var(--t-shadow)] backdrop-blur-[14px] lg:gap-[18px] lg:rounded-[26px] lg:p-[34px]">
          <h2
            id="hp-about-title"
            className="text-[32px] font-black leading-[1.06] tracking-[-0.03em] text-[var(--t-text)] lg:text-[46px]"
          >
            {t.title}
          </h2>
          <p className="text-[15px] leading-[1.6] text-[var(--t-text)] lg:text-[17px]">{t.lead}</p>
          <div className="hp-about-solid relative aspect-[16/10] rounded-[16px] border border-[var(--t-border)]">
            <img
              key={preview.src}
              src={preview.src}
              alt={preview.alt}
              width={preview.width}
              height={preview.height}
              loading="lazy"
              className="absolute inset-3 h-[calc(100%-24px)] w-[calc(100%-24px)] rounded-[8px] object-contain"
            />
          </div>
          <p className="text-[15px] font-extrabold text-[var(--t-accent-text)]" aria-live="polite">
            {t.items[active].title}
          </p>
          <p className="mt-auto border-t border-[var(--t-border)] pt-4 text-[14px] font-bold text-[var(--t-text-2)]">
            {t.sign}
          </p>
        </div>

        <div ref={stepsRef} className="relative flex flex-col gap-3 ps-10">
          <div className="absolute bottom-0 start-[13px] top-0 w-[2px] rounded-[1px] bg-[var(--t-border-2)]" aria-hidden="true" />
          <div
            className="hp-about-fill absolute start-[12px] top-0 w-1 rounded-[2px] bg-[var(--t-accent)]"
            style={{ height: fillHeight }}
            aria-hidden="true"
          />
          {t.items.map((item, i) => {
            const on = i === active;
            const done = i < active;
            const image = ABOUT_IMAGES[i];
            return (
              <button
                key={image.src}
                type="button"
                aria-pressed={on}
                onClick={() => setActive(i)}
                className={`hp-about-solid relative flex w-full flex-1 cursor-pointer items-center gap-[14px] rounded-[18px] border-[1.5px] px-[14px] py-3 text-start text-[var(--t-text)] ${
                  on ? 'hp-about-step-on border-[var(--t-accent)]' : 'border-[var(--t-border-2)] shadow-[var(--t-shadow)]'
                } ${FOCUS_RING}`}
              >
                <span
                  className={`hp-about-solid absolute -start-10 top-1/2 flex h-7 w-7 -translate-y-1/2 items-center justify-center rounded-full border-2 text-[13px] font-black ${
                    on
                      ? 'hp-about-plate-on border-[var(--t-accent)] text-[var(--t-accent-ink)]'
                      : done
                        ? 'border-[var(--t-accent)] text-[var(--t-accent-text)]'
                        : 'border-[var(--t-border)] text-[var(--t-text-2)]'
                  }`}
                >
                  {i < 4 ? i + 1 : USER_ICON}
                </span>
                <img
                  src={image.src}
                  alt=""
                  width={image.width}
                  height={image.height}
                  loading="lazy"
                  className="aspect-[16/10] h-auto w-[76px] flex-none rounded-[10px] bg-[var(--t-surface2)] object-contain lg:w-[104px]"
                />
                <span>
                  <span className="block text-[15px] font-extrabold leading-[1.25] tracking-[-0.01em] lg:text-[16px]">
                    {item.title}
                  </span>
                  <span className="mt-1 block text-[13px] leading-[1.45] text-[var(--t-text-2)] lg:text-[13.5px]">
                    {item.body}
                  </span>
                </span>
              </button>
            );
          })}
        </div>
      </div>

      <div className="flex flex-wrap items-center gap-[10px]">
        <span className="me-[6px] text-[13px] font-extrabold text-[var(--t-text-2)]">{t.also}</span>
        {t.chips.map((chip) => (
          <span
            key={chip}
            className="rounded-full border border-[var(--t-border)] px-[14px] py-2 text-[13px] font-bold text-[var(--t-text)]"
          >
            {chip}
          </span>
        ))}
      </div>
    </section>
  );
}

export default HomeAbout;
