import { ClubNowProvider } from '../components/mix/club-now/club-now';
import { mergeClubNow } from '../components/mix/club-now/club-now-model';
import React, { useMemo, useState, useCallback, useEffect } from 'react';
import { createPortal } from 'react-dom';
import '../../index.css'; // общий Tailwind + твои базовые стили
import './results-main-project.css';
import { useAppSelector, useAppDispatch, rootActions } from '../../store/store';
import FilterSection from '../components/filter-section/filter-section';
import ResultsTable from '../results-table/results-table';
import SportsmenDetails from '../sportsmen-details/sportsmen-details';
import Popup from '../components/popup/popup';
import TrainingTable from '../training-table/training-table';
import FilterTrainigSection from '../components/filter-trainig-section/filter-trainig-section';
import MobileFiltersDrawer from '../components/filter-section/mobile-filters-drawer';
import FiltersFab from '../components/filter-section/filters-fab';
import DataSourceDDL from '../components/filter-data-source-ddl/filter-data-source-ddl';
import { useTheme } from '../../hooks/useTheme';
import { useMode } from '../../hooks/useMode';
import UI_ThemeDevTool from '../components/mix/theme-dev-tool/theme-dev-tool';
import GroupHeader from './components/group-header/group-header';
import CompetitionHeader from './components/competition-header/competition-header';
import CompetitionOverview2 from './components/competition-header/overview2/competition-overview2';
import OverviewDaySwitch, {
  dayNumberOf, readOverviewDayParam, writeOverviewDayParam,
} from './components/competition-header/overview2/overview-day-switch';
import CompetitionClubs from './components/competition-header/competition-clubs';
import CompetitionMedia from './components/competition-header/competition-media';
import CompetitionRecords from './components/competition-header/competition-records';
import StartListTab from './components/start-list/start-list-tab';
import { useStartListProgramme } from './components/start-list/use-start-list';
import UpcomingCompetitionPage from './components/start-list/upcoming-competition-page';
import { useCompetitionOverview } from './components/competition-header/use-competition-overview';
import { useCompetitionAddMedia } from './components/competition-header/use-competition-add-media';
import type { CompetitionTab } from './components/competition-header/types';
import type { Result } from '../../utils/interfaces/results';
import AppTopbar from '../components/app-topbar/app-topbar';
import type { HubGroupDetails } from '../hub-groups-project/types';
import { useAuth } from '../../hooks/useAuth';
import { useCompetitionMedia } from '../../hooks/useCompetitionMedia';
import { parseRoute, trainingDayFromQuery } from '../../utils/routes';
import { PAGE_CONTAINER } from '../../utils/layout';

// === Вспомогательная функция ===
function checkIsTraining(selectedSource: any, filters: any) {
  // Используем activity_type из фильтров как основной источник истины
  const activityType = filters?.activity_type || 'training';
  const isTraining = activityType === 'training';

  // Если нужен trainingId, ищем его в данных
  const all = selectedSource?.results ?? [];
  if (!all.length) return { isTraining, trainingId: null };

  const currentDate = filters?.date;
  const firstForDate = currentDate
    ? all.find((r: any) => r.date === currentDate)
    : all.find((r: any) => !!r?.training?.trainingId === isTraining); // ищем запись соответствующую режиму

  const trainingId = firstForDate?.training?.trainingId || null;

  return { isTraining, trainingId };
}

/**
 * Плавающая кнопка «Filters / Apply» + шторка — обе ОБЩИЕ (Ф2 и Ф4.0 плана
 * `docs/plans/my-media-filters-plan.md`). Здесь остаётся только связка их состояния:
 * что рисовать внутри, решает страница.
 *
 * Счётчик активных фильтров кнопке не передаётся: на results никто такого числа не считает,
 * а рисовать ноль хуже, чем не рисовать ничего.
 */
function MobileFiltersLauncher({ children }: { children: React.ReactNode }) {
  const [open, setOpen] = useState(false);

  return (
    <>
      <FiltersFab
        open={open}
        onToggle={() => setOpen((v) => !v)}
        controls="mobile-filters-sheet"
      />

      <MobileFiltersDrawer
        id="mobile-filters-sheet"
        open={open}
        onClose={() => setOpen(false)}
        variant="fullscreen"
      >
        {children}
      </MobileFiltersDrawer>
    </>
  );
}

/** Приватная группа глазами не-участника (§6-6): результаты и тренировки — только участникам. */
const PRIVATE_GROUP_NOTICE =
  'This group is private — only its members can see its results. Open the group page to request to join.';

