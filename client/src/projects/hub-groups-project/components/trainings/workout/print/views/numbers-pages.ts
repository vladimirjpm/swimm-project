import { toSheetModel } from '../print-sheet-model';
import type { SheetCube, SheetDir, SheetLine, SheetModel, SheetTimeKind, WorkoutPrintSource } from '../print-types';
import { formatMeters } from '../../workout-totals';

/**
 * Листы «листа кубов» — видов `numbers`, `numbers-two-sides` (хендофф дизайнера 27.11.2026, вторая
 * версия; docs/plans/workout-print-plan.md §4.3) и `numbers-main-apart` (хендофф 30.11.2026). Чистые
 * функции без DOM; тесты — `numbers-pages.test.mjs`.
 */

export interface TwoSidesSplit {
  /** Лицо: сеты до первого главного. */
  front: SheetCube[];
  /** Оборот: первый главный и всё после него. */
  back: SheetCube[];
  /** Номер первого главного — в полосе «Next ④ Main set … page 2». */
  mainNo: number;
}

/**
 * Деление по ПЕРВОМУ главному — только галочка `main`, без эвристик (решение Влада 27.11).
 * Главного нет или он первый — делить нечего: null, вид `numbers-two-sides` недоступен.
 */
export function splitTwoSides(cubes: SheetCube[]): TwoSidesSplit | null {
  const i = cubes.findIndex((c) => c.main);
  if (i <= 0) return null;
  return { front: cubes.slice(0, i), back: cubes.slice(i), mainNo: cubes[i].no };
}

/** Часть подписи внизу листа: «R = מנוחה», «@ = יציאה» (знак — моноширинным, как времена). */
export interface LegendPart {
  sign: 'R' | '@';
  word: string;
}

const LEGEND_WORDS: Record<SheetDir, Record<SheetTimeKind, string>> = {
  rtl: { rest: 'מנוחה', 'send-off': 'יציאה' },
  ltr: { rest: 'rest', 'send-off': 'send-off' },
};

/**
 * Подпись внизу листа (хендофф 27.11 §3, §10; Влад 27.11: «напиши внизу не крупно, что R = מנוחה»):
 * `R = …` — если на ЭТОМ листе есть время отдыха, `@ = …` — если есть время выхода; в таком порядке.
 * Язык — по направлению листа. Времён нет — подписи нет (пустой список).
 */
export function legendParts(cubes: SheetCube[], dir: SheetDir): LegendPart[] {
  const kinds = new Set(cubes.flatMap((c) => c.lines.map((l) => l.timeKind)));
  const parts: LegendPart[] = [];
  if (kinds.has('rest')) parts.push({ sign: 'R', word: LEGEND_WORDS[dir].rest });
  if (kinds.has('send-off')) parts.push({ sign: '@', word: LEGEND_WORDS[dir]['send-off'] });
  return parts;
}

/**
 * Заглушка вида `main-apart` на месте группы подряд идущих главных сетов (хендофф 30.11 §3): номера,
 * слово главного, сумма метров группы и большая стрелка «page 2». Строк с дистанциями в ней нет.
 */
export interface MainStub {
  kind: 'stub';
  /** Номера главных сетов группы (кружки вплотную). */
  nos: number[];
  /** Слово главного сета в рамке — из названия ПЕРВОГО сета группы («מרכזי» / «Main»). */
  word: string;
  meters: number;
  /** «1700 m»; пусто — метров нет. */
  metersLabel: string | null;
}

/** Что стоит на листе по порядку: куб сета или заглушка главных. */
export type NumbersPageItem = { kind: 'cube'; cube: SheetCube } | MainStub;

/** Один лист кубов = одна напечатанная страница. */
export interface NumbersPage {
  /** Ключ листа и его копии замера: 'numbers', 'front', 'back', 'apart-1', 'apart-2'. */
  key: string;
  /** Настоящие кубы листа (без заглушек): по ним собирается подпись внизу. */
  cubes: SheetCube[];
  /** Что рисует лист по порядку: кубы и (в `main-apart`) заглушки. */
  items: NumbersPageItem[];
  /** Метка страницы в шапке: «1 / 2»; null — лист один. */
  pageMark: string | null;
  /** Полоса внизу «Next ④ Main set … page 2» — номер главного; null — полосы нет. */
  nextMainNo: number | null;
  /**
   * Полоса возврата «← page 1 … Next ④» внизу второго листа `main-apart`: номер первого обычного сета
   * после последнего главного; null — полосы нет.
   */
  backNextNo: number | null;
  /** Заметка тренера — только на первом листе. */
  note: string | null;
  /** Подпись про «R» и «@» — своя у каждого листа. */
  legend: LegendPart[];
}

export type NumbersViewKind = 'numbers' | 'numbers-two-sides' | 'numbers-main-apart';

