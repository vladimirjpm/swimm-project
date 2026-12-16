// Единая точка генерации и разбора «чистых» URL приложения.
//
// Контракт путей (root-absolute, синхронен с серверным rewrite в
// server/Swimm.API/Program.cs и dev-rewrite в client/vite.config.js):
//
//   /                       → home.html
//   /results                → results_main.html (дефолтные результаты; ?cat= в query)
//   /competitions           → competitions.html (список)
//   /competitions/{id}      → results_main.html (соревнование; id = число | 'last')
//   /groups                 → groups.html (список)
//   /groups/{slug}          → groups.html (страница группы)
//   /groups/{slug}/results  → results_main.html (результаты ростера группы)
//   /swimmers/{id}          → swimmer.html
//   /clubs/{id}             → club.html
//   /my-media               → media.html
//   /my-favorites           → my-favorites.html (своё избранное, пометка «семья»)
//   /reminders              → reminders.html (напоминания о тренировках через Web Push)
//   /setup-profile          → setup-profile.html (три шага «Set up profile» + опрос)
//   /about                  → about.html
//   /season-best            → season-best.html (списки лучших в сезоне; всё в query)
//   /records                → records.html (рейтинг рекордов стран; дисциплина в query)
//   /records/compare        → records-compare.html — только переадресация на /records?tab=h2h
//                             (сравнение стран стало табом H2H, 18.11.2026)
//   /normatives             → normatives.html (таблица нормативов уровней; срез в query)
//   /help/{key}             → help.html (справка из src/content/help/{key}/{en,ru,he}.md)
//   /privacy                → help.html (политика приватности = справка с ключом privacy)
//   /terms                  → help.html (условия пользования = справка с ключом terms)
//
// ПРАВИЛО: в путь идёт только идентичность ресурса. Состояние вида
// (tab, filter, club, swim, eventId, cat, loadMode, themes) остаётся в query —
// его выставляют сами страницы через url.searchParams, routes.ts его не трогает.

const enc = encodeURIComponent;

