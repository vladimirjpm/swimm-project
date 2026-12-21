import React, { useEffect, useMemo, useState } from 'react';
import '../../index.css';
import '../components/deep/deep-theme.css';
import './swimmer-page.css';
import { useTheme } from '../../hooks/useTheme';
import DeepSeasonCarousel from '../components/deep/season-carousel';
import DeepEntityPage from '../components/deep/entity-page';
import DeepDigestCard from '../components/deep/digest-card';
import SwimRow from '../components/swim-row/swim-row';
import UI_DateIcon from '../components/mix/date-icon/date-icon';
import type {
  EntityPageStatus, EntityTabNav, EntityTabSpec,
} from '../components/deep/entity-page-types';
import { parseRoute, H2H_PARAM } from '../../utils/routes';
import Helper from '../../utils/helpers/data-helper';
import { seasonLabel } from '../../utils/helpers/season-helper';
import HelperResults from '../../utils/helpers/helper-results';
import HelperSwimmer from '../../utils/helpers/helper-swimmer';
import UI_CompetitionName from '../components/mix/competition-name/competition-name';
import { useSwimmerProfile } from './use-swimmer-profile';
import {
  useSwimmerBestTimes, useSwimmerCompare, useSwimmerPersonalBests, useSwimmerProgress,
  useSwimmerSearch, useSwimmerSeasonBestTitles, useSwimmerSeasonRanks, useSwimmerSummary,
  useSwimmerUnderReview,
  type SwimmerBestTime,
} from './use-swimmer-page';
import SwimmerHero, { type HeroKpiKind } from './components/swimmer-hero';
import MedalsPopup from './components/kpi-popups/medals-popup';
import ActivityPopup from './components/kpi-popups/activity-popup';
import LevelPopup from './components/kpi-popups/level-popup';
import SwimmerMediaPanel from './components/swimmer-media-panel';
import Popup from '../components/popup/popup';
import { useAppSelector } from '../../store/store';
import SwimmerUpcomingStarts from './components/swimmer-upcoming-starts';
import { holdsSeasonBest, PanelEmpty } from './components/swimmer-panels';
import { SeasonPanel } from './components/panels/season-panel';
import {
  ResultsFilters, ResultsPanel, UnderReviewPanel, type ResultsView,
} from './components/panels/results-panel';
import { SeasonBestPanel } from './components/panels/season-best-panel';
import { PersonalBestsPanel } from './components/panels/personal-bests-panel';
import { ProgressPanel } from './components/panels/progress-panel';
import { H2HPanel } from './components/panels/h2h-panel';

/**
 * Страница спортсмена `/swimmers/{id}` — вариант 2a «Card DNA»
 * (`!design_handoff/design_handoff_athlete_page/`, план docs/plans/athlete-page-plan.md).
 *
 * Устройство: Hero с KPI → ОДНА карусель сезонов на всю страницу → ЧЕТЫРЕ плитки-таба
 * (Season · Results · Media · H2H) → панель. Сезон выбирается один раз, все табы читают его.
 *
 * Таба History здесь больше нет (2026-09-01): он показывал ТОТ ЖЕ список стартов, что Season
 * в режиме ∞, отличаясь одной группировкой по сезонам, — она переехала внутрь Season, а
 * плитку занял H2H (head-to-head).
 *
 * Внутри Results — полоса фильтров вместо отдельных табов: Best time · Season best ·
 * Records · Progress. Раньше «Records & PB» и «Progress» были плитками верхнего уровня;
 * шесть плиток не помещались в мобайл, а по смыслу все четыре вида отвечают на один вопрос
 * «как я плыву» и отличаются только точкой отсчёта. Тумблер бассейна остаётся ЛОКАЛЬНЫМ
 * фильтром вида Records (25m и 50m несравнимы — исключение §7 хендоффа).
 *
 * Сезон, таб и фильтр живут в query (`?season=`, `?tab=`, `?view=`), а не в пути: правило
 * routes.ts — в путь только идентичность ресурса. Поэтому всё это переживает перезагрузку.
 */

type SwimmerTab = 'overview' | 'season' | 'results' | 'media' | 'h2h';
const TABS: SwimmerTab[] = ['overview', 'season', 'results', 'media', 'h2h'];
const isTab = (v: string | null | undefined): v is SwimmerTab =>
  v != null && (TABS as string[]).includes(v);

const VIEWS: ResultsView[] = ['best', 'season-best', 'records', 'progress', 'under-review'];
const isView = (v: string | null | undefined): v is ResultsView =>
  v != null && (VIEWS as string[]).includes(v);

