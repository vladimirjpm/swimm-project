import React from 'react';
import { parseRoute, routes } from '../../../utils/routes';
import {
  resolveCategoryKey,
  ResultsCategory,
} from '../../../utils/constants/results-categories';
import {
  CompetitionSource,
  findSourceFromUrl,
} from '../../../utils/helpers/competition-source';
import { COUNTRY_ALL, getCountry } from '../../../utils/country-filter';
import { fetchCompetitionSources } from './use-competition-list';

// Компонент может монтироваться несколько раз — грузить данные
// по URL-параметрам должен только один инстанс.
let urlLoadTriggered = false;

interface UrlInitArgs {
  loaded: boolean;
  sources: CompetitionSource[];
  cat: string;
  setCat: (cat: string) => void;
  setSeason: (season: number | 'all' | null) => void;
  setSeasonTouched: (touched: boolean) => void;
  categoriesLoaded: boolean;
  allCategories: ResultsCategory[];
  requestSource: (src: CompetitionSource) => void;
  loadDirect: (sourceParams: Record<string, string>) => void;
}

/**
 * Состояние селектора из адреса — один раз, когда пришёл список соревнований:
 * `?season=`, таб категории (`?category=`, легаси `?cat=`) и источник
 * (`/competitions/{id|last}`, легаси `?competitionId=`, `?eventId=`).
 */
export const useUrlInit = ({
  loaded,
  sources,
  cat,
  setCat,
  setSeason,
  setSeasonTouched,
  categoriesLoaded,
  allCategories,
  requestSource,
  loadDirect,
}: UrlInitArgs) => {
  // Инициализация из URL: ?category= (легаси ?cat=) активирует таб;
  // ?competitionId=<id|last> / ?eventId=<id> грузит соревнование сразу.
  const initializedRef = React.useRef(false);
  // Поиск среди всех стран асинхронный: к его ответу гейт ленивого Swims мог открыться,
  // и нужен requestSource последнего рендера, а не того, где поиск начался.
  const requestSourceRef = React.useRef(requestSource);
  requestSourceRef.current = requestSource;
  React.useEffect(() => {
    if (!loaded || initializedRef.current) return;
    initializedRef.current = true;

    const params = new URLSearchParams(window.location.search);
    const seasonRaw = params.get('season');
    if (seasonRaw === 'all') {
      setSeason('all');
      setSeasonTouched(true);
    } else if (Number(seasonRaw)) {
      setSeason(Number(seasonRaw));
      setSeasonTouched(true);
    }

    const competitionId = parseRoute().competitionId ?? params.get('competitionId');
    const eventId = params.get('eventId');

    const fromUrl = { competitionId, eventId };

    const open = (target: CompetitionSource) => {
      // Адрес дня многодневки → адрес события: дальше страница живёт как выбранное событие
      // (обновление, «поделиться», Change), прочие параметры (tab, swim, swimmerId) — как были.
      if (target.kind === 'event' && !eventId && competitionId !== 'last') {
        const query = new URLSearchParams(window.location.search);
        query.delete('competitionId');
        query.set('eventId', String(target.id));
        window.history.replaceState(null, '', `${routes.results()}?${query.toString()}`);
      }
      // Ленивый Swims: на старте дефолт — таб Overview, поэтому обычно праймим шапку
      // и откладываем результаты (эффект дотягивания сработает по гейту).
      requestSourceRef.current(target);
    };

    // Ссылка главнее фильтра страны: соревнования нет в списке страны — ищем среди всех
    // (24.12.2026: российские старты по ссылке открывались без шапки, со списком выбора).
    // Нет и там — грузим по id напрямую.
    const openOutsideList = async () => {
      const all = getCountry() === COUNTRY_ALL ? [] : await fetchCompetitionSources(COUNTRY_ALL);
      const target = findSourceFromUrl(all, fromUrl);
      if (target) open(target);
      else loadDirect(eventId ? { eventId } : { competitionId: competitionId! });
    };

    const target = findSourceFromUrl(sources, fromUrl);
    if (target) setCat(target.category ?? 'all');
    if (target || competitionId || eventId) {
      if (!urlLoadTriggered) {
        urlLoadTriggered = true;
        if (target) open(target);
        else void openOutsideList();
      }
      return;
    }

    // resolveCategoryKey сводит неизвестные ключи к 'all' — кастомные категории из БД
    // (result-maccabiah и т.п.) пропускаем как есть: их таб появится после /api/categories,
    // а мусорный ключ сбросит валидация ниже.
    const rawCat = params.get('category') ?? params.get('cat');
    const staticKey = resolveCategoryKey(rawCat);
    setCat(staticKey === 'all' && rawCat && rawCat !== 'all' ? rawCat : staticKey);
  // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [loaded, sources]);

  // Ключ из URL, которого нет ни среди статичных, ни среди кастомных категорий → 'all'.
  React.useEffect(() => {
    if (!categoriesLoaded) return;
    if (cat !== 'all' && !allCategories.some((c) => c.key === cat)) setCat('all');
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [categoriesLoaded, allCategories]);
};
