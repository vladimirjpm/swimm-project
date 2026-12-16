import React, { useEffect, useState } from 'react';
import '../../index.css';
import '../components/deep/deep-theme.css';
import { useTheme } from '../../hooks/useTheme';
import { useMode } from '../../hooks/useMode';
import AppTopbar from '../components/app-topbar/app-topbar';
import RecordsHelper from '../../utils/helpers/records-helper';
import { parseNormativesQuery } from '../../utils/routes';
import NormativesTable from './components/normatives-table';

/**
 * Страница `/normatives` — таблица нормативов уровней: дистанции одного стиля × лестница
 * уровней (MSMK … 3y), рядом мировой и национальный рекорд. Данные и расчёт — те же, что у
 * попапа «Normative Info» (`components/popup/normative/`): один справочник, один хук.
 *
 * Срез живёт в query (`routes.normatives`): стиль, бассейн, мастерсы и их возрастная полоса.
 * Палитра страницы — deep, как у `/records`; карточка таблицы — на токенах попапа нормативов.
 */
function NormativesProject() {
  useTheme();
  const { mode } = useMode();
  const themeClass = mode === 'dark' ? 'theme-deep' : 'theme-deep-light';

  // Таблица монтируется после загрузки справочника: её хук берёт начальный срез один раз.
  const [ready, setReady] = useState(false);
  useEffect(() => {
    let alive = true;
    RecordsHelper.whenReady().then(() => { if (alive) setReady(true); });
    return () => { alive = false; };
  }, []);

  const loaded = ready && Object.keys(RecordsHelper.getStandards().normatives ?? {}).length > 0;

  return (
    <div className={themeClass} style={{ background: 'var(--deep-page-bg)', minHeight: '100vh' }}>
      <AppTopbar active="normatives" />

      <main className="mx-auto w-full max-w-[1180px] px-3 pb-16 pt-[18px] text-[var(--t-text)] lg:px-4">
        <h1 className="m-0 text-[26px] font-bold tracking-[-0.01em] text-[var(--t-text)]">Normatives</h1>
        <div className="deep-on-hero mt-1 text-[13px] text-[var(--t-text-2)]">
          Qualifying times for every level — by stroke, distance and pool
        </div>

        {!ready && <div className="mt-6 text-[13px] text-[var(--t-text-2)]">Loading…</div>}
        {ready && !loaded && (
          <div className="mt-6 text-[13px] text-[var(--t-text-2)]">
            Couldn&apos;t load normatives. Please try again later.
          </div>
        )}
        {loaded && <NormativesTable initial={parseNormativesQuery()} dark={mode === 'dark'} />}
      </main>
    </div>
  );
}

export default NormativesProject;
