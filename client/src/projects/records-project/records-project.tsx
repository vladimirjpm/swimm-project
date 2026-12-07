import React, { useCallback, useEffect, useMemo, useRef, useState } from 'react';
import '../../index.css';
import '../components/deep/deep-theme.css';
import './records-page.css';
import { useTheme } from '../../hooks/useTheme';
import { useMode } from '../../hooks/useMode';
import AppTopbar from '../components/app-topbar/app-topbar';
import { parseRecordsCompareQuery, parseRecordsQuery, type RecordsTab } from '../../utils/routes';
import { useRecordsRanking } from '../../hooks/useRecordsRanking';
import { useRegionRecords } from '../../hooks/useRegionRecords';
import { useRecordCountries } from '../../hooks/useRecordsCompare';
import UI_FlagEmoji from '../components/mix/flag-icon/flag-icon';
import DeepTabs, { type DeepTabItem } from '../components/deep/tabs';
import RkDisciplinePicker from './components/rk-discipline-picker';
import RcCountryPicker from './components/rc-country-picker';
import UI_H2HPickerModal from '../components/mix/h2h/h2h-picker-modal';
import RkWorldCard from './components/rk-world-card';
import RkTable from './components/rk-table';
import RkWorldList from './components/rk-world-list';
import RkMastersTable, { mastersBands } from './components/rk-masters-table';
import RkJuniorTable from './components/rk-junior-table';
import RkFilterBar from './components/rk-filter-bar';
import UI_RecordsChecked from '../components/mix/records-checked/records-checked';
import RcComparePanel, { compareSources, type CompareFilters } from './components/rc-compare-panel';
import {
  HOME_REGION, RK_DEFAULT, disciplineLabel, genderLabel, isRelay, strokeByKey,
  strongestCountries, type RkFilters,
} from './rk-disciplines';

/**
 * Страница `/records` — три таба в шаблоне «папки» `DeepTabs` (18.09.2026):
 * - **Countries** — рейтинг национальных рекордов по одной дисциплине (этап 11.2.2,
 *   docs/plans/records-all-countries-plan.md §5), описан ниже;
 * - **World records** — все мировые рекорды бассейна и пола (`RkWorldList`);
 * - **Masters** — мастерсы Израиля против мирового рекорда своей полосы (`RkMastersTable`);
 * - **World Junior** — возрастные рекорды Израиля против World Junior Record (`RkJuniorTable`,
 *   21.09.2026): WJR один на полосу (ж 14–17, м 15–18), строки — возрасты внутри неё;
 * - **H2H** — сравнение двух стран по всем дисциплинам (`RcComparePanel`, 18.11.2026; до того
 *   отдельная страница `/records/compare`, её адрес теперь переадресует сюда).
 * Дисциплина и пикер общие для первых четырёх табов; у H2H свой разрез (бассейн и пол, где
 * пусто — «все») и пара стран. Таб живёт в адресе (`?tab=`).
 *
 * Показывает одну дисциплину: кто из стран быстрее и насколько отстаёт от мирового.
 * Данные — `GET /api/records/ranking` (11.2.1): места, мировой рекорд отдельным полем,
 * отставание в мс и процентах.
 *
 * Палитра deep — та же семья, что `/season-best` и страница спортсмена, откуда сюда ведут
 * ссылки. Дисциплина живёт в query и читается через `parseRecordsQuery`: у рейтинга нет
 * идентичности в пути, адресом его делает именно дисциплина (правило routes.ts).
 *
 * ⚠ Страница ходит в API НАПРЯМУЮ, минуя легаси-дерево `records-helper.ts` (11.2.3): у того
 * ключ `ISR→NR` рассчитан на одну страну, и рейтинг стран в него не ложится. Попапы
 * нормативов и возрастные карточки продолжают жить на нём — их мы не трогаем.
 */

/**
 * Какие источники питают таб — для подписи «checked …» под заголовком (records-freshness-plan
 * U6): у каждого таба своя свежесть. NR — это WA плюс федерация (у Израиля два хозяина,
 * И-13); рекорды остальных стран приходят прогоном по странам, который журнала проверок пока
 * не пишет, — их дата не показывается.
 */
const TAB_SOURCES: Record<RecordsTab, string[]> = {
  countries: ['worldrecords', 'worldrecords-countries', 'isrorg-age'],
  world: ['worldrecords'],
  masters: ['wa-masters', 'isrorg-masters'],
  junior: ['wa-junior', 'isrorg-age'],
  // Зависят от выбранной пары — считаются на месте (`compareSources`).
  h2h: [],
};