/** Генераторы ссылок. Все возвращают root-absolute путь ('/…'). */
export const routes = {
  home: () => '/',
  about: () => '/about',
  /** Политика приватности (A10, В4): та же страница справки, текст — `src/content/help/privacy`. */
  privacy: () => '/privacy',
  /** Условия пользования (В4, A10): страница справки, текст — `src/content/help/terms`. */
  terms: () => '/terms',

  results: () => '/results',
  competition: (id: string | number) => `/competitions/${enc(String(id))}`,
  competitionsList: () => '/competitions',
  /**
   * Предстоящее соревнование (стартовый протокол, ещё не проходило — своей карточки в
   * `Competitions` у него нет). Отдельный сегмент `upcoming`, а НЕ `/competitions/{orgCompId}`:
   * `orgCompId` (id сайта федерации) и наш `Competitions.Id` — два разных пространства чисел,
   * `/competitions/{id}` молча открыл(а) бы чужое соревнование, если числа совпали (решение
   * С7б, docs/tasks/start-list-ui-sonnet.md). Адрес переживает импорт протокола: когда
   * соревнование появится в обычном списке, старая ссылка обязана продолжать работать.
   */
  competitionUpcoming: (orgCompId: string | number) => `/competitions/upcoming/${enc(String(orgCompId))}`,

  groupsList: () => '/groups',
  group: (slug: string) => `/groups/${enc(slug)}`,
  /**
   * Хаб результатов группы, таб — в query (`?tab=competitions|trainings`, 15.12.2026). Без
   * `tab` страница откроет Competitions и сама допишет его в адрес.
   */
  groupResults: (slug: string, tab?: 'competitions' | 'trainings') =>
    `/groups/${enc(slug)}/results${tab ? `?tab=${tab}` : ''}`,
  /**
   * Таблица времён ОДНОЙ тренировки группы (01.12.2026): хаб результатов, вкладка тренировок,
   * дата выбрана. `date` — `yyyy-MM-dd`; страница читает её через `trainingDayFromQuery`.
   */
  groupTrainingTimes: (slug: string, date: string) =>
    `/groups/${enc(slug)}/results?tab=trainings&date=${enc(date.slice(0, 10))}`,

  swimmer: (id: string | number) => `/swimmers/${enc(String(id))}`,

  club: (id: string | number) => `/clubs/${enc(String(id))}`,
  myMedia: () => '/my-media',
  myFavorites: () => '/my-favorites',
  /** Напоминания о тренировках: push на этом устройстве, время, устройства (docs/plans/web-push-reminders-plan.md). */
  reminders: () => '/reminders',
  /** «Set up profile»: три шага и опрос (docs/plans/profile-setup-plan.md). */
  setupProfile: () => '/setup-profile',

  /**
   * Страница справки: текст из `src/content/help/{key}/{en,ru,he}.md` (`content.ts`).
   * Отдельный раздел `/help/…`, а не `/groups/guide`: там путь занят слагами групп, и группа
   * со слагом «guide» перекрыла бы справку.
   */
  help: (key: string) => `/help/${enc(key)}`,
  /** Памятка «Нужна ли вам группа?» — ссылка со страницы групп. */
  helpGroups: () => '/help/groups',

  /**
   * Страница списков «лучшие в сезоне»: кто быстрее всех в связке возраст × пол ×
   * стиль × дистанция × бассейн за сезон. С неё же будут списки по возрасту, по стилю и т.д.
   *
   * Страница-заготовка: маршрут и разбор параметров работают, самих списков ещё нет.
   *
   * Единственный генератор, принимающий query: у списка нет идентичности в пути — адресом
   * его делает как раз набор фильтров, и держать их порознь значит завести второй контракт.
   * Пустые поля не пишем: `/season-best?season=2025` — законный адрес «весь сезон».
   * Голый `/season-best` (пункт топбара) тоже законен: сезон без параметра страница берёт
   * витринный с сервера.
   */
  seasonBest: (q: {
    /** Год НАЧАЛА сезона, как везде на публичной стороне (2025 → «2025/26»). */
    season?: number | null;
    /** Возраст В СЕЗОНЕ (SeasonMath.AgeInSeason), а не на дату заплыва. */
    age?: number | null;
    gender?: string | null;
    /** Ключ стиля как на клиенте: freestyle / breaststroke / individual_medley… */
    stroke?: string | null;
    /** Дистанция без «m»: «50», «100». */
    distance?: string | null;
    /** «25m» / «50m» — времена разных бассейнов несравнимы, поэтому это часть адреса. */
    poolType?: string | null;
    /** Верхняя граница возраста; у витрины задана только для хвоста «21+». */
    ageTo?: number | null;
    /** Возрастная группа мастерского протокола («25-29»); задана ⇒ срез мастерский. */
    ageGroup?: string | null;
    /** Клуб среза (`club_id`). Ссылки со страницы спортсмена его не задают — он появляется,
     *  когда срез уже сузили на самой странице. */
    clubId?: number | null;
    /** true — «по одному лучшему заплыву на пловца». */
    bestPerSwimmer?: boolean;
    /** Кого подсветить в списке; на выбор самого списка не влияет. */
    swimmerId?: number | null;
  } = {}) => {
    const params = new URLSearchParams();
    if (q.season != null) params.set('season', String(q.season));
    if (q.age != null) params.set('age', String(q.age));
    if (q.ageTo != null) params.set('age_to', String(q.ageTo));
    if (q.ageGroup) params.set('age_group', q.ageGroup);
    if (q.gender) params.set('gender', q.gender);
    if (q.stroke) params.set('stroke', q.stroke);
    if (q.distance) params.set('distance', String(q.distance).replace(/m$/i, ''));
    if (q.poolType) params.set('pool', q.poolType);
    if (q.clubId != null) params.set('club', String(q.clubId));
    if (q.bestPerSwimmer) params.set('best', 'true');
    if (q.swimmerId != null) params.set('swimmer', String(q.swimmerId));
    const query = params.toString();
    return query ? `/season-best?${query}` : '/season-best';
  },

  /**
   * Страница `/records` — рейтинг национальных рекордов: кто из стран быстрее в одной
   * дисциплине и насколько отстаёт от мирового (этап 11.2.2).
   *
   * Всё в query по той же причине, что у `/season-best` и `/h2h`: идентичности в пути у
   * рейтинга нет — адресом его делает дисциплина. Категория в адрес не пишется вовсе:
   * у других стран, кроме `open`, рекордов не бывает (решение Влада 29.07.2026).
   */
  records: (q: {
    /** Ключ стиля как на клиенте: freestyle / backstroke / individual_medley… */
    stroke?: string | null;
    /** Дистанция как в справочнике: «50m», «4X100m». */
    distance?: string | null;
    gender?: string | null;
    /** «25m» / «50m» — времена разных бассейнов несравнимы. */
    poolType?: string | null;
    /** Какую страну подсветить; на состав рейтинга не влияет. */
    highlight?: string | null;
    /**
     * Таб страницы: `world` — мировые рекорды, `masters` — мастерсы Израиля против мировых
     * по полосам. Рейтинг стран — таб по умолчанию, в адрес не пишется.
     */
    tab?: RecordsTab | null;
    /** Возрастная группа мастерсов («35-39»), только для таба `masters`. */
    ageGroup?: string | null;
    /**
     * Стороны таба `h2h` — сравнения двух стран (alpha-3). У этого таба `gender` и
     * `poolType` значат разрез сравнения, и пусто там — «все» (Both pools / All).
     */
    a?: string | null;
    b?: string | null;
    /**
     * Регион таба `world` (9.9): alpha-3 страны — её национальные рекорды против мировых;
     * пусто — сами мировые рекорды.
     */
    region?: string | null;
  } = {}) => {
    const params = new URLSearchParams();
    if (q.tab && q.tab !== 'countries') params.set('tab', q.tab);
    if (q.stroke) params.set('stroke', q.stroke);
    if (q.distance) params.set('distance', q.distance);
    if (q.gender) params.set('gender', q.gender);
    if (q.poolType) params.set('pool', q.poolType);
    if (q.highlight) params.set('country', q.highlight);
    if (q.ageGroup) params.set('age', q.ageGroup);
    if (q.region) params.set('region', q.region);
    if (q.a) params.set('a', q.a);
    if (q.b) params.set('b', q.b);
    const query = params.toString();
    return query ? `/records?${query}` : '/records';
  },

  /**
   * Страница `/normatives` — таблица нормативов уровней (MSMK … 3y) по дистанциям одного стиля.
   * Те же данные, что в попапе «Normative Info» таблицы результатов. Идентичности в пути нет:
   * срез (стиль, бассейн, мастерсы и их полоса) — в query, голый `/normatives` законен.
   */
  normatives: (q: { stroke?: string | null; poolType?: string | null;
    masters?: boolean; ageGroup?: string | null } = {}) => {
    const params = new URLSearchParams();
    if (q.masters) params.set('kind', 'masters');
    if (q.stroke) params.set('stroke', q.stroke);
    if (q.poolType) params.set('pool', q.poolType);
    if (q.masters && q.ageGroup) params.set('age', q.ageGroup);
    const query = params.toString();
    return query ? `/normatives?${query}` : '/normatives';
  },

  /**
   * Сравнение ДВУХ СТРАН по рекордам (этап 11.3.2) — таб H2H страницы `/records`
   * (`?tab=h2h`, просьба Влада 18.11.2026). Раньше это была отдельная страница
   * `/records/compare`; тот адрес остался и только переадресует сюда, чтобы старые ссылки
   * не сломались.
   *
   * Пара стран — в query по той же причине, что пара пловцов в `/h2h`: «ещё никто не
   * выбран» — законное состояние, и в пути оно потребовало бы второго формата.
   */
  recordsCompare: (q: { a?: string | null; b?: string | null;
    poolType?: string | null; gender?: string | null } = {}): string =>
    routes.records({ tab: 'h2h', a: q.a, b: q.b, poolType: q.poolType, gender: q.gender }),

  /**
   * Страница head-to-head: сравнение ДВУХ пловцов бок о бок (`docs/plans/h2h-page-plan.md`).
   * Тот же экран, что таб `?tab=h2h` страницы пловца, но выбираются оба.
   *
   * Всё в query по той же причине, что у `/season-best`: идентичности в пути у сравнения
   * нет — адресом его делает пара, а «ещё никто не выбран» тоже законный адрес (`/h2h`),
   * и в пути он потребовал бы второго формата.
   */
  h2h: (q: { a?: number | null; b?: number | null; season?: number | null | 'all' } = {}) => {
    const params = new URLSearchParams();
    if (q.a != null) params.set(H2H_PARAM.a, String(q.a));
    if (q.b != null) params.set(H2H_PARAM.b, String(q.b));
    // `season=all` — режим карьеры; отсутствие параметра означает «сезон ещё не выбран»,
    // и это РАЗНЫЕ состояния (то же различие, что у карусели страницы пловца).
    if (q.season != null) params.set('season', q.season === 'all' ? 'all' : String(q.season));
    const query = params.toString();
    return query ? `/h2h?${query}` : '/h2h';
  },

  /**
   * Протокол соревнования, открытый на заплывах ОДНОГО пловца (таб Swims).
   *
   * Единственный генератор этого адреса: раньше его собирали строкой в трёх местах (строка
   * заплыва на странице пловца, строка соревнования в Season, ряд H2H) — и все три вели в
   * пустую таблицу. Причина: `?swimmerId=`/`?resultId=` никто не читал, а дефолтный срез
   * Swims — freestyle · 50m + Top 10, то есть чужая дисциплина. Теперь параметр применяется
   * фильтром (`FilterSelected.swimmer_id`, точный матчинг с эстафетами по составу ног), а
   * `?swim=` подсвечивает и прокручивает нужную строку — тот же ключ, что у диплинка
   * из Overview/Records.
   */
  competitionSwims: (
    competitionId: string | number,
    q: { swimmerId?: number | null; resultId?: number | null; eventId?: number | null } = {},
  ) => {
    const params = new URLSearchParams({ tab: 'swims' });
    if (q.swimmerId != null) params.set('swimmerId', String(q.swimmerId));
    if (q.resultId != null) params.set('swim', String(q.resultId));
    // Многодневка хранится как НЕСКОЛЬКО `Competitions` под общим `CompetitionEvent`, и
    // `competitionId` это ОДИН ДЕНЬ. Ссылка «открыть этот старт» обязана вести на весь
    // турнир: строка сезона у пловца считает 12 заплывов по всем дням, а день показывал
    // два, и это читалось как потерянные строки (поймано 03.09.2026 на Горбенко,
    // чемпионат 25–27 мая). Заплыв (`resultId`) — исключение: он в конкретном дне, и
    // адрес дня точнее.
    if (q.eventId != null && q.resultId == null) {
      params.set('eventId', String(q.eventId));
      return `${routes.results()}?${params.toString()}`;
    }
    return `${routes.competition(competitionId)}?${params.toString()}`;
  },
};

