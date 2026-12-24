import { Result } from '../../../utils/interfaces/results';
import { NormativeLevelInfo } from '../../../utils/interfaces/normative-level-info';
import { FilterSelected } from '../../../utils/interfaces/filter-selected';
import { RecordMark } from '../../../utils/helpers/helper-normative';

export interface ResultsTableRowProps {
  res: Result;
  index: number;
  showClub: boolean;
  showEvent: boolean;
  showDate: boolean;
  /** Название соревнования рядом с датой — только если загружено больше одного соревнования */
  showCompetition: boolean;
  showAge: boolean;
  showPoolType: boolean;
  hasInternationalPoints: boolean;
  clubPoints?: number;
  levelInfo: NormativeLevelInfo;
  updateFilter: (filter: Partial<FilterSelected>) => void;
  isMastersResult?: boolean;
  isAwardSource?: boolean;
  isRecordHolder?: boolean;
  isRecordTime?: boolean;
  /**
   * Класс рекорда, который пловец ДЕРЖИТ / который побит ЭТИМ временем: национальный,
   * возрастной или мастерский. Класс приходит из поиска (`Helper.recordMarkFor*`), а не
   * выводится из «мастерский ли источник»: взрослый вне мастерса держит открытый рекорд
   * страны, и догадка помечала его возрастным — то есть никаким.
   */
  recordHolderMark?: RecordMark | null;
  recordTimeMark?: RecordMark | null;
  /**
   * Время — лучшее в стране за сезон на своей ступени (пол × возраст в сезоне × дисциплина
   * × бассейн). Считается в `results-table.tsx` по сезонной таблице `SeasonBestTable`;
   * это НЕ рекорд, поэтому и бейдж свой (`UI_SeasonBestBadge`).
   */
  isSeasonBestTime?: boolean;
  /** Пловец является primary-фаворитом текущего пользователя */
  isPrimaryFavorite?: boolean;
  /** Пловец в избранном (не обязательно primary) */
  isFavorite?: boolean;
  /** Избранный пловец с пометкой «семья» — сердечко золотое (family-favorites-plan.md). */
  isFamily?: boolean;
  /** Колбэк для переключения избранного/primary */
  onToggleFavorite?: (swimmerId: number) => void;
  onTogglePrimary?: (swimmerId: number) => void;
  /** Лимит избранного выбран: пустое сердечко погашено, это подсказка к нему (см. `UI_FavoriteControls`). */
  favoriteBlockedHint?: string | null;
  /** Мобильный вид: развёрнута ли нижняя строка (level/pts/date) */
  isExpanded?: boolean;
  /** Мобильный вид: переключить развёрнутость нижней строки */
  onToggleExpand?: () => void;
  /** Режим «добавить видео» включён и строка проходит условия (п.4 таска) — рендерим кнопку
   *  (десктоп — в колонке ADD VIDEO справа, мобайл — полосой внизу карточки). */
  onAddVideo?: () => void;
  /** Десктоп: колонка ADD VIDEO зарезервирована (пользователь может добавлять медиа).
   *  Должна совпадать с тем же флагом у шапки — сетка у них общая. */
  showAddVideo?: boolean;
}

/** Флаги видимости колонок таблицы результатов. */
export interface ResultsGridFlags {
  showClub: boolean;
  showEvent: boolean;
  showPoolType: boolean;
  showDate: boolean;
  hasInternationalPoints: boolean;
  /** Колонка ADD VIDEO справа — только тем, кто может добавлять медиа. */
  showAddVideo?: boolean;
}

/** Ширина колонки ADD VIDEO: под кнопку-переключатель в шапке («Video» / «Done»).
 *  Уже нельзя — подпись не влезет; шире не надо — колонку оплачивает имя пловца (1fr),
 *  и на узком десктопе с панелью фильтров оно схлопывается. */
export const ADD_VIDEO_COL_WIDTH = '76px';

/**
 * Единый gridTemplateColumns для хедера И строк результатов (как в прототипе).
 * Порядок: FAV · POS · SWIMMER · [CLUB] · [STYLE] · TIME · LEVEL · [PTS] · [ADD VIDEO].
 * ADD VIDEO стоит последней и далеко от сердечка намеренно: раньше кнопка жила под ним
 * в колонке FAV, и промах попадал в избранное. Колонка зарезервирована всегда, когда
 * пользователь может добавлять медиа (а не только в режиме) — иначе таблица прыгает
 * при переключении режима.
 * Иконка клуба — отдельной колонкой после имени; название клуба остаётся текстом
 * под именем. FAV — ведущая колонка сердечка/звезды (всегда зарезервирована для
 * выравнивания, пустая для неавторизованных). Хедер и строки ОБЯЗАНЫ рендерить
 * ячейки в этом же порядке с теми же условиями.
 */
export function buildResultsGridTemplate(f: ResultsGridFlags): string {
  // Детали теперь попапом → таблица во всю ширину, поэтому фикс-ширины (как в
  // прототипе). Порядок: FAV · POS · SWIMMER · [CLUB] · [STYLE] · TIME · LEVEL · [PTS].
  const cols: string[] = ['28px', '60px', 'minmax(0,1fr)'];        // FAV, POS, SWIMMER
  if (f.showClub) cols.push('44px');                               // CLUB (иконка)
  if (f.showEvent || f.showPoolType) cols.push('96px');            // STYLE (иконка)
  cols.push('112px');                                              // TIME
  cols.push('96px');                                               // LEVEL (gauge)
  if (f.hasInternationalPoints) cols.push('64px');                 // PTS
  if (f.showAddVideo) cols.push(ADD_VIDEO_COL_WIDTH);              // ADD VIDEO
  return cols.join(' ');
}