/**
 * Источники подписи «checked …» для таба.
 *
 * ⚠ У таба World они зависят от РЕГИОНА: мировые рекорды сверяет обычная проверка
 * (`worldrecords`), а национальные рекорды страны приезжают прогоном по странам
 * (`worldrecords-countries`) — это разные даты, и подписывать вторые первой значит врать о
 * свежести (замечание Влада 23.09.2026). У Израиля сверх того федеральный источник: его
 * open пишут ДВОЕ (И-13). Мировой эталон в колонке «vs WR» остаётся в списке всегда — он
 * тоже на экране.
 */
function tabSources(tab: RecordsTab, region: string | null): string[] {
  if (tab !== 'world' || region == null) return TAB_SOURCES[tab];
  return region === HOME_REGION
    ? ['worldrecords', 'isrorg-age']
    : ['worldrecords', 'worldrecords-countries'];
}

function RecordsProject() {
  useTheme();
  const { mode } = useMode();
  const themeClass = mode === 'dark' ? 'theme-deep' : 'theme-deep-light';

  const query = useMemo(() => parseRecordsQuery(), []);

  // Таб — тот же шаблон «папки», что у страниц клуба, спортсмена и группы (DeepTabs). Живёт
  // в адресе рядом с дисциплиной: ссылка на «мастерсы 50 вольным» обязана открывать именно их.
  const [tab, setTab] = useState<RecordsTab>(query.tab);

  // Регион таба WR (9.9): null — мировые рекорды, alpha-3 — национальные рекорды страны против
  // мировых. Только open: возрастные и мастерские рекорды есть лишь у Израиля, и у них свои табы.
  const [region, setRegion] = useState<string | null>(query.region);
  /** Регион выбирается в ОКНЕ — тем же, что выбор стороны на `/records/compare` (23.09.2026). */
  const [regionOpen, setRegionOpen] = useState(false);
  const [regionQuery, setRegionQuery] = useState('');
  const regionSearchRef = useRef<HTMLInputElement>(null);

  // Дефолт подставляем ЗДЕСЬ, а не в parseRecordsQuery: разбор адреса обязан отличать
  // «пользователь выбрал 50 вольным» от «мы показали 50 вольным, потому что надо же
  // что-то показать». Иначе первая же смена дефолта перепишет смысл чужих ссылок.
  const [rawFilters, setFilters] = useState<RkFilters>(() => ({
    stroke: query.stroke ?? RK_DEFAULT.stroke,
    distance: query.distance ?? RK_DEFAULT.distance,
    gender: query.gender ?? RK_DEFAULT.gender,
    poolType: query.poolType ?? RK_DEFAULT.poolType,
    highlight: query.highlight,
    ageGroup: query.ageGroup,
  }));

  // Пара стран и разрез таба H2H. Отдельно от `filters`: у сравнения пустой пол и бассейн
  // значат «все», а у рейтинга дисциплина выбрана всегда. Разрез из адреса берём, только
  // если адрес и открыт на H2H: иначе `pool`/`gender` там — ось рейтинга, а не сравнения.
  // Левая сторона по умолчанию домашняя, правая пустая: «с кем сравнить» — это и есть
  // вопрос экрана, и подставлять за человека вторую страну значит отвечать за него.
  const [compare, setCompare] = useState<CompareFilters>(() => {
    const c = parseRecordsCompareQuery();
    const own = query.tab === 'h2h';
    return {
      a: c.a ?? HOME_REGION,
      b: c.b,
      poolType: own ? c.poolType : null,
      gender: own ? c.gender : null,
    };
  });
  const h2hSources = useMemo(
    () => compareSources({ a: compare.a, b: compare.b }),
    [compare.a, compare.b],
  );

  // Пол «mixed» бывает только у эстафеты (Э5, records-relays-plan). Правило — ВЫВОДОМ, а не
  // эффектом после отрисовки: иначе успевает уйти запрос ?gender=mixed&distance=100m (400).
  // Выбор пользователя в состоянии не теряется: вернулся на эстафету — снова mixed. Таб World
  // дистанцию не выбирает и показывает все дисциплины пола — там mixed законен всегда.
  const personalOnly = tab === 'masters';
  const filters = useMemo<RkFilters>(
    () => (rawFilters.gender === 'mixed' && tab !== 'world'
      && (!isRelay(rawFilters.distance) || personalOnly)
      ? { ...rawFilters, gender: 'male' }
      : rawFilters),
    [rawFilters, tab, personalOnly],
  );

  // Адрес — единственный носитель состояния: перезагрузка и «поделиться ссылкой» обязаны
  // давать тот же экран.
  useEffect(() => {
    const url = new URL(window.location.href);
    const set = (key: string, value: string | null) => {
      if (!value) url.searchParams.delete(key);
      else url.searchParams.set(key, value);
    };
    set('tab', tab === 'countries' ? null : tab);
    // У H2H в адресе только пара и разрез: дисциплина рейтинга к сравнению отношения не
    // имеет, а `pool`/`gender` у них общие ключи с разным смыслом. Состояние рейтинга при
    // этом не теряется — вернулся на его таб, и оно снова в адресе.
    const h2h = tab === 'h2h';
    set('stroke', h2h ? null : filters.stroke);
    set('distance', h2h ? null : filters.distance);
    set('gender', h2h ? compare.gender : filters.gender);
    set('pool', h2h ? compare.poolType : filters.poolType);
    set('country', h2h ? null : filters.highlight);
    set('age', tab === 'masters' ? filters.ageGroup : null);
    set('region', tab === 'world' ? region : null);
    set('a', h2h ? compare.a : null);
    set('b', h2h ? compare.b : null);
    window.history.replaceState(null, '', url.toString());
  }, [filters, tab, region, compare]);

  // У мастерсов эстафет нет ни в одной оси (решение 3 docs/plans/records-relays-plan.md);
  // юниорские эстафеты есть с Э1/Э3 того же плана. Пришли на таб Masters с «4×100m» — берём
  // первую личную дистанцию стиля: пустая таблица без объяснения читается как «данных нет».
  useEffect(() => {
    if (!personalOnly || !isRelay(filters.distance)) return;
    const first = strokeByKey(filters.stroke)?.distances[0] ?? RK_DEFAULT.distance;
    setFilters((f) => ({ ...f, distance: first }));
  }, [personalOnly, filters.distance, filters.stroke]);

  const ranking = useRecordsRanking({
    stroke: filters.stroke,
    distance: filters.distance,
    gender: filters.gender,
    poolType: filters.poolType,
  });

  const patch = useCallback(
    (next: Partial<RkFilters>) => setFilters((f) => ({ ...f, ...next })),
    [],
  );

  // Справочники табов грузятся, только когда таб открыт: смотрят обычно один из трёх.
  const worldOpen = useRegionRecords('WORLD', 'open', tab === 'world');
  const nationalOpen = useRegionRecords(region ?? 'WORLD', 'open', tab === 'world' && region != null);
  // Список стран — только когда таб WR открыт: выбор страны живёт там.
  const countries = useRecordCountries(tab === 'world');

  /** Пять сильнейших — кнопками в окне выбора региона (сортировка общая, см. хелпер). */
  const strongest = useMemo(() => strongestCountries(countries), [countries]);

  const israelMasters = useRegionRecords(HOME_REGION, 'masters', tab === 'masters');
  const worldMasters = useRegionRecords('WORLD', 'masters', tab === 'masters');
  const israelAge = useRegionRecords(HOME_REGION, 'age', tab === 'junior');
  const worldJunior = useRegionRecords('WORLD', 'junior', tab === 'junior');

  const data = ranking.data;
  const title = disciplineLabel(filters);
  const home = data?.rows.find((r) => r.region_code === HOME_REGION) ?? null;

  const worldList = region ? nationalOpen : worldOpen;
  const worldCount = worldList.data
    ?.filter((r) => r.pool_type === filters.poolType && r.gender === filters.gender).length;

  // Подписи — живые данные, как требует хендофф табов: где числа ещё нет, стоит слово.
  const tabs: DeepTabItem<RecordsTab>[] = [
    {
      id: 'countries', icon: '🌍', label: 'National Records', shortLabel: 'NR',
      sub: data ? `${data.total} countries · one event` : 'ranking by event',
    },
    {
      id: 'world', icon: '🏆', label: 'World records', shortLabel: 'WR',
      sub: worldCount != null ? `${worldCount} records${region ? ` · ${region}` : ''}` : 'every event',
    },
    // Юниоры стоят ПЕРЕД мастерсами (просьба Влада 23.09.2026): порядок табов читается
    // как возрастная лестница — страна, мир, юниоры, мастерсы.
    {
      // Короткие подписи на телефоне — с пятым табом (H2H) полные имена там обрезались.
      id: 'junior', icon: '🌱', label: 'World Junior', shortLabel: 'Junior',
      sub: 'Israel ages vs world junior',
    },
    {
      id: 'masters', icon: '⏱', label: 'Masters WR', shortLabel: 'Masters',
      sub: 'Israel vs world · by age band',
    },
    // Сравнение двух стран — последним: это не ещё одна ступень лестницы, а другой вопрос
    // («кто сильнее из двух»). Был отдельной страницей, табом стал 18.11.2026.
    {
      id: 'h2h', icon: '🆚', label: 'H2H',
      sub: compare.a && compare.b ? `${compare.a} vs ${compare.b}` : 'two countries · every event',
    },
  ];

  // Возрастные группы для фильтра — из тех же данных, что таблица: у каждой дисциплины своя
  // лестница, и кнопка группы, которой в ней нет, была бы пустым экраном.
  const ageGroups = useMemo(
    () => (tab === 'masters' ? mastersBands(israelMasters.data, worldMasters.data, filters) : []),
    [tab, israelMasters.data, worldMasters.data, filters],
  );

  const mastersLoading = israelMasters.loading || worldMasters.loading;
  const mastersError = israelMasters.error ?? worldMasters.error;
  const juniorLoading = israelAge.loading || worldJunior.loading;
  const juniorError = israelAge.error ?? worldJunior.error;
  // Полоса WJR выбранной дисциплины — из данных (ключ строки «14-17»), не константой по полу.
  const juniorBand = worldJunior.data?.find((r) =>
    r.style === filters.stroke && r.distance === filters.distance
    && r.gender === filters.gender && r.pool_type === filters.poolType)?.age_key ?? null;

  return (
    <div className={themeClass} style={{ background: 'var(--deep-page-bg)', minHeight: '100vh' }}>
      <AppTopbar active="records" />

      <main className="rk-page">
        <div className="rk-topline">
          <div>
            <h1 className="rk-head__title">Records</h1>
            {/* Ссылки «compare two countries» здесь больше нет: вход в сравнение — таб H2H. */}
            <div className="rk-head__sub">
              {tab === 'h2h'
                ? 'two countries across every event'
                : tab === 'world'
                  ? `${region ? `${region} national records · ` : ''}${filters.poolType} pool · ${genderLabel(filters.gender)}`
                  : title}
              {tab !== 'world' && tab !== 'h2h' && isRelay(filters.distance) && <span className="rk-head__tag">relay</span>}
            </div>
            <UI_RecordsChecked
              sources={tab === 'h2h' ? h2hSources : tabSources(tab, region)}
              className="rk-head__checked"
            />
          </div>
        </div>

        {/* «Папка» (шаблон DeepTabs): плитки и панель — один корпус, между ними ничего
            вставлять нельзя, иначе разорвётся стык активной плитки с панелью. */}
        <div className="deep-folder mb-4">
          <DeepTabs ariaLabel="Records sections" active={tab} onSelect={setTab} tabs={tabs} />

          <div className="deep-tabs-panel rk-panel">
            {tab === 'h2h' && <RcComparePanel filters={compare} onChange={setCompare} />}

            {/* У H2H дисциплины нет — он сравнивает все сразу, разрез у него свой. */}
            {tab !== 'h2h' && (
            <RkDisciplinePicker
              filters={filters}
              onChange={patch}
              showEvent={tab !== 'world'}
              allowRelays={!personalOnly}
              ageGroups={tab === 'masters' ? ageGroups : undefined}
              // Регион — такой же ряд карточки фильтров, как пол и бассейн: он отвечает на
              // вопрос «чьи рекорды», и стоять отдельным селектом под карточкой ему незачем
              // (просьба Влада 23.09.2026). Сам выбор — в окне: стран больше двух сотен, и
              // системный `<select>` на такой список неудобен ни на десктопе, ни на телефоне.
              regionRow={tab === 'world' ? (
                <div className="rk-picker__row">
                  <span className="rk-picker__label">Region</span>
                  <div className="rk-chips">
                    <button
                      type="button"
                      className="rk-chip rk-chip--on rk-chip--region"
                      onClick={() => setRegionOpen(true)}
                    >
                      {region
                        ? <UI_FlagEmoji countryCode={region} size="20x15" className="src-records-project" />
                        : <span aria-hidden="true">🌍</span>}
                      <span>{region ?? 'World'}</span>
                      <span className="rk-chip__caret" aria-hidden="true">▾</span>
                    </button>
                  </div>
                </div>
              ) : undefined}
            />
            )}

            {tab === 'world' && (
              <UI_H2HPickerModal
                open={regionOpen}
                title="Choose a region"
                onClose={() => setRegionOpen(false)}
              >
                <RcCountryPicker
                  countries={countries}
                  // Занятых сторон тут нет: регион один, и текущий из списка не убираем —
                  // иначе непонятно, что именно сейчас выбрано.
                  taken={[]}
                  query={regionQuery}
                  onQuery={setRegionQuery}
                  onPick={(code) => { setRegion(code); setRegionOpen(false); setRegionQuery(''); }}
                  quick={strongest}
                  quickLabel="Most world records"
                  placeholder="Search a country code (USA, GER, ISR…)"
                  world={{ active: region == null, onPick: () => { setRegion(null); setRegionOpen(false); } }}
                  inputRef={regionSearchRef}
                />
              </UI_H2HPickerModal>
            )}

            {tab === 'world' && (
              <>
                {worldList.loading && <div className="rk-state">Loading…</div>}
                {worldList.error && (
                  <div className="rk-state rk-state--error">
                    Could not load {region ? `${region} national` : 'world'} records ({worldList.error}).
                  </div>
                )}
                {worldList.data && (!region || worldOpen.data) && (
                  <RkWorldList
                    records={worldList.data}
                    filters={filters}
                    world={region ? worldOpen.data : null}
                  />
                )}
              </>
            )}

            {tab === 'masters' && (
              <>
                {mastersLoading && <div className="rk-state">Loading…</div>}
                {mastersError && (
                  <div className="rk-state rk-state--error">Could not load masters records ({mastersError}).</div>
                )}
                {/* Полоса выбранного — над карточками: у карточки рекорда своей шапки нет,
                    и «какой это заплыв» отвечает она (решение Влада 20.09.2026). Чипы
                    пикера остаются на месте — ими и выбирают. */}
                {!mastersLoading && !mastersError && israelMasters.data && worldMasters.data && (
                  <>
                    <RkFilterBar filters={filters} className="rk-fb" />
                    <RkMastersTable israel={israelMasters.data} world={worldMasters.data} filters={filters} />
                  </>
                )}
              </>
            )}

            {tab === 'junior' && (
              <>
                {juniorLoading && <div className="rk-state">Loading…</div>}
                {juniorError && (
                  <div className="rk-state rk-state--error">Could not load junior records ({juniorError}).</div>
                )}
                {!juniorLoading && !juniorError && israelAge.data && worldJunior.data && (
                  <>
                    {/* Возраст здесь не фильтр, а полоса самого WJR — чип показывает её. */}
                    <RkFilterBar
                      filters={{ ...filters, ageGroup: null }}
                      ageBand={juniorBand}
                      className="rk-fb"
                    />
                    <RkJuniorTable israel={israelAge.data} world={worldJunior.data} filters={filters} />
                  </>
                )}
              </>
            )}

            {tab === 'countries' && (
              <>
              <RkWorldCard world={data?.world} filters={filters} />

              {/* Место Израиля — отдельной строкой над таблицей: в списке из двух сотен стран
                  домашнюю подсветку ещё надо доскроллить, а вопрос «а мы где?» первый. */}
              {home && (
                <div className="rk-home-note">
                  <span className="rk-home-note__label">Israel</span>
                  <span className="rk-home-note__rank">#{home.rank}</span>
                  <span className="rk-home-note__of">of {data!.total}</span>
                </div>
              )}

              {ranking.loading && <div className="rk-state">Loading…</div>}

              {ranking.error && (
                <div className="rk-state rk-state--error">
                  Could not load the ranking ({ranking.error}).
                </div>
              )}

              {!ranking.loading && !ranking.error && data && data.rows.length === 0 && (
                <div className="rk-state">
                  No national records for {title} yet.
                </div>
              )}

              {!ranking.loading && data && data.rows.length > 0 && (
                <>
                  <div className="rk-count">
                    {data.total} {data.total === 1 ? 'country' : 'countries'}
                    {/* Строку с неразобранным временем не ранжируем — но и не прячем: «страны нет
                        в рейтинге» и «её время не разобралось» разные вещи (см. 11.2.1). */}
                    {data.unparsed_skipped > 0 && (
                      <span className="rk-count__skipped">
                        · {data.unparsed_skipped} skipped (time not parsed)
                      </span>
                    )}
                  </div>
                  <RkTable rows={data.rows} distance={data.distance} highlight={filters.highlight} world={data.world} />
                </>
              )}
              </>
            )}
          </div>
        </div>
      </main>
    </div>
  );
}

export default RecordsProject;