/**
 * Имена сторон сравнения в адресе — ОДНИ на всё h2h: страницу (`/h2h?h2h_a=&h2h_b=`), таб
 * страницы пловца (`?tab=h2h&h2h_b=`, левый там хозяин профиля) и запрос к API
 * (`compare?h2h_b=`). Раньше их было три штуки на одно и то же — `a`/`b` на странице,
 * `rival` в табе, `rivalId` в API (решение Влада 03.09.2026).
 *
 * Префикс не украшение: `a` и `b` в общем адресном пространстве витрины ничего не значат,
 * а рядом с `?tab=h2h&season=` читаются как случайные буквы.
 */
export const H2H_PARAM = { a: 'h2h_a', b: 'h2h_b' } as const;

/**
 * Прежние имена — их принимаем на чтение: ссылки с `?a=&b=` и `?rival=` уже разосланы, а
 * редиректов у витрины нет (то же решение, что с легаси `?group=`/`?swimmer=`).
 */
const H2H_PARAM_LEGACY = { a: 'a', b: 'b' } as const;

/**
 * Адрес страницы `/h2h`, разобранный из query. Живёт рядом с генератором намеренно: писать
 * и читать один адрес в разных местах значит завести два контракта.
 *
 * Мусор даёт null, а не бросает: это витрина, а не форма. `a === b` тоже даёт null во
 * втором слоте — сравнение с самим собой не значит ничего.
 */