/** Место таблицы, пока её нет: загрузка или сбой с повтором (адрес помнит соревнование и таб). */
function ResultsStatusBox({ failed }: { failed: boolean }) {
  return (
    <div
      role="status"
      className="mt-4 flex min-h-[140px] flex-col items-center justify-center gap-3 rounded-[14px] px-4 text-center text-[13px] font-semibold"
      style={{
        border: '1px dashed var(--theme-mode-border-input)',
        background: 'var(--theme-mode-surface)',
        color: 'var(--theme-mode-text-secondary)',
      }}
    >
      {failed ? 'Could not load the results.' : 'Loading results…'}
      {failed && (
        <button
          type="button"
          onClick={() => window.location.reload()}
          className="min-h-[44px] cursor-pointer rounded-xl px-4 text-[13px] font-extrabold"
          style={{ background: 'var(--theme-primary)', color: 'var(--theme-mode-accent-text)' }}
        >
          Try again
        </button>
      )}
    </div>
  );
}

function ResultsMain() {
  const dispatch = useAppDispatch();
  const isPopup = useAppSelector((state) => state.isPopup);
  const sportsmenPopup = useAppSelector((state) => state.sportsmenPopup);
  const popUpType = useAppSelector((state) => state.popUpType);
  const filters = useAppSelector((state) => state.filterSelected);
  const selectedSource = useAppSelector((state) => state.dataSourceSelected);
  const resultsStatus = useAppSelector((state) => state.resultsStatus);

  // Активируем тему на уровне главного компонента
  useTheme();
  // Активируем ось режима Light/Dark (data-mode на <html>)
  useMode();

  const { isTraining } = checkIsTraining(selectedSource, filters);

  // Единый ХАБ группы: /groups/<slug>/results?tab=competitions|trainings (без tab — competitions).
  // Competitions — публичные результаты ростера (заужение /api/results на HubGroupMembers),
  // Trainings — приватный Sys_-источник (доступ решает сервер: владелец/админ/участник-аккаунт).
  // Идентичность — из чистого пути (/groups/{slug}/results); ?group= — легаси-фоллбек.
  const groupParams = new URLSearchParams(window.location.search);
  const groupSlug = parseRoute().groupSlug ?? groupParams.get('group');
  const [groupTab, setGroupTab] = useState<'trainings' | 'competitions'>(
    groupParams.get('tab') === 'trainings' ? 'trainings' : 'competitions',
  );
  // Таб группы всегда виден в адресе (?tab=competitions|trainings, решение Влада 15.12.2026):
  // ссылкой можно поделиться, перезагрузка открывает тот же таб. Адрес без ?tab= (старые
  // ссылки) дописывается здесь же. replaceState, как у табов соревнования: «Назад» уводит
  // со страницы, а не по табам. ?date= — день тренировки, вне Trainings ему не место.
  useEffect(() => {
    if (!groupSlug) return;
    const url = new URL(window.location.href);
    url.searchParams.set('tab', groupTab);
    if (groupTab !== 'trainings') url.searchParams.delete('date');
    if (url.href !== window.location.href) window.history.replaceState(null, '', url.toString());
  }, [groupSlug, groupTab]);
  const [groupInfo, setGroupInfo] = useState<HubGroupDetails | null>(null);
  const [groupError, setGroupError] = useState<string | null>(null);

  useEffect(() => {
    if (!groupSlug) return;
    let cancelled = false;

    const loadTrainings = async () => {
      const r = await fetch(`/api/hub-groups/${encodeURIComponent(groupSlug)}/trainings`, {
        credentials: 'include',
      });
      if (cancelled) return;
      if (r.status === 401) { setGroupError('Sign in as a group member to view trainings.'); return; }
      if (r.status === 403) { setGroupError('Trainings are private — only group members can view them.'); return; }
      if (r.status === 404) { setGroupError('Group not found.'); return; }
      if (!r.ok) { setGroupError(`Failed to load trainings (${r.status}).`); return; }
      const data = await r.json();
      setGroupError(null);
      // ?date= — ссылка «Sets & times» из ленты группы и с экрана прошедшего занятия: сразу одна
      // тренировка. Такой даты в данных нет (тренировку убрали) — показываем все, а не пустой экран.
      const asked = trainingDayFromQuery(window.location.search);
      const day = asked && (data?.results ?? []).some((x: any) => x?.date === asked) ? asked : null;
      dispatch(rootActions.updateState({
        dataSourceSelected: data,
        // Сбрасываем ограничивающие дефолты (date=сегодня, style=freestyle/50), иначе
        // тренировки с датой «28/10/2025» отфильтровываются в ноль. Показываем всё, дальше юзер фильтрует.
        filterSelected: {
          ...filters,
          activity_type: 'training',
          date: day ?? '',
          date_str: day ? day.replace(/\//g, '-') : '',
          event_date: day ?? 'all',
          style_name: '',
          style_len: 0,
          pool_type: 'all',
          gender: 'all',
          selected_name: 'all',
          training_table: { ...filters.training_table, mode: 'bySession' },
        },
      }));
    };

    const loadCompetitions = async (title: string) => {
      const all: any[] = [];
      let page = 1;
      for (;;) {
        const r = await fetch(
          `/api/hub-groups/${encodeURIComponent(groupSlug)}/results?page=${page}&pageSize=500`,
          { credentials: 'same-origin' },
        );
        if (cancelled) return;
        if (r.status === 404) { setGroupError('Group not found.'); return; }
        if (r.status === 403) { setGroupError(PRIVATE_GROUP_NOTICE); return; }
        if (!r.ok) { setGroupError(`Failed to load results (${r.status}).`); return; }
        const json = await r.json();
        all.push(...(json.data ?? []));
        if (!json.hasMore) break;
        page += 1;
      }
      setGroupError(null);
      dispatch(rootActions.updateState({
        dataSourceSelected: {
          results: all,
          title,
          is_masters: all.some((r) => r.is_masters === true),
          is_award: all.some((r) => r.is_award === true),
          sourceParams: { group: groupSlug },
        },
        filterSelected: { ...filters, activity_type: 'competition' },
      }));
    };

    (async () => {
      try {
        // Полный DTO группы — для богатой шапки (иконка, official-бейдж, links, участники)
        let title = groupSlug;
        const info = await fetch(`/api/hub-groups/${encodeURIComponent(groupSlug)}`, { credentials: 'same-origin' });
        if (!cancelled && info.ok) {
          const dto: HubGroupDetails = await info.json();
          setGroupInfo(dto);
          title = dto.name_en || dto.name || groupSlug;
          // Приватная группа, зритель не участник (§6-6): её результаты и тренировки закрыты —
          // говорим это прямо, а не «не удалось загрузить».
          if (dto.members_only) { setGroupError(PRIVATE_GROUP_NOTICE); return; }
        }
        await (groupTab === 'trainings' ? loadTrainings() : loadCompetitions(title));
      } catch {
        if (!cancelled) setGroupError(`Failed to load ${groupTab}.`);
      }
    })();
    return () => { cancelled = true; };
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [groupSlug, groupTab]);

  const trainingGroupError = groupError;

  // === Шапка соревнования + табы (design_handoff_competition_overview, вариант 1b) ===
  // Только вне группы и вне тренировок. ?tab=overview|swims|clubs|records|media в URL
  // (в group-режиме ?tab= — свой, trainings/competitions, они не пересекаются).
  const VALID_COMP_TABS: CompetitionTab[] = ['overview', 'swims', 'clubs', 'records', 'media', 'startlist'];
  const [compTab, setCompTab] = useState<CompetitionTab>(() => {
    const t = new URLSearchParams(window.location.search).get('tab') as CompetitionTab | null;
    return !groupSlug && t && VALID_COMP_TABS.includes(t) ? t : 'overview';
  });
  const handleCompTabChange = useCallback((tab: CompetitionTab) => {
    setCompTab(tab);
    const url = new URL(window.location.href);
    url.searchParams.set('tab', tab);
    // ?panel= принадлежит только Overview (модуль мозаики), ?day= — Overview и Clubs.
    if (tab !== 'overview') url.searchParams.delete('panel');
    if (tab !== 'overview' && tab !== 'clubs') url.searchParams.delete('day');
    // ?band= (возрастная категория зачёта) — только у таба Clubs.
    if (tab !== 'clubs') url.searchParams.delete('band');
    window.history.replaceState(null, '', url.toString());
  }, []);

  // sourceParams источника: из dataSourceSelected (paged) или из URL (full-режим их не пишет в стейт).
  const compSourceParams = useMemo<Record<string, string> | undefined>(() => {
    const sp = selectedSource?.sourceParams;
    if (sp && (sp.competitionId || sp.eventId)) return sp;
    const q = new URLSearchParams(window.location.search);
    const competitionId = parseRoute().competitionId ?? q.get('competitionId');
    const eventId = q.get('eventId');
    if (competitionId) return { competitionId };
    if (eventId) return { eventId };
    return undefined;
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedSource]);

  const { overview: compOverview, loading: compOverviewLoading } =
    useCompetitionOverview(!groupSlug && !isTraining ? compSourceParams : undefined);

  // Переключатель дней Overview и Clubs (official-awards-plan §5.6): только у события из
  // нескольких дней. День — второй обзор с ?competitionId= дня; compOverview (всё событие)
  // остаётся для шапки, Start list и таба Records — их переключатель не трогает.
  const [overviewDay, setOverviewDay] = useState<number | null>(readOverviewDayParam);
  const eventDays = compSourceParams?.eventId && (compOverview?.days.length ?? 0) > 1 ? compOverview!.days : [];
  const selectedEventDay = eventDays.find((d) => dayNumberOf(eventDays, d) === overviewDay);
  const overviewDayId = selectedEventDay?.competition_id;
  // Таб Clubs за выбранный день: зачёт — по ?competitionId= дня, разбор клуба — строки этого дня
  // из загруженных результатов события (day_number, у старых строк без него — дата).
  const clubsSourceParams = useMemo(
    () => (overviewDayId != null ? { competitionId: String(overviewDayId) } : compSourceParams),
    [overviewDayId, compSourceParams],
  );
  const clubsDayFilter = useMemo(() => {
    if (!selectedEventDay) return undefined;
    const n = dayNumberOf(eventDays, selectedEventDay);
    return (r: Result) => (r.day_number != null ? r.day_number === n : r.date === selectedEventDay.date);
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [selectedEventDay]);
  const { overview: dayOverview, loading: dayOverviewLoading } =
    useCompetitionOverview(overviewDayId != null ? { competitionId: String(overviewDayId) } : undefined);
  // Обзор, к которому относится таб Clubs: выбранного дня или всего события (кнопки категорий,
  // шкала очков, чип «Unofficial»).
  const clubsOverview = overviewDayId != null ? dayOverview : compOverview;
  // Клубы, напечатанные под прежним названием (Р97): карта «id → текущее» для подсказки
  // «now: …» и текущей эмблемы — на всех экранах соревнования (Overview, Clubs, протокол).
  const clubNowMap = useMemo(
    () => mergeClubNow(compOverview?.club_now, dayOverview?.club_now),
    [compOverview, dayOverview],
  );
  const handleOverviewDay = useCallback((day: number | null) => {
    setOverviewDay(day);
    writeOverviewDayParam(day);
  }, []);

  // Таб Start list (С7): счётчик заявок для бейджа таба. Программу грузим только когда
  // org_comp_id уже известен из Overview — иначе таба всё равно нет (см. competition-tabs.tsx).
  // Источников бывает несколько (окружные протоколы одного чемпионата) — первый из них и
  // есть тот, что открывается по умолчанию; подтабы внутри таба переключают остальные.
  // Флаг «очки неофициальные» (Р80) — в стор для фильтра Club таба Swims: панель фильтров
  // живёт вне этого компонента и overview сама не грузит. Пока overview нет — false.
  const clubPointsUnofficial = !!compOverview?.club_points_unofficial;
  useEffect(() => {
    dispatch(rootActions.updateState({ clubPointsUnofficial }));
  }, [dispatch, clubPointsUnofficial]);

  const startListSources = compOverview?.start_list_sources ?? [];
  const startListOrgCompId = startListSources[0]?.org_comp_id ?? compOverview?.org_comp_id ?? null;
  const { data: startListProgramme } = useStartListProgramme(startListOrgCompId);
  // Бейдж таба — заявки ВСЕХ источников: иначе у четырёхокружного чемпионата в бейдже
  // стояла бы четверть числа. Счётчики приходят с овервью, лишних запросов нет.
  const startListEntries = startListSources.length
    ? startListSources.reduce((sum, s) => sum + s.entry_count, 0)
    : startListProgramme?.entries;

  // Ленивый Swims (design_handoff_competition_overview): в режиме соревнования тяжёлый
  // фетч /api/results откладываем, пока не пришёл Overview (prefetch в фоне) или пока
  // юзер не открыл таб Swims (таблица результатов и так рендерится только на нём). Вне
  // режима соревнования (тренировки/группа/нет источника) — грузим сразу, как раньше.
  const inCompetitionMode = !groupSlug && !!compSourceParams;
  const canLoadResults = !inCompetitionMode || compTab === 'swims' || compOverview != null;

  // Таб Media: items уже включают competition-level медиа; счётчик таба = items.length.
  // Хук зовётся и здесь, и внутри results-table (per-viewer, без общего кэша — это ок).
  const compMediaSourceParams = !groupSlug && !isTraining ? compSourceParams : undefined;
  const { items: compMediaItems, refresh: refreshCompMedia } = useCompetitionMedia(compMediaSourceParams);
  const auth = useAuth();
  const addMedia = useCompetitionAddMedia({
    sourceParams: compMediaSourceParams,
    overview: compOverview,
    title: selectedSource?.title ?? '',
    refresh: refreshCompMedia,
  });

  // Скоуп my|favorites сужает до пары пловцов — остальные фильтры обнуляем,
  // иначе дефолтный стиль (freestyle/50) легко оставляет пустую таблицу.
  const scopedFilterReset = useCallback((base: typeof filters, scope: 'my' | 'favorites') => ({
    ...base,
    swimmer_scope: scope,
    style_name: '',
    style_len: 0,
    gender: 'all',
    age: 'all',
    club: 'all',
    selected_name: 'all',
    position_filter: 'all' as const,
    event_date: 'all',
  }), []);

  // ?filter=my|favorites (НАВ-контракт): предустановка скоупа Swims из URL — один раз на маунт.
  useEffect(() => {
    if (groupSlug) return;
    const f = new URLSearchParams(window.location.search).get('filter');
    if (f === 'my' || f === 'favorites') {
      dispatch(rootActions.updateState({ filterSelected: scopedFilterReset(filters, f) }));
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // ?swimmerId= (routes.competitionSwims): пришли со страницы пловца или из H2H «показать
  // этот заплыв в протоколе». Сужаем срез до пловца и снимаем дефолты — иначе freestyle·50m
  // + Top 10 срезали бы ровно те строки, ради которых пришли (пустая таблица, 2026-09-02).
  useEffect(() => {
    if (groupSlug) return;
    const raw = new URLSearchParams(window.location.search).get('swimmerId');
    const id = raw != null ? Number(raw) : NaN;
    if (!Number.isFinite(id) || id <= 0) return;
    dispatch(rootActions.updateState({
      filterSelected: {
        ...filters,
        swimmer_id: id,
        style_name: '',
        style_len: 0,
        gender: 'all',
        age: 'all',
        club: 'all',
        selected_name: 'all',
        position_filter: 'all' as const,
        event_date: 'all',
        // Диплинк ведут и на предварительный заплыв — по умолчанию они скрыты.
        show_prelims: true,
      },
    }));
    setCompTab('swims');
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, []);

  // Имя для чипа: ищем пловца среди загруженных строк — отдельного запроса он не стоит.
  // Иврит по умолчанию, английский фоллбеком (правило проекта); эстафету по составу ног
  // сюда не тянем — у неё в строке имя команды, а не пловца.
  const linkedSwimmerName = useMemo(() => {
    const id = filters.swimmer_id;
    if (id == null) return null;
    const hit = (selectedSource?.results ?? []).find((r) => r.swimmer_id === id);
    if (!hit) return null;
    const he = `${hit.first_name ?? ''} ${hit.last_name ?? ''}`.trim();
    const en = `${hit.first_name_en ?? ''} ${hit.last_name_en ?? ''}`.trim();
    return he || en || null;
  }, [filters.swimmer_id, selectedSource]);

  const clearSwimmerFilter = useCallback(() => {
    dispatch(rootActions.updateState({ filterSelected: { ...filters, swimmer_id: null } }));
    const url = new URL(window.location.href);
    url.searchParams.delete('swimmerId');
    url.searchParams.delete('swim');
    window.history.replaceState(null, '', url.toString());
  }, [dispatch, filters]);

  // Персональная полоса → Swims со скоупом my|favorites (+ URL tab/filter).
  const handleOpenSwimsScoped = useCallback((scope: 'my' | 'favorites') => {
    dispatch(rootActions.updateState({ filterSelected: scopedFilterReset(filters, scope) }));
    setCompTab('swims');
    const url = new URL(window.location.href);
    url.searchParams.set('tab', 'swims');
    url.searchParams.set('filter', scope);
    url.searchParams.delete('panel');
    window.history.replaceState(null, '', url.toString());
  }, [dispatch, filters, scopedFilterReset]);

  // Диплинк на заплыв из Overview/Records: Swims + пресет фильтров под дисциплину
  // (иначе строку срежут дефолты style/position) + ?swim= для скролла/подсветки.
  const handleOpenSwim = useCallback(
    (swim: { result_id: number | null; style_name: string; distance: string }) => {
      if (swim.result_id == null) return;
      dispatch(rootActions.updateState({
        filterSelected: {
          ...filters,
          style_name: swim.style_name,
          // Строкой, как в filter_data («100», «4X100»): Number('4X100') — NaN, и эстафета
          // открывалась без отбора по дистанции. Суффикс «m» — на случай формы справочника.
          style_len: swim.distance.replace(/m$/i, '').toUpperCase() || 0,
          gender: 'all',
          age: 'all',
          club: 'all',
          selected_name: 'all',
          position_filter: 'all',
          event_date: 'all',
          swimmer_scope: 'all',
        },
      }));
      setCompTab('swims');
      const url = new URL(window.location.href);
      url.searchParams.set('tab', 'swims');
      url.searchParams.set('swim', String(swim.result_id));
      window.history.replaceState(null, '', url.toString());
    },
    [dispatch, filters],
  );

  // Drill-down клуба: из Overview → таб Clubs с выбранным клубом (?club=);
  // из карточки клуба → Swims с фильтром по клубу.
  const handleOpenClub = useCallback((club: string) => {
    const url = new URL(window.location.href);
    url.searchParams.set('club', club);
    url.searchParams.set('tab', 'clubs');
    window.history.replaceState(null, '', url.toString());
    setCompTab('clubs');
  }, []);

  const handleOpenSwimsForClub = useCallback((club: string) => {
    // Остальные фильтры сбрасываем: юзер хочет ВСЕ заплывы клуба, а дефолтный
    // стиль (freestyle/50) срезал бы список до пары строк.
    dispatch(rootActions.updateState({
      filterSelected: {
        ...filters,
        club,
        selected_name: 'all',
        swimmer_scope: 'all',
        style_name: '',
        style_len: 0,
        gender: 'all',
        age: 'all',
        position_filter: 'all',
        event_date: 'all',
      },
    }));
    setCompTab('swims');
    const url = new URL(window.location.href);
    url.searchParams.set('tab', 'swims');
    window.history.replaceState(null, '', url.toString());
  }, [dispatch, filters]);

  const clearSwimmerScope = useCallback(() => {
    dispatch(rootActions.updateState({ filterSelected: { ...filters, swimmer_scope: 'all' } }));
    const url = new URL(window.location.href);
    url.searchParams.delete('filter');
    window.history.replaceState(null, '', url.toString());
  }, [dispatch, filters]);

  // Закрытие попапа пловца. Открыт кликом по имени в строке ('row') — снимаем и фильтр
  // по имени, как было всегда; открыт из Quick view — выбор в фильтре Name остаётся.
  const handleMobileModalClose = useCallback(() => {
    dispatch(rootActions.updateState(
      sportsmenPopup === 'row'
        ? { sportsmenPopup: 'closed', filterSelected: { ...filters, selected_name: 'all' } }
        : { sportsmenPopup: 'closed' },
    ));
  }, [dispatch, filters, sportsmenPopup]);

  const hasSelectedName = !!filters?.selected_name && filters.selected_name !== 'all';
  const sportsmenPopupName = hasSelectedName && sportsmenPopup !== 'closed' ? filters.selected_name : null;

  // === Проверка, выбран ли источник ===
  // По title, а не по длине results: в paged-режиме первая страница с дефолтными
  // фильтрами может законно вернуть 0 строк — форма фильтров всё равно должна остаться видимой.
  const hasSource = !!selectedSource?.title;
  // Соревнование из адреса ещё едет (список или сами результаты) — это не «источник не выбран».
  const pendingFromUrl =
    !hasSource && inCompetitionMode && resultsStatus !== 'ready' && resultsStatus !== 'error';

  // /competitions/upcoming/{orgCompId} (С7б, шаг 3): соревнование ещё не проходило, своей
  // строки в Competitions нет — обычная шапка/селектор/табы тут ни к чему, только Start list.
  // Ранний возврат ПОСЛЕ всех хуков выше — правило хуков не нарушено.
  const upcomingOrgCompId = parseRoute().upcomingOrgCompId;
  if (upcomingOrgCompId != null) {
    return <UpcomingCompetitionPage orgCompId={upcomingOrgCompId} />;
  }

  return (
    // Горизонтальных паддингов у корня НЕТ (handoff v2, 5a): полосы-фоны идут
    // край-в-край, ширину держит PAGE_CONTAINER внутри полос и вокруг контента.
    <ClubNowProvider map={clubNowMap}>
    <div className="dolphine-training md:py-4 pt-safe pb-safe min-h-screen bg-[var(--theme-mode-page-bg)]">
      {/* Топбар full-bleed: гасим паддинги корня, чтобы полоса шла от края до края
          и шапка селектора/группы прижималась к ней слитным блоком (без зазора).
          sticky — на обёртке: внутри неё sticky самого топбара некуда «липнуть». */}
      <div className="sticky top-0 z-50 md:-mt-4">
        <AppTopbar />
      </div>
      {/* Dev-инструмент тем (виден только при ?themes в URL) */}
      <UI_ThemeDevTool />

      {/* Хаб группы (?group=): богатая шапка из HubGroupDetails + табы.
          Overview/Members/Records — ссылки на обзорную groups.html; Competitions/Trainings —
          локальный toggle (единственное место переключения активности, см. FilterActivity). */}
      {groupSlug ? (
        <div className="relative w-full z-40 max-md:px-2 max-md:pt-2">
          <GroupHeader
            slug={groupSlug}
            group={groupInfo}
            highlights={groupInfo?.highlights}
            activeTab={groupTab}
            onTabChange={setGroupTab}
          />
        </div>
      ) : (
        /* Селектор соревнований: шапка/панель, единый для всех брейкпоинтов
            (mobile — bottom sheet из «Change», design_handoff_selector_all) */
        <div className="relative w-full z-40 max-md:px-2 max-md:pt-2">
          {/* Одна шапка: в режиме соревнования DDL рендерит НАШУ шапку (hero + табы,
              «Change ▾» внутри hero), оставляя себе только панель выбора.
              В остальных режимах (тренировки, нет источника) — встроенная шапка DDL. */}
          <DataSourceDDL
            canLoadResults={canLoadResults}
            pendingFromUrl={pendingFromUrl}
            renderHeader={
              hasSource && !isTraining && compSourceParams
                ? (togglePanel, panelOpen, source) => (
                    <CompetitionHeader
                      title={selectedSource?.title ?? ''}
                      sourceParams={compSourceParams}
                      overview={compOverview}
                      activeTab={compTab}
                      onTabChange={handleCompTabChange}
                      mediaCount={compMediaItems.length}
                      startListEntries={startListEntries}
                      onAddMedia={auth.isAuthenticated && addMedia.canAdd ? addMedia.openModal : undefined}
                      source={source}
                      onChangeClick={togglePanel}
                      changeOpen={panelOpen}
                      onOpenSwimsScoped={handleOpenSwimsScoped}
                    />
                  )
                : undefined
            }
          />
        </div>
      )}
      {/* Add media (Competition header hero + пустое состояние таба Media) — единый модал */}
      {addMedia.modalNode}

      {/* Контент страницы — в общем контейнере (handoff v2, 5a): Overview, табы
          соревнования, фильтры и таблицы результатов держат одну ширину. */}
      <div className={PAGE_CONTAINER}>

      {/* Источник не выбран (deep-link ?category=): селектор выше открыт inline,
          область контента приглушена с подсказкой (CHANGES.md, frame 7a) */}
      {trainingGroupError ? (
        <div
          className="mt-4 flex min-h-[140px] items-center justify-center rounded-[14px] px-4 text-center text-[13px] font-semibold"
          style={{
            border: '1px dashed var(--theme-mode-border-input)',
            background: 'var(--theme-mode-surface)',
            color: 'var(--theme-mode-text-muted)',
          }}
        >
          {trainingGroupError}
        </div>
      ) : !hasSource && inCompetitionMode ? (
        <ResultsStatusBox failed={!pendingFromUrl} />
      ) : !hasSource ? (
        <div
          className="mt-4 flex min-h-[140px] items-center justify-center rounded-[14px] text-[13px] font-semibold opacity-45"
          style={{
            border: '1px dashed var(--theme-mode-border-input)',
            background: 'var(--theme-mode-surface)',
            color: 'var(--theme-mode-text-muted)',
            pointerEvents: 'none',
          }}
        >
          Select a competition above to see results
        </div>
      ) : !groupSlug && !isTraining && compSourceParams && compTab !== 'swims' ? (
        /* Не-Swims табы соревнования: контент под шапкой, фильтры/таблица не рендерятся */
        compTab === 'overview' ? (
          <>
          <OverviewDaySwitch
            days={eventDays}
            value={overviewDayId != null ? overviewDay : null}
            onChange={handleOverviewDay}
          />
          <CompetitionOverview2
            overview={overviewDayId != null ? dayOverview : compOverview}
            loading={overviewDayId != null ? dayOverviewLoading : compOverviewLoading}
            mediaItems={compMediaItems}
            onOpenTab={handleCompTabChange}
            onOpenSwim={handleOpenSwim}
            onOpenClub={handleOpenClub}
            onOpenSwimsScoped={handleOpenSwimsScoped}
            onAddMedia={auth.isAuthenticated && addMedia.canAdd ? addMedia.openModal : undefined}
          />
          </>
        ) : compTab === 'clubs' ? (
          <>
          <OverviewDaySwitch
            days={eventDays}
            value={overviewDayId != null ? overviewDay : null}
            onChange={handleOverviewDay}
          />
          <CompetitionClubs
            sourceParams={clubsSourceParams}
            rowFilter={clubsDayFilter}
            onOpenSwimsForClub={handleOpenSwimsForClub}
            unofficial={overviewDayId != null ? !!dayOverview?.club_points_unofficial : clubPointsUnofficial}
            ageBands={clubsOverview?.club_age_bands ?? []}
            pointsRules={clubsOverview?.club_points_rules}
            mismatchNote={clubsOverview?.club_points_verified === 'mismatch' ? clubsOverview.club_points_mismatch_note : null}
            officialMismatch={clubsOverview?.club_points_verified === 'mismatch'}
            divisions={clubsOverview?.club_divisions ?? null}
          />
          </>
        ) :compTab === 'media' ? (
          <CompetitionMedia
            items={compMediaItems}
            isAuthenticated={auth.isAuthenticated}
            canAddMedia={addMedia.canAdd}
            onAddMedia={addMedia.openModal}
            addingMedia={addMedia.loadingSwimmers}
          />
        ) : compTab === 'startlist' ? (
          startListOrgCompId != null && <StartListTab orgCompId={startListOrgCompId} sources={startListSources} />
        ) : (
          <CompetitionRecords overview={compOverview} onOpenSwim={handleOpenSwim} />
        )
      ) : inCompetitionMode && !isTraining && (resultsStatus === 'loading' || resultsStatus === 'error') ? (
        <ResultsStatusBox failed={resultsStatus === 'error'} />
      ) : (
        <>
          {/* Контент страницы */}
          <div className="flex flex-col lg:flex-row gap-4 mt-4">
            {/* Левая колонка — фильтры (только десктоп).
                Ширина фиксированная, а не доля (было lg:w-2/12): после ограничения страницы
                до 1440px доля давала ~240px, и «Стиль» с «Дистанцией» переставали помещаться
                в строку. Таблица занимает остаток через flex-1. */}
            {!isTraining && (
              <div className="filter-section w-full lg:w-[340px] lg:shrink-0 hidden lg:block">
                <FilterSection />
              </div>
            )}
            {isTraining && (
              <div className="filter-trainig-section w-full lg:w-[340px] lg:shrink-0 hidden lg:block">
                <FilterTrainigSection />
              </div>
            )}

            {/* Центральная колонка — результаты (детали теперь попапом, поэтому полная ширина) */}
            {!isTraining && (
              <div className="results-table w-full lg:flex-1 lg:min-w-0 bg-[var(--theme-mode-surface)] text-[var(--theme-mode-text)] rounded shadow">
                {/* Активный диплинк «заплывы одного пловца» (?swimmerId=) — чип с крестиком.
                    Без него срез выглядел бы как поломанная таблица: строк две, а почему —
                    не видно ни в одном фильтре. Имя берём из первой же строки этого пловца. */}
                {filters.swimmer_id != null && (
                  <div className="flex items-center gap-2 px-3 pt-2.5">
                    <span
                      className="flex items-center gap-1.5 rounded-full px-2.5 py-1 text-[11px] font-extrabold"
                      style={{
                        background: 'var(--theme-personal-badge-bg)',
                        color: 'var(--theme-personal-accent)',
                        border: '1px solid var(--theme-personal-border)',
                      }}
                      dir="auto"
                    >
                      {`🏊 ${linkedSwimmerName ?? 'One swimmer'}`}
                      <button
                        type="button"
                        onClick={clearSwimmerFilter}
                        className="cursor-pointer bg-transparent p-0 text-[12px] leading-none"
                        style={{ color: 'inherit' }}
                        aria-label="Show all swimmers"
                      >
                        ✕
                      </button>
                    </span>
                  </div>
                )}
                {/* Активный скоуп «мои/избранные» (?filter=) — чип с крестиком.
                    Только залогиненному: гостю скоуп не применяется (см. results-table). */}
                {auth.isAuthenticated &&
                  (filters.swimmer_scope === 'my' || filters.swimmer_scope === 'favorites') && (
                  <div className="flex items-center gap-2 px-3 pt-2.5">
                    <span
                      className="flex items-center gap-1.5 rounded-full px-2.5 py-1 text-[11px] font-extrabold"
                      style={{
                        background: 'var(--theme-personal-badge-bg)',
                        color: 'var(--theme-personal-accent)',
                        border: '1px solid var(--theme-personal-border)',
                      }}
                    >
                      {filters.swimmer_scope === 'my' ? '⭐ My swims' : '❤️ Favorites only'}
                      <button
                        type="button"
                        onClick={clearSwimmerScope}
                        className="cursor-pointer bg-transparent p-0 text-[12px] leading-none"
                        style={{ color: 'inherit' }}
                        aria-label="Show all swimmers"
                      >
                        ✕
                      </button>
                    </span>
                  </div>
                )}
                <ResultsTable newRecords={compOverview?.records} />
              </div>
            )}
            {isTraining && (
              <div className="w-full lg:flex-1 lg:min-w-0 bg-[var(--theme-mode-surface)] text-[var(--theme-mode-text)] p-0 md:p-4 rounded shadow">
                <TrainingTable />
              </div>
            )}

          </div>

          {/* Мобильная шторка с фильтрами (во весь экран при раскрытии) */}
          <MobileFiltersLauncher>
            {!isTraining ? <FilterSection /> : <FilterTrainigSection />}
          </MobileFiltersLauncher>

          {/* Мобильный модал с деталями спортсмена (показывается вместо правой колонки на моб/планшет) */}
          <MobileSportsmenModal
            selectedName={sportsmenPopupName}
            onClose={handleMobileModalClose}
          >
            {sportsmenPopupName && <SportsmenDetails />}
          </MobileSportsmenModal>
        </>
      )}

      {/* POPUP — на уровне страницы, а не внутри ветки Swims: попап открывают и карточки
          Overview (напр. «Points system» в Top clubs), а та ветка при tab!=swims не рендерится. */}
      {isPopup && <Popup />}
      </div>
    </div>
    </ClubNowProvider>
  );
}

  /** МОБИЛЬНЫЙ МОДАЛ С ДЕТАЛЯМИ СПОРТСМЕНА */
  function MobileSportsmenModal({
    selectedName,
    children,
    onClose,
  }: {
    selectedName?: string | null;
    children: React.ReactNode;
    onClose?: () => void;
  }) {
    const [open, setOpen] = useState(false);

    // открываем автоматом, когда выбранное имя меняется на truthy; закрываем если имя снято
    React.useEffect(() => {
      if (selectedName) setOpen(true);
      else setOpen(false);
    }, [selectedName]);

    const handleClose = () => {
      setOpen(false);
      onClose?.();
    };

    const node = (
      <>
        {/* Оверлей: сама карточка деталей И ЕСТЬ модал (без белого враппера вокруг).
            Тёмная подложка + скролл, карточка отрисовывает всё оформление сама. */}
        {open &&
          createPortal(
            <div
              className="fixed inset-0 z-[120] flex items-start justify-center overflow-y-auto p-4"
              style={{
                background: 'var(--theme-mode-overlay)',
                backdropFilter: 'blur(3px)',
                WebkitBackdropFilter: 'blur(3px)',
              }}
              onClick={handleClose}
            >
              <div
                className="relative w-full max-w-[460px]"
                onClick={(e) => e.stopPropagation()}
              >
                {/* Кнопка закрытия — над карточкой, на тёмной подложке */}
                <div className="flex justify-end mb-2">
                  <button
                    onClick={handleClose}
                    className="w-8 h-8 rounded-full bg-white/90 text-gray-700 shadow flex items-center justify-center text-xl leading-none hover:bg-white"
                    aria-label="Close"
                  >
                    ×
                  </button>
                </div>
                {children}
              </div>
            </div>,
            document.body
          )}
      </>
    );

    return <>{node}</>;
  }
export default ResultsMain;