/**
 * Вид `numbers-main-apart` доступен (хендофф 30.11 §1): в версии уровня есть и главный сет, и обычный.
 * `cubes` — уже кубы уровня: сет, которого уровень не плывёт, сюда не попал.
 */
export function mainApartAvailable(cubes: SheetCube[]): boolean {
  return cubes.some((c) => c.main) && cubes.some((c) => !c.main);
}

/** `available` видов main-apart (`numbers-`, `blocks-`, `columns-`): одно правило на всех, считается по кубам уровня. */
export const mainApartViewAvailable = (source: WorkoutPrintSource): boolean => mainApartAvailable(toSheetModel(source).cubes);

/** Заглушка на группу подряд идущих главных кубов `run`: метры — сумма сетов (повторы уже в `meters`). */
export function mainStub(run: SheetCube[]): MainStub {
  const meters = run.reduce((sum, c) => sum + c.meters, 0);
  return {
    kind: 'stub',
    nos: run.map((c) => c.no),
    word: run[0].mainWord ?? 'Main',
    meters,
    metersLabel: meters > 0 ? formatMeters(meters) : null,
  };
}

/**
 * Что стоит на странице 1 `main-apart`: все сеты по порядку, главные — заглушками (одна на группу
 * подряд идущих; главный–обычный–главный — две на своих местах, порядок не нарушается).
 */
export function mainApartFrontItems(cubes: SheetCube[]): NumbersPageItem[] {
  const items: NumbersPageItem[] = [];
  let run: SheetCube[] = [];
  const flush = () => {
    if (run.length > 0) items.push(mainStub(run));
    run = [];
  };
  for (const cube of cubes) {
    if (cube.main) run.push(cube);
    else {
      flush();
      items.push({ kind: 'cube', cube });
    }
  }
  flush();
  return items;
}

/** Номер для полосы возврата страницы 2: первый обычный сет после последнего главного; нет — null. */
export function mainApartBackNextNo(cubes: SheetCube[]): number | null {
  const last = cubes.map((c) => c.main).lastIndexOf(true);
  return last < 0 ? null : (cubes[last + 1]?.no ?? null);
}

/** Листы `main-apart`: 1 — вся тренировка с заглушками, 2 — только главные сеты (не годится — null). */
function mainApartPages(model: Pick<SheetModel, 'cubes' | 'note' | 'dir'>): NumbersPage[] | null {
  if (!mainApartAvailable(model.cubes)) return null;
  const plain = model.cubes.filter((c) => !c.main);
  const mains = model.cubes.filter((c) => c.main);
  return [
    {
      key: 'apart-1', cubes: plain, items: mainApartFrontItems(model.cubes), pageMark: '1 / 2',
      nextMainNo: null, backNextNo: null, note: model.note, legend: legendParts(plain, model.dir),
    },
    {
      key: 'apart-2', cubes: mains, items: mains.map((cube) => ({ kind: 'cube', cube })), pageMark: '2 / 2',
      nextMainNo: null, backNextNo: mainApartBackNextNo(model.cubes), note: null, legend: legendParts(mains, model.dir),
    },
  ];
}

/**
 * Листы вида: `numbers` — один со всеми сетами; `numbers-two-sides` — лицо и оборот; `numbers-main-apart`
 * — вся тренировка с заглушкой и главные отдельно. Не делится / не годится — null.
 */
export function numbersPages(model: Pick<SheetModel, 'cubes' | 'note' | 'dir'>, kind: NumbersViewKind): NumbersPage[] | null {
  const page = (key: string, cubes: SheetCube[], rest: Pick<NumbersPage, 'pageMark' | 'nextMainNo' | 'note'>): NumbersPage => ({
    key, cubes, items: cubes.map((cube) => ({ kind: 'cube', cube })), ...rest, backNextNo: null, legend: legendParts(cubes, model.dir),
  });
  if (kind === 'numbers') return [page('numbers', model.cubes, { pageMark: null, nextMainNo: null, note: model.note })];
  if (kind === 'numbers-main-apart') return mainApartPages(model);
  const split = splitTwoSides(model.cubes);
  if (!split) return null;
  return [
    page('front', split.front, { pageMark: '1 / 2', nextMainNo: split.mainNo, note: model.note }),
    page('back', split.back, { pageMark: '2 / 2', nextMainNo: null, note: null }),
  ];
}

/** Ключ строки на листе (для правила «текст под дистанцией»): номер сета · индекс строки. */
export const numbersLineKey = (cube: SheetCube, index: number) => `${cube.no}.${index}`;

/**
 * Какие колонки берёт текст строки рядом с дистанцией (§3): без дистанции (пояснение) — и колонку
 * дистанции (`wide`). В колонку времени текст не заходит никогда — ни рядом с дистанцией, ни под ней
 * (Влад 30.11: колонка времени свободна по всей высоте куба, строка переносится раньше).
 */
export function lineTextSpan(line: Pick<SheetLine, 'head'>): { wide: boolean } {
  return { wide: !line.head };
}