export interface H2HQuery {
  /** Левый пловец; null — слот пуст. */
  a: number | null;
  /** Правый пловец; null — слот пуст. */
  b: number | null;
  /** Год начала сезона; null — «за карьеру» (`season=all`); undefined — не задан. */
  season: number | null | undefined;
}

export function parseH2HQuery(search = window.location.search): H2HQuery {
  const params = new URLSearchParams(search);
  const id = (key: string): number | null => {
    const raw = params.get(key);
    const n = raw != null ? Number(raw) : NaN;
    return Number.isFinite(n) && n > 0 ? n : null;
  };

  const a = id(H2H_PARAM.a) ?? id(H2H_PARAM_LEGACY.a);
  const b = id(H2H_PARAM.b) ?? id(H2H_PARAM_LEGACY.b);
  const rawSeason = params.get('season');
  const season = rawSeason == null
    ? undefined
    : rawSeason === 'all'
      ? null
      : (Number.isFinite(Number(rawSeason)) && Number(rawSeason) > 0 ? Number(rawSeason) : undefined);

  return { a, b: b != null && b === a ? null : b, season };
}

/**
 * Фильтр страницы `/season-best`, разобранный из query. Живёт рядом с генератором
 * <c>routes.seasonBest</c> намеренно: писать и читать один адрес в разных местах значит
 * завести два контракта, которые разъедутся на первом же переименовании параметра.
 *
 * Мусор и отсутствующие значения дают null, а не бросают: это витрина, а не форма.
 * `season` без значения — тоже null, страница решает сама, что показывать по умолчанию.
 */