/**
 * Старые диплинки на снятые табы (`?tab=pb`, `?tab=progress`) приземляются на Results с
 * нужным фильтром: ссылки на них уже разошлись, и молча открывать «Best time» вместо
 * запрошенного вида значит тихо соврать.
 */
const LEGACY_TAB_VIEW: Record<string, ResultsView> = { pb: 'records', progress: 'progress' };

/**
 * Снятые табы, у которых есть НАСЛЕДНИК: `?tab=history` открывает Season за всю карьеру —
 * ровно то, что History и показывал. Ссылки на него разошлись, и молча открывать Results
 * (умолчание) значило бы тихо потерять запрошенный экран.
 */
const LEGACY_TAB_ALIAS: Record<string, SwimmerTab> = {
  history: 'season',
  rivals: 'h2h',
  // `pb` и `progress` — виды ВНУТРИ Results (`LEGACY_TAB_VIEW` подставит нужный `view`).
  // Раньше они попадали на Results умолчанием; с появлением дайджеста умолчание стало
  // `overview`, и без явного алиаса старая ссылка открывала бы не тот экран.
  pb: 'results',
  progress: 'results',
};

/**
 * `?h2h_b=` — с кем сравнивать в табе H2H. Имя общее со страницей `/h2h` (`H2H_PARAM`):
 * таб — её частный случай, где левая сторона это хозяин профиля, поэтому в адресе только
 * правая. Прежнее `?rival=` принимаем на чтение — ссылки уже разосланы.
 *
 * Мусор и «сам с собой» → соперника нет.
 */
function rivalFromQuery(selfId: number | null): number | null {
  const params = new URLSearchParams(window.location.search);
  const raw = params.get(H2H_PARAM.b) ?? params.get('rival');
  const n = raw != null ? Number(raw) : NaN;
  return Number.isFinite(n) && n > 0 && n !== selfId ? n : null;
}

/**
 * Лучший засчитанный заплыв (по очкам; очков нет ни у одного — по самому высокому разряду)
 * → разряд. Помеченные (`quality`) и без времени не в счёт.
 *
 * ⚠ Мастерс считается по СВОЕЙ таблице с возрастными полосами. Без флага время 45-летней
 * женщины (00:31.47 на 50 на спине) меряется юношеской шкалой и даёт «первый взрослый»
 * вместо МСМК — ровно этот баг ловили на пловце 7424.
 */
function bestLevel(data: SwimmerBestTime[] | null | undefined, gender: 'male' | 'female') {
  const rows = (data ?? []).filter((r) => !r.quality && r.time);
  if (rows.length === 0) return null;
  const levelOf = (r: SwimmerBestTime) => Helper.getCourseLevelInfo({
    gender,
    poolType: r.poolType,
    styleName: r.stroke ?? '',
    distance: `${r.distance}m`,
    time: Helper.parseTimeToSeconds(r.time!),
    isMaster: r.isMasters,
    // Возраст хелпер сам разложит в полосу мастерса («45» → «45-49»).
    ageGroup: r.ageInSeason != null ? String(r.ageInSeason) : null,
  });
  let top: SwimmerBestTime;
  let info: ReturnType<typeof levelOf>;
  if (rows.some((r) => (r.points ?? 0) > 0)) {
    top = rows.reduce((x, y) => ((y.points ?? 0) > (x.points ?? 0) ? y : x));
    info = levelOf(top);
  } else {
    // Очков нет ни у одного заплыва (протокол без очков World Aquatics, напр. российские
    // старты): «максимум по очкам» достался бы первой строке списка. Берём самый высокий
    // разряд, при равных — ближе к следующему (решение Влада 21.12.2026, пловец 66193).
    const rank = (i: ReturnType<typeof levelOf>) =>
      [HelperSwimmer.levelPriority[i?.currentLevel ?? '-'] ?? 0, i?.progressToNextLevel ?? 0];
    const best = rows.map((r) => ({ r, i: levelOf(r) })).reduce((x, y) => {
      const [lx, px] = rank(x.i);
      const [ly, py] = rank(y.i);
      return ly > lx || (ly === lx && py > px) ? y : x;
    });
    top = best.r;
    info = best.i;
  }
  // Заплыв, по которому считан разряд, — попапу норматива нужна его дисциплина.
  return info && { ...info, swim: { stroke: top.stroke ?? '', distance: String(top.distance), poolType: top.poolType ?? undefined, resultId: top.resultId, date: top.date } };
}

/** `?season=` в состояние: «all» и мусор → null (карьера), число → сезон. */
function seasonFromQuery(): number | null | undefined {
  const raw = new URLSearchParams(window.location.search).get('season');
  if (raw == null) return undefined;          // не задан — берём витринный с сервера
  if (raw === 'all') return null;
  const n = Number(raw);
  return Number.isFinite(n) && n > 0 ? n : undefined;
}