export interface SeasonBestQuery {
  season: number | null;
  age: number | null;
  /** Верх диапазона возраста; у витрины это хвост «21+» (age=21, age_to=99). */
  ageTo: number | null;
  /** Возрастная группа мастерского протокола; задана ⇒ страница показывает мастерский срез. */
  ageGroup: string | null;
  gender: 'male' | 'female' | null;
  stroke: string | null;
  distance: string | null;
  poolType: string | null;
  /** Клуб среза — id, а не имя: страница фильтрует по `club_id`. */
  clubId: number | null;
  /** true — «по одному лучшему заплыву на пловца» (`?best=true`). */
  bestPerSwimmer: boolean;
  swimmerId: number | null;
}

export function parseSeasonBestQuery(search: string = window.location.search): SeasonBestQuery {
  const p = new URLSearchParams(search);
  const num = (key: string) => {
    const n = Number(p.get(key));
    return Number.isFinite(n) && n > 0 ? n : null;
  };
  const gender = (p.get('gender') ?? '').toLowerCase();

  return {
    season: num('season'),
    age: num('age'),
    ageTo: num('age_to'),
    ageGroup: p.get('age_group') || null,
    gender: gender === 'male' || gender === 'female' ? gender : null,
    stroke: p.get('stroke') || null,
    distance: p.get('distance') || null,
    poolType: p.get('pool') || null,
    // Клуб и режим строк страница в адрес ПИСАЛА, но не читала — присланная ссылка
    // открывалась без выбранного клуба. Читаем оба (2026-08-26).
    clubId: num('club'),
    bestPerSwimmer: p.get('best') === 'true',
    swimmerId: num('swimmer'),
  };
}

/**
 * Фильтр страницы `/records`, разобранный из query. Живёт рядом с генератором
 * `routes.records` по тому же правилу, что `parseSeasonBestQuery`: писать и читать один
 * адрес в разных местах значит завести два контракта.
 *
 * Дефолтов здесь НЕТ — страница решает сама, что показать, когда дисциплина не задана.
 * Иначе «пользователь выбрал 50 вольным» и «мы подставили 50 вольным» стали бы одним и тем
 * же состоянием, и первое же изменение дефолта переписало бы чужие ссылки.
 */
/**
 * Табы страницы `/records`. `countries` — рейтинг стран, он же вид по умолчанию; `h2h` —
 * сравнение двух стран (бывшая страница `/records/compare`).
 */
export type RecordsTab = 'countries' | 'world' | 'masters' | 'junior' | 'h2h';

const RECORDS_TABS: readonly RecordsTab[] = ['countries', 'world', 'masters', 'junior', 'h2h'];

/** Пол дисциплины справочника рекордов: mixed — смешанная эстафета (Э2, records-relays-plan). */
export type RecordGender = 'male' | 'female' | 'mixed';
const isRecordGender = (g: string | null): g is RecordGender =>
  g === 'male' || g === 'female' || g === 'mixed';

export interface RecordsQuery {
  /** Незнакомое значение в адресе даёт `countries`, а не пустую страницу. */
  tab: RecordsTab;
  stroke: string | null;
  /** Как в справочнике: «50m», «4X100m» (заглавная X у эстафет — форма базы). */
  distance: string | null;
  gender: RecordGender | null;
  poolType: '25m' | '50m' | null;
  /** Страна для подсветки строки (alpha-3). */
  highlight: string | null;
  /** Возрастная группа мастерсов «35-39» (`?age=`); незнакомая форма — null. */
  ageGroup: string | null;
  /** Регион таба `world` (`?region=`, alpha-3); null — мировые рекорды. */
  region: string | null;
}

export function parseRecordsQuery(search: string = window.location.search): RecordsQuery {
  const p = new URLSearchParams(search);
  const gender = (p.get('gender') ?? '').toLowerCase();
  const pool = (p.get('pool') ?? '').toLowerCase();
  const distance = (p.get('distance') ?? '').trim();

  const tab = (p.get('tab') ?? '').trim().toLowerCase() as RecordsTab;

  return {
    tab: RECORDS_TABS.includes(tab) ? tab : 'countries',
    stroke: (p.get('stroke') || '').trim().toLowerCase() || null,
    // Форма справочника: «4x50m» из чужой ссылки обязан найтись как «4X50m» (то же
    // приведение, что в серверном RecordRankingQuery.Create).
    distance: distance ? distance.toLowerCase().replace(/x/g, 'X') : null,
    gender: isRecordGender(gender) ? gender : null,
    poolType: pool === '25m' || pool === '50m' ? pool : null,
    highlight: (p.get('country') || '').trim().toUpperCase() || null,
    ageGroup: /^\d{2,3}-\d{2,3}$/.test((p.get('age') ?? '').trim()) ? p.get('age')!.trim() : null,
    // Только форма alpha-3: «world» и прочее — это и есть мировые рекорды (дефолт).
    region: /^[A-Za-z]{3}$/.test((p.get('region') ?? '').trim()) ? p.get('region')!.trim().toUpperCase() : null,
  };
}

/** Срез страницы `/normatives` из query; дефолтов нет — их выбирает страница. */
export interface NormativesQuery {
  stroke: string | null;
  poolType: '25m' | '50m' | null;
  masters: boolean;
  /** Возрастная полоса мастерсов «35-39» (`?age=`). */
  ageGroup: string | null;
}

export function parseNormativesQuery(search: string = window.location.search): NormativesQuery {
  const p = new URLSearchParams(search);
  const pool = (p.get('pool') ?? '').toLowerCase();
  const age = (p.get('age') ?? '').trim();
  return {
    stroke: (p.get('stroke') || '').trim().toLowerCase() || null,
    poolType: pool === '25m' || pool === '50m' ? pool : null,
    masters: (p.get('kind') ?? '').toLowerCase() === 'masters',
    ageGroup: /^\d{2,3}-\d{2,3}$/.test(age) ? age : null,
  };
}

/**
 * Пара стран и разрез таба H2H страницы `/records` (`?tab=h2h`), разобранные из query. Живёт рядом с
 * генератором по тому же правилу, что остальные разборы.
 *
 * `a === b` даёт null во втором слоте — сравнение страны с самой собой не значит ничего
 * (то же решение, что у `parseH2HQuery`).
 */
export interface RecordsCompareQuery {
  a: string | null;
  b: string | null;
  poolType: '25m' | '50m' | null;
  gender: RecordGender | null;
}