function SwimmerProject() {
  useTheme();

  const swimmerId = useMemo<number | null>(() => {
    const fromPath = parseRoute().swimmerId;
    if (fromPath != null) return fromPath;
    const raw = new URLSearchParams(window.location.search).get('swimmer'); // легаси-фоллбек
    const n = raw != null ? Number(raw) : NaN;
    return Number.isFinite(n) && n > 0 ? n : null;
  }, []);

  const profileState = useSwimmerProfile(swimmerId);
  const profile = profileState.status === 'ok' ? profileState.profile : null;

  const [tab, setTab] = useState<SwimmerTab>(() => {
    const t = new URLSearchParams(window.location.search).get('tab');
    if (isTab(t)) return t;
    // Снятый таб с наследником (`?tab=history` → Season за карьеру); `?tab=pb` и
    // `?tab=progress` приземляются на Results — вид подхватит `view` ниже.
    return (t != null && LEGACY_TAB_ALIAS[t]) || 'overview';
  });

  const [view, setView] = useState<ResultsView>(() => {
    const params = new URLSearchParams(window.location.search);
    const v = params.get('view');
    if (isView(v)) return v;
    const legacy = params.get('tab');
    return legacy != null && LEGACY_TAB_VIEW[legacy] ? LEGACY_TAB_VIEW[legacy] : 'best';
  });

  // undefined — сезон ещё не выбран (ждём витринный из профиля), null — режим All.
  const [season, setSeason] = useState<number | null | undefined>(() => {
    const fromQuery = seasonFromQuery();
    if (fromQuery !== undefined) return fromQuery;
    // Старая ссылка на History — это «за всю карьеру»: без этого она открывала бы список
    // одного сезона под тем же адресом.
    const legacy = new URLSearchParams(window.location.search).get('tab');
    return legacy != null && LEGACY_TAB_ALIAS[legacy] ? null : undefined;
  });

  // Соперник таба H2H живёт в адресе (`?h2h_b=`) по той же причине, что сезон и таб:
  // сравнение — это то, чем делятся ссылкой.
  const [rivalId, setRivalId] = useState<number | null>(() => rivalFromQuery(swimmerId));
  const [rivalQuery, setRivalQuery] = useState('');

  // Умолчание — ВИТРИННЫЙ сезон: до зимних чемпионатов это прошлый сезон, а не свежий
  // (docs/season-boundary-rule.md). Сервер помечает его isDisplayDefault.
  // Сезонов нет вовсе (пловец без заплывов в базе — держатель рекордов, #62873) — ждать
  // витринного нечего: режим «за карьеру» (null). Иначе сезон навсегда оставался «не выбран»,
  // все табы гейтятся seasonReady и висели на «Loading…».
  useEffect(() => {
    if (season !== undefined || !profile) return;
    const seasons = profile.seasons ?? [];
    const preferred = seasons.find((s) => s.isDisplayDefault) ?? seasons[0];
    setSeason(preferred?.season ?? null);
  }, [profile, season]);

  const writeQuery = (
    next: { season?: number | null; view?: ResultsView; rival?: number | null },
  ) => {
    const url = new URL(window.location.href);
    if (next.rival !== undefined) {
      // Легаси-имя вычищаем всегда: иначе адрес нёс бы обоих и читался бы по старому.
      url.searchParams.delete('rival');
      if (next.rival == null) url.searchParams.delete(H2H_PARAM.b);
      else url.searchParams.set(H2H_PARAM.b, String(next.rival));
    }
    if (next.view !== undefined) {
      // Умолчания в адресе не держим: `?view=best` это тот же адрес, что без него.
      if (next.view === 'best') url.searchParams.delete('view');
      else url.searchParams.set('view', next.view);
    }
    if (next.season !== undefined) {
      url.searchParams.set('season', next.season == null ? 'all' : String(next.season));
    }
    window.history.replaceState(null, '', url.toString());
  };

  // Адрес пишет каркас (управляемый режим): здесь только своё состояние — по нему страница
  // гейтит запросы табов (`onH2H`, `onResults`).
  const handleTab = (next: SwimmerTab) => setTab(next);
  const handleView = (next: ResultsView) => { setView(next); writeQuery({ view: next }); };
  const handleSeason = (next: number | null) => { setSeason(next); writeQuery({ season: next }); };

  const handleRival = (next: number | null) => {
    setRivalId(next);
    // Строку поиска чистим вместе с выбором: она уже сделала своё дело, а оставленный
    // запрос снова раскрывал бы выдачу поверх таблицы на следующем кадре.
    setRivalQuery('');
    writeQuery({ rival: next });
  };

  // Сезон ещё не определён — запросы не шлём: иначе первый кадр уехал бы за карьеру,
  // а вторым пришёл бы сезон, и панель дважды перерисовалась бы другими цифрами.
  const seasonReady = season !== undefined;
  const activeSeason = seasonReady ? season : null;

  const summary = useSwimmerSummary(swimmerId, activeSeason, seasonReady);
  // За карьеру — для золотой строки плиток шапки (нужна, только когда выбран сезон).
  const careerSummary = useSwimmerSummary(swimmerId, null, seasonReady && activeSeason != null);

  // Сравнение и поиск живут в табе H2H: пока его не открыли, запросов нет.
  const onH2H = tab === 'h2h';
  const compare = useSwimmerCompare(swimmerId, rivalId, activeSeason, seasonReady && onH2H);
  // ⚠ Поиск работает и когда соперник УЖЕ выбран: клик по его карточке открывает окно
  // выбора, ничего не сбрасывая (23.09.2026). Прежнее условие `rivalId == null` осталось
  // от крестика, который сперва освобождал сторону, — с ним окно молчало «type at least
  // two letters» на любой запрос.
  const rivalHits = useSwimmerSearch(onH2H ? rivalQuery : '');
  const bestTimes = useSwimmerBestTimes(swimmerId, activeSeason, seasonReady);

  const onResults = tab === 'results';

  const [poolType, setPoolType] = useState('25m');
  const personalBests = useSwimmerPersonalBests(swimmerId, poolType, onResults && view === 'records');
  const underReview = useSwimmerUnderReview(swimmerId, onResults && view === 'under-review');

  /**
   * Сезон, за который считаются МЕСТА (и бейдж SB). Обычно это выбранный сезон, но:
   *  • в режиме ∞ (All) мест не бывает — сравнение живёт внутри одного сезона; показываем места
   *    за витринный сезон и честно подписываем, за какой (решение Влада 2026-08-25);
   *  • карусель на НОВОМ сезоне, а витрина ещё на прошлом (до зимнего чемпионата) — места тоже
   *    за витринный, с заголовком «Season 2025/26»: первый старт нового сезона за лучший в
   *    группе не выдаём (решение Влада 26.10.2026). Карусель при этом стоит на новом сезоне —
   *    список стартов к рейтингу отношения не имеет.
   * Витринный сезон приземляется на сезоны, где пловец плавал (зеркало сервера,
   * `RanksDefaultSeasonAsync`): нет заплывов в витринном — ближайший старше, иначе свежий.
   */
  const showcaseSeason = profile?.showcaseSeason ?? null;
  const ranksSeason = useMemo(() => {
    const list = (profile?.seasons ?? []).map((x) => x.season);
    if (list.length === 0) return null;
    const ratingDefault = showcaseSeason == null
      ? list[0]
      : list.includes(showcaseSeason)
        ? showcaseSeason
        : list.find((s) => s < showcaseSeason) ?? list[0];
    if (activeSeason == null) return ratingDefault;
    if (showcaseSeason != null && activeSeason > showcaseSeason) return ratingDefault;
    return activeSeason;
  }, [profile, showcaseSeason, activeSeason]);
  const seasonBestFallback = activeSeason == null && ranksSeason != null;
  /** Карусель на новом сезоне, а места — за витринный: панель ставит заголовок «Season …». */
  const ranksHeldBack = activeSeason != null && ranksSeason != null && ranksSeason !== activeSeason;
  /**
   * SB первой плитки и её попапа не считаются (docs/swimmer-achievements-tile.md §2.2): места
   * за ДРУГОЙ сезон (`ranksHeldBack`) или сам сезон мест новее витринного — так бывает у
   * новичка, чьи старты все в новом сезоне: `ranksSeason` падает на `list[0]`. Правило одно с
   * `/season-best-titles` (`s <= showcase`). Панель Season best таба Results этим не правится.
   */
  const sbBlocked = ranksHeldBack
    || (showcaseSeason != null && ranksSeason != null && ranksSeason > showcaseSeason);

  // Места среди сверстников нужны ДВУМ видам: своей панели Season best и бейджу SB на
  // строках Best time. Один запрос на оба — иначе бейдж и таблица мест могли бы разойтись.
  // Грузим всегда, а не только на табе Results: из этих же мест считается плитка достижений
  // в шапке (docs/swimmer-achievements-tile.md), а она видна на любом табе.
  const seasonRanks = useSwimmerSeasonRanks(swimmerId, ranksSeason, seasonReady);
  // SB по всем сезонам — «SB за всё время» первой плитки (тело при ∞, золотая строка при
  // сезоне) и блок Season bests попапа при ∞. Адрес от сезона не зависит: грузится раз.
  const seasonBestTitles = useSwimmerSeasonBestTitles(swimmerId, seasonReady && ranksSeason != null);

  /**
   * Строки для панели Season best. В режиме ∞ строки таба — КАРЬЕРНЫЕ, а места сезонные:
   * поставить карьерное время рядом с сезонным местом значит показать место за один заплыв,
   * а время — за другой. Поэтому для этой панели строки того же сезона тянутся отдельно.
   */
  // Сезон мест отличается от сезона таба (∞ или новый сезон) — строки того же сезона, что и места.
  const ranksOwnRows = seasonBestFallback || ranksHeldBack;
  const fallbackBest = useSwimmerBestTimes(
    swimmerId, ranksSeason, seasonReady && onResults && view === 'season-best' && ranksOwnRows);
  const seasonBestRows = ranksOwnRows ? fallbackBest : bestTimes;

  /**
   * Дисциплины, где пловец первый в своей возрастной группе, — носители бейджа SB.
   * Предикат ОДИН на оба вида (`holdsSeasonBest`): иначе строка могла бы носить SB, а
   * таблица мест — не подсвечивать её.
   *
   * В режиме ∞ бейджей НЕТ: список Best time там карьерный, а место сезонное — SB на
   * карьерной строке утверждал бы то, чего никто не считал.
   */
  // Места за ДРУГОЙ сезон (новый сезон до зимнего чемпионата) — бейджей тоже нет: SB прошлого
  // сезона на строке нового утверждал бы, что этот заплыв быстрейший в группе.
  const sbKeys = useMemo(
    () => (activeSeason == null || ranksHeldBack
      ? new Set<string>()
      : new Set((seasonRanks.data?.rows ?? []).filter(holdsSeasonBest).map((r) => r.disciplineKey))),
    [seasonRanks.data, activeSeason, ranksHeldBack]);

  /**
   * Лучшие времена ЗА КАРЬЕРУ. Грузим всегда, а не только на виде Progress: из них же
   * считается разряд в шапке, а он про «лучшее, что я плыл когда-либо», и должен быть
   * готов на первом кадре. Список дистанций для Progress берётся отсюда же — у сезона их
   * может не быть вовсе, а история прогресса всё равно есть.
   */
  const allBest = useSwimmerBestTimes(swimmerId, null);
  const [discipline, setDiscipline] = useState<string | null>(null);
  useEffect(() => {
    if (discipline == null && allBest.data?.length) setDiscipline(allBest.data[0].disciplineKey);
  }, [allBest.data, discipline]);
  const progress = useSwimmerProgress(
    swimmerId, onResults && view === 'progress' ? discipline : null);

  const gender: 'male' | 'female' =
    (profile?.gender ?? '').toLowerCase().startsWith('f') ? 'female' : 'male';

  /**
   * Разряд для KPI-плитки СЛЕДУЕТ ЗА КАРУСЕЛЬЮ (решение Влада 04.12.2026, Р1; отменило правило
   * 25.08.2026 «разряд сезоном не отменяется»): по лучшему засчитанному заплыву выбранного
   * сезона из `bestTimes`, при ∞ — из `allBest`. Сезон без засчитанных заплывов — прочерк.
   * Карьерный разряд считается отдельно (`careerLevel`) — для золотой строки плитки.
   *
   * ⚠ Мастерс считается по СВОЕЙ таблице с возрастными полосами (см. `bestLevel`).
   * Разряд определяет клиент (`NormativeStandard`), и второй реализации на сервере быть
   * не должно — иначе плитка и дуга в строке разъедутся.
   */
  const isPopup = useAppSelector((state) => state.isPopup);

  const level = useMemo(
    () => bestLevel(activeSeason == null ? allBest.data : bestTimes.data, gender),
    [activeSeason, allBest.data, bestTimes.data, gender]);
  const careerLevel = useMemo(() => bestLevel(allBest.data, gender), [allBest.data, gender]);

  // Какая плитка нажата — её попап открыт (kpi-popups/).
  // Плитка шапки не показывает данные ПРЕДЫДУЩЕГО адреса: `useJson` держит старый ответ,
  // пока не пришёл новый (панелям это на руку, цифрам под новым чипом — нет).
  const waiting = (h: { stale?: boolean; loading: boolean; data: unknown }) =>
    !!h.stale || (h.loading && h.data == null);
  const kpiPending = {
    // При сезоне тело плитки считается из мест сезона; при ∞ — из SB всех сезонов.
    activity: waiting(summary) || (ranksSeason != null
      && (activeSeason == null ? waiting(seasonBestTitles) : waiting(seasonRanks))),
    medals: waiting(summary),
    level: waiting(activeSeason == null ? allBest : bestTimes),
  };

  const [openKpi, setOpenKpi] = useState<HeroKpiKind | null>(null);

  /**
   * Вход первой плитки (правила — docs/swimmer-achievements-tile.md, доработка 04.12.2026):
   * тело — про выбранный период, золотая строка — про карьеру.
   * Рекорд сезона — установленный в этом сезоне (`record.season` считает сервер по дате
   * соревнования; рекорд без сезона входит только в «за всё время»).
   */
  // Сбой запроса — не ноль: SB за всё время неизвестен, и плитка его не рисует вовсе.
  const careerSeasonBestsError = ranksSeason != null && seasonBestTitles.error;
  const careerSeasonBests = seasonBestTitles.data && !seasonBestTitles.stale
    ? seasonBestTitles.data.total
    : (ranksSeason == null ? 0 : null);
  const achievements = useMemo(() => {
    const careerRecords = profile?.recordsHeld ?? 0;
    return {
      scopeLabel: activeSeason == null ? 'All time' : seasonLabel(activeSeason),
      records: activeSeason == null
        ? careerRecords
        : (profile?.records ?? []).filter((r) => r.season === activeSeason).length,
      // Сезон новее витринного или места за другой сезон: под подписью «2026/27» SB прошлого
      // сезона врали бы («SB 2» в сезоне, где SB ещё не считаются). Плитка тогда без SB.
      // При ∞ и сбое `/season-best-titles` — null: SB не рисуется (неизвестно ≠ ноль).
      seasonBests: activeSeason == null
        ? careerSeasonBests
        : sbBlocked ? 0 : (seasonRanks.data?.rows ?? []).filter(holdsSeasonBest).length,
      careerRecords,
      careerSeasonBests,
      careerSeasonBestsError,
    };
  }, [activeSeason, profile, seasonRanks.data, sbBlocked, careerSeasonBests, careerSeasonBestsError]);

  // Подпись плитки Season: тот же формат «2025/26», что у сервера и у остальных экранов —
  // голый год («2025») читался бы как календарный, а сезон идёт через границу года.
  const seasonSub = activeSeason == null ? 'career' : seasonLabel(activeSeason);

  const status: EntityPageStatus =
    profile ? 'ready'
      : profileState.status === 'notfound' ? 'notfound'
        : profileState.status === 'error' ? 'error'
          : 'loading';

  // Табы собираются только когда профиль есть: подписи-сводки — живые числа, не хардкод.
  // У пловца тело таба одно на таб, поэтому карточка в каждом одна: сетка панели тут не
  // раскладывает пары, а только даёт общий корпус. Полоса фильтров Results и выбранный вид
  // живут в ОДНОЙ карточке — между ними свой отступ 12px (`.deep-filters`), а отдельными
  // карточками сетка поставила бы 16px и раздвинула их.
  const tabs: EntityTabSpec<SwimmerTab>[] = profile == null ? [] : [
    {
      // Дайджест: срезы соседних табов из уже загруженных данных, второго запроса нет.
      // Предстоящих стартов тут намеренно нет — они стоят НАД табами и видны с любого.
      id: 'overview',
      icon: '▦',
      label: 'Overview',
      sub: 'last meet · best times',
      cards: (nav: EntityTabNav<SwimmerTab>) => [
        {
          id: 'last-meet',
          span: 'half' as const,
          render: () => {
            const meets = summary.data?.competitions ?? [];
            const last = meets[0];
            return (
              <DeepDigestCard
                title="Recent meets"
                subtitle={last ? `latest — ${last.name}` : 'meets of the selected scope'}
                count={meets.length}
                countLabel="MEETS"
                moreLabel={`All ${meets.length} meets →`}
                onMore={() => nav.go('season')}
                isEmpty={!seasonReady || meets.length === 0}
                emptyText={seasonReady ? 'No meets in this season.' : 'Loading…'}
              >
                <div className="flex flex-col gap-1.5">
                  {meets.slice(0, 4).map((m) => (
                    <div
                      key={`${m.competitionId}-${m.date}`}
                      className="flex items-center justify-between gap-3 px-3 py-2"
                      style={{ background: 'var(--deep-card-bg-row)', borderRadius: 'var(--deep-radius-row)' }}
                    >
                      <div className="min-w-0">
                        {/* Обрезает сам компонент (dir="auto" — многоточие в конце ивритского
                            названия); обёртка с truncate срезала бы начало вместе с 🏆. */}
                        <UI_CompetitionName
                          as="div"
                          className="truncate text-[13px] font-extrabold text-[var(--deep-text)]"
                          name={m.name}
                          isChampionship={m.isChampionship}
                          kind={m.kind}
                        />
                        <div className="flex items-center gap-1.5 text-[11px] font-bold" style={{ color: 'var(--deep-text-mute)' }}>
                          <UI_DateIcon styleType="row-style-1" date={m.date} paddingClass="" fontClassName="text-[11px] font-bold" />
                          <span>· {HelperResults.swimsLabel(m.swims, m.entered ?? m.swims)} swims</span>
                        </div>
                      </div>
                      <span className="hp-mono shrink-0 text-[11.5px] font-extrabold" style={{ color: 'var(--deep-accent)' }}>
                        {m.points} pts
                      </span>
                    </div>
                  ))}
                </div>
              </DeepDigestCard>
            );
          },
        },
        {
          id: 'best-times-digest',
          span: 'half' as const,
          render: () => {
            // «Strongest results» — только засчитанные: помеченный заплыв достижением не считается.
            const rows = (bestTimes.data ?? []).filter((r) => !r.quality)
              .sort((a, b) => (b.points ?? 0) - (a.points ?? 0))
              .slice(0, 3);
            return (
              <DeepDigestCard
                title="Best times"
                subtitle="strongest results by FINA points"
                count={bestTimes.data ? bestTimes.data.filter((r) => !r.quality).length : null}
                countLabel="DISTANCES"
                moreLabel="All best times →"
                onMore={() => nav.go('results')}
                isEmpty={!seasonReady || rows.length === 0}
                emptyText={seasonReady ? 'No results in this scope.' : 'Loading…'}
              >
                <div className="deep-list">
                  {rows.map((r) => (
                    <SwimRow
                      key={r.disciplineKey}
                      stroke={r.stroke ?? ''}
                      distance={r.distance}
                      poolType={r.poolType}
                      time={r.time}
                      quality={r.quality}
                      timeFail={!!r.timeFail}
                      badge={sbKeys.has(r.disciplineKey) ? 'sb' : null}
                      place={{ kind: 'none' }}
                      competition={{ name: r.competition.name, isChampionship: r.competition.isChampionship }}
                      date={r.date}
                      points={r.points}
                    />
                  ))}
                </div>
              </DeepDigestCard>
            );
          },
        },
      ],
    },
    {
      id: 'season',
      icon: '▦',
      label: 'Season',
      sub: summary.data
        ? `${summary.data.competitionCount} meets · ${summary.data.points} pts`
        : seasonSub,
      cards: () => [{
        id: 'season-panel',
        render: () => (!seasonReady
          ? <PanelEmpty>Loading…</PanelEmpty>
          : <SeasonPanel summary={summary.data} swimmerId={profile.id} state={summary} />),
      }],
    },
    {
      id: 'results',
      icon: '⏱',
      label: 'Results',
      // Строки из одного помеченного заплыва лучшими не считаются — и в счёт не идут.
      sub: bestTimes.data
        ? `${bestTimes.data.filter((r) => !r.quality).length} best times`
        : 'best per distance',
      cards: () => [{
        id: 'results-panel',
        render: () => (!seasonReady ? <PanelEmpty>Loading…</PanelEmpty> : (
          <>
            <ResultsFilters
              view={view}
              onView={handleView}
              recordsHeld={profile.recordsHeld}
              underReviewCount={profile.underReviewCount}
            />

            {view === 'best' && (
              <ResultsPanel
                rows={bestTimes.data}
                swimmerId={profile.id}
                gender={gender}
                sbKeys={sbKeys}
                career={activeSeason == null}
                state={bestTimes}
              />
            )}
            {view === 'season-best' && (
              <SeasonBestPanel
                rows={seasonBestRows.data}
                ranks={seasonRanks.data}
                swimmerId={profile.id}
                season={ranksSeason}
                isFallbackSeason={seasonBestFallback}
                heldBack={ranksHeldBack}
                state={{
                  loading: seasonBestRows.loading || seasonRanks.loading,
                  error: seasonBestRows.error || seasonRanks.error,
                }}
              />
            )}
            {view === 'records' && (
              <PersonalBestsPanel
                rows={personalBests.data}
                poolType={poolType}
                onPoolType={setPoolType}
                records={profile.records}
                swimmerId={profile.id}
                swimmerName={profile.fullName}
                swimmerCountry={profile.countryCode}
                gender={gender}
                age={profile.ageInSeason}
                state={personalBests}
              />
            )}
            {view === 'under-review' && (
              <UnderReviewPanel
                rows={underReview.data}
                swimmerId={profile.id}
                gender={gender}
                state={underReview}
              />
            )}
            {view === 'progress' && (
              <ProgressPanel
                distances={allBest.data}
                selected={discipline}
                onSelect={setDiscipline}
                progress={progress.data}
                swimmerId={profile.id}
                gender={gender}
                state={allBest}
                progressState={progress}
              />
            )}
          </>
        )),
      }],
    },
    {
      id: 'media',
      icon: '▶',
      label: 'Media',
      sub: 'photos and video',
      cards: () => [{
        id: 'media-panel',
        render: () => (!seasonReady
          ? <PanelEmpty>Loading…</PanelEmpty>
          : <SwimmerMediaPanel swimmerId={profile.id} />),
      }],
    },
    {
      id: 'h2h',
      icon: '⚔',
      label: 'H2H',
      sub: compare.data ? `vs ${compare.data.rival.name}` : 'compare with a swimmer',
      cards: () => [{
        id: 'h2h-panel',
        render: () => (!seasonReady ? <PanelEmpty>Loading…</PanelEmpty> : (
          <H2HPanel
            compare={compare.data}
            query={rivalQuery}
            onQuery={setRivalQuery}
            hits={rivalHits.data}
            hitsState={rivalHits}
            onPick={handleRival}
            rivalId={rivalId}
            swimmerId={profile.id}
            profileName={profile.fullName}
            owner={{
              gender: profile.gender,
              avatarUrl: profile.avatarUrl,
              countryCode: profile.countryCode,
            }}
            season={activeSeason}
            state={compare}
          />
        )),
      }],
    },
  ];

  return (
    <>
    <DeepEntityPage<SwimmerTab>
      status={status}
      messages={{
        notfound: swimmerId == null ? 'No swimmer specified.' : 'Swimmer not found.',
        error: 'Could not load this swimmer.',
      }}
      noticeClassName="deep-notice"
      hero={profile ? (
        <SwimmerHero
          profile={profile}
          summary={summary.data}
          careerSummary={activeSeason != null && !waiting(careerSummary) ? careerSummary.data : null}
          season={activeSeason}
          level={level}
          careerLevel={careerLevel}
          achievements={achievements}
          pending={kpiPending}
          onOpen={setOpenKpi}
        />
      ) : null}
      beforeTabs={profile ? (
        <>
          <SwimmerUpcomingStarts swimmerId={profile.id} />

          {/* Одна карусель на всю страницу: сезон выбирается раз и читается всеми табами.
              Монтируем только когда сезон определён: карусель ставит центр ОДИН раз, при
              монтировании, и до выбора витринного сезона (`season === undefined`) встала бы
              на ∞ навсегда — плитки шапки подписаны «2025/26», а в центре карусели ∞. */}
          {seasonReady && (
            <DeepSeasonCarousel
              seasons={profile.seasons ?? []}
              season={activeSeason}
              onSeason={handleSeason}
            />
          )}
        </>
      ) : null}
      tabsAriaLabel="Athlete sections"
      tabs={tabs}
      // Умолчание — дайджест, и он же живёт БЕЗ `?tab=` в адресе. До появления Overview
      // умолчанием был Results; старые ссылки на него по-прежнему открывают Results, просто
      // теперь через явный `?tab=results`.
      defaultTabId="overview"
      // Управляемый режим: по активному табу страница гейтит запросы (H2H и Results не
      // грузятся, пока таб не открыт) и разбирает легаси-алиасы `?tab=history|pb|progress`.
      activeTabId={tab}
      onTabChange={handleTab}
    />
    {/* Попапы плиток шапки: данные грузятся, только пока попап открыт. */}
    {profile && seasonReady && openKpi === 'medals' && (
      <MedalsPopup swimmerId={profile.id} season={activeSeason} onClose={() => setOpenKpi(null)} />
    )}
    {profile && seasonReady && openKpi === 'activity' && (
      <ActivityPopup
        swimmerId={profile.id}
        season={activeSeason}
        summary={waiting(summary) ? null : summary.data}
        summaryLoading={summary.loading || !!summary.stale}
        periodRecords={achievements.records}
        seasonRanks={seasonRanks.stale ? null : seasonRanks.data}
        ranksSeason={ranksSeason}
        sbBlocked={sbBlocked}
        titles={seasonBestTitles.stale ? null : seasonBestTitles.data}
        titlesLoading={seasonBestTitles.loading}
        onClose={() => setOpenKpi(null)}
      />
    )}
    {profile && seasonReady && openKpi === 'level' && (
      <LevelPopup
        swimmerId={profile.id}
        season={activeSeason}
        level={level}
        pending={kpiPending.level}
        onClose={() => setOpenKpi(null)}
      />
    )}
    {/* Попап норматива — по клику на разряд в шапке и в строках заплывов. */}
    {isPopup && <Popup />}
    </>
  );
}

export default SwimmerProject;