export function parseRecordsCompareQuery(search: string = window.location.search): RecordsCompareQuery {
  const p = new URLSearchParams(search);
  const code = (key: string) => {
    const raw = (p.get(key) || '').trim().toUpperCase();
    return /^[A-Z]{3}$/.test(raw) ? raw : null;
  };
  const pool = (p.get('pool') ?? '').toLowerCase();
  const gender = (p.get('gender') ?? '').toLowerCase();

  const a = code('a');
  const b = code('b');

  return {
    a,
    b: b != null && b === a ? null : b,
    poolType: pool === '25m' || pool === '50m' ? pool : null,
    gender: isRecordGender(gender) ? gender : null,
  };
}

/** Идентичность, вытащенная из текущего pathname (без query/hash). */
export interface RouteIdentity {
  /** Слаг группы: и для /groups/{slug}, и для /groups/{slug}/results. */
  groupSlug: string | null;
  /** true только для /groups/{slug}/results (режим результатов ростера). */
  groupResults: boolean;
  /** id соревнования из /competitions/{id} ('last' допустим). */
  competitionId: string | null;
  /** orgCompId (id сайта федерации) из /competitions/upcoming/{orgCompId} — соревнование
   *  ещё не проходило, своей строки в Competitions нет (решение С7б). */
  upcomingOrgCompId: number | null;
  /** id пловца из /swimmers/{id}. */
  swimmerId: number | null;
  /** id клуба из /clubs/{id}. */
  clubId: number | null;
  /** Ключ справки из /help/{key} (без раздела: `groups`, а не `help/groups`). */
  helpKey: string | null;
}

/**
 * Разбор идентичности из pathname. Терпим к dev-префиксу /swimm-project и к
 * старому виду с .html (?group=/…) — старьё возвращает null-поля, чтобы вызывающий
 * код мог упасть на legacy-чтение из query во время переходного периода.
 */
export function parseRoute(pathname: string = window.location.pathname): RouteIdentity {
  // Снимаем возможный dev-префикс и завершающий слэш, нормализуем.
  const path = pathname.replace(/^\/swimm-project/, '').replace(/\/+$/, '') || '/';
  const seg = path.split('/').filter(Boolean); // ['groups','slug','results']

  const id: RouteIdentity = {
    groupSlug: null,
    groupResults: false,
    competitionId: null,
    upcomingOrgCompId: null,
    swimmerId: null,
    clubId: null,
    helpKey: null,
  };

  if (seg[0] === 'groups' && seg[1]) {
    id.groupSlug = decodeURIComponent(seg[1]);
    id.groupResults = seg[2] === 'results';
  } else if (seg[0] === 'competitions' && seg[1] === 'upcoming' && seg[2]) {
    const n = Number(decodeURIComponent(seg[2]));
    id.upcomingOrgCompId = Number.isFinite(n) && n > 0 ? n : null;
  } else if (seg[0] === 'competitions' && seg[1]) {
    id.competitionId = decodeURIComponent(seg[1]);
  } else if (seg[0] === 'swimmers' && seg[1]) {
    const n = Number(decodeURIComponent(seg[1]));
    id.swimmerId = Number.isFinite(n) && n > 0 ? n : null;
  } else if (seg[0] === 'clubs' && seg[1]) {
    const n = Number(decodeURIComponent(seg[1]));
    id.clubId = Number.isFinite(n) && n > 0 ? n : null;
  } else if (seg[0] === 'terms') {
    id.helpKey = 'terms';
  } else if (seg[0] === 'privacy') {
    id.helpKey = 'privacy';
  } else if (seg[0] === 'help' && seg[1]) {
    id.helpKey = decodeURIComponent(seg[1]);
  }

  return id;
}

/**
 * `?date=yyyy-MM-dd` страницы тренировок группы → `dd/MM/yyyy` — в этом виде дата лежит в строках
 * тренировок и в фильтре Date. Параметра нет или он не дата — `null` (показываем все тренировки).
 */
export function trainingDayFromQuery(search: string): string | null {
  const m = /^(\d{4})-(\d{2})-(\d{2})$/.exec(new URLSearchParams(search).get('date') ?? '');
  return m ? `${m[3]}/${m[2]}/${m[1]}` : null;
}
