/**
 * Реестр компонентов витрины.
 *
 * Витрина не знает ни одного компонента в лицо: сцена, кнопки пропсов и строка кода
 * рисуются из этих описаний. Добавить компонент = дописать сюда запись, отдельный экран
 * для этого верстать не нужно.
 *
 * `render` берёт значения пропсов строками (в URL всё равно строки) и сам приводит их к
 * типам компонента. Строки же идут в генератор кода — поэтому дефолт пишем ровно тем
 * литералом, что стоит в сигнатуре компонента: значение, равное дефолту, из кода выпадает.
 */
import React from 'react';
import UI_SwimmStyleIcon, {
  SWIM_ICON_SIZES,
  type SwimIconSize,
} from '../../projects/components/mix/swimm-style-icon/swimm-style-icon';
import PrintLargePreview, { PRINT_FIXTURES } from './print-large-preview';
import PrintDemoViews, { DEMO_PRINT_VIEWS } from './print-demo-views';
import PrintNumbersPreview, { NUMBERS_FIXTURES, NUMBERS_STAND_VIEWS } from './print-numbers-preview';
import PrintBlocksPreview, { BLOCKS_FIXTURES } from './print-blocks-preview';
import PrintColumnsPreview, { COLUMNS_FIXTURES } from './print-columns-preview';

interface PropCommon {
  name: string;
  doc?: string;
  def: string;
  /** Обязательный по сигнатуре: печатаем в коде даже со значением по умолчанию. */
  required?: boolean;
  /** Проп принимает число: в сниппете печатаем `name={96}`, иначе скопированное не соберётся. */
  numeric?: boolean;
}

export type PropSpec =
  | (PropCommon & {
      kind: 'enum';
      options: string[];
      /**
       * Что писать на кнопке вместо самого значения. В код и в адрес всё равно уходит
       * значение — подпись нужна там, где голое число не говорит, что оно означает
       * (`96` против `96 · 24`, где второе число — кегль дистанции).
       */
      labels?: Record<string, string>;
      /** Подпись под кнопкой — когда голое значение не объясняет себя. */
      hints?: Record<string, string>;
    })
  | (PropCommon & {
      kind: 'text';
      presets?: string[];
      placeholder?: string;
    });

export interface ComponentEntry {
  /** Часть якоря: секция получает id `c-<id>`. Менять нельзя — по нему живут ссылки. */
  id: string;
  name: string;
  file: string;
  summary: string;
  /** Что стоит знать, прежде чем звать компонент. Пишем только выстраданное. */
  notes?: string[];
  props: PropSpec[];
  /** Ширина сцены по умолчанию, px. */
  defaultWidth: number;
  /**
   * Связь ручек сцены с пропами компонента: имя пропа, который на самом деле задаёт размер.
   *
   * Без неё у компонента с собственными размерными пропами получаются ДВЕ пары ручек об
   * одном и том же — сцена жмёт коробку снаружи, пропы задают размер внутри, — и они спорят
   * прямо на экране. Со связью «ширина» и «кегль» просто пишут в эти пропы: одно состояние,
   * подсветка ступеней честная, и шкала внизу показывает компонент в разных размерах, а не
   * в разных коробках.
   */
  sceneBind?: { width?: string; fontSize?: string };
  /**
   * Шкала под сценой: ряд копий компонента в разных размерах.
   *
   * `prop` — что перебираем, `steps` — ступени с подписями, `clear` — пропы, которые на
   * время шкалы обнуляются (точечные размеры перебили бы ступень, и весь ряд вышел бы
   * одинаковым). Ступени описаны здесь, а не зашиты в песочницу, потому что у каждого
   * компонента своя шкала — и потому что менять её нужно в одном месте с самим набором пар.
   *
   * Клик по копии применяет её ступень: шкала заодно работает переключателем.
   */
  scale?: {
    prop: string;
    steps: { value: string; label: string }[];
    clear?: string[];
  };
  render: (v: Record<string, string>) => React.ReactNode;
}

// Ступени `size` — числа, а не строки: проверка живёт здесь, чтобы сломаться на сборке,
// если тип однажды «съедет» на строковый и подсказка в IDE перестанет предлагать 48|64|96|140.
const _sizeIsNumeric: SwimIconSize = 96;
void _sizeIsNumeric;

/** Имена картинок в client/public/images/swimm-style-icon (плюс заведомо битое). */
const STYLE_NAMES = [
  'freestyle',
  'backstroke',
  'breaststroke',
  'butterfly',
  'medley',
  'individual_medley',
  'no-swim',
  'нет-такого-стиля',
];

export const COMPONENTS: ComponentEntry[] = [
  {
    id: 'ui-swimm-style-icon',
    name: 'UI_SwimmStyleIcon',
    file: 'src/projects/components/mix/swimm-style-icon/swimm-style-icon.tsx',
    summary: 'Иконка стиля плавания; опционально с подписью стиля или дистанции.',
    notes: [
      'Ступень size — один проп на оба размера: 48→10, 64→14, 96→24, 140→32. Точечные iconSize и lenSize перебивают её по своей оси.',
      'Размер картинки и кегль дистанции — две независимые ручки: iconSize и lenSize. Задал только iconSize — кегль берётся как 0.35 от него; не задал ничего — размер целиком из className, как было исторически.',
      'Заданный lenSize действует на ВСЕХ экранах. Без него на экране уже 768px кегль пиксельный (19px) и за размером плитки не следует — это не поломка, а старый дефолт.',
      'Картинок две: обычная (тёмно-синий пловец) и on-dark (светло-голубой #c9e6f8). surface="auto" в тёмной теме сам берёт светлого; плиты под иконкой (swim-row__plate и др.) в тёмной теме тоже тёмные — токен --swim-plate, surface="auto"; surface="light" — только для плиты, светлой в обеих темах (сейчас таких нет), на насыщенном фоне в обеих темах (выбранная кнопка фильтра на /results) — surface="dark". Переключи режим сайта на dark и сравни.',
      'Неизвестное имя стиля не роняет компонент: onError подменяет картинку на no-swim.png. Нажми «нет-такого-стиля».',
      'На экране уже 768px у компонента своя ветка CSS (кегль в px + подложка под числом). Ширина сцены её НЕ включает — медиазапрос слушает окно браузера, а не колонку.',
    ],
    defaultWidth: 0,
    sceneBind: { width: 'iconSize', fontSize: 'lenSize' },
    // Шкала = те же пары, что и проп `size`: смотреть имеет смысл на связки, которыми потом
    // и будут пользоваться, а не на произвольные ширины.
    scale: {
      prop: 'size',
      clear: ['iconSize', 'lenSize'],
      steps: Object.entries(SWIM_ICON_SIZES).map(([icon, len]) => ({
        value: icon,
        label: `${icon} · ${len}`,
      })),
    },
    props: [
      {
        kind: 'enum',
        name: 'styleName',
        required: true,
        doc: 'Имя стиля. Идёт прямо в путь картинки: пробелы → дефисы.',
        def: 'freestyle',
        options: STYLE_NAMES,
        hints: { 'нет-такого-стиля': 'проверка фоллбека' },
      },
      {
        kind: 'enum',
        name: 'styleType',
        doc: 'Что показывать рядом с иконкой.',
        def: 'icon-notext',
        options: ['icon-notext', 'icon-text', 'icon-len'],
        hints: {
          'icon-notext': 'только иконка',
          'icon-text': '+ название стиля',
          'icon-len': '+ дистанция',
        },
      },
      {
        kind: 'enum',
        name: 'lenPlacement',
        doc: 'Где стоит дистанция. Работает только при styleType="icon-len".',
        def: 'below',
        options: ['overlay', 'below', 'right'],
        hints: {
          overlay: 'поверх иконки',
          below: 'строкой под (дефолт)',
          right: 'столбиком справа',
        },
      },
      {
        kind: 'enum',
        name: 'size',
        numeric: true,
        doc: 'Ступень: одно значение задаёт пару «картинка + кегль». 48→10, 64→14, 96→24, 140→32.',
        def: '',
        options: ['', '48', '64', '96', '140'],
        // Кнопки подписаны парой — как ступени шкалы, из той же таблицы: иначе на кнопке
        // видно только сторону картинки, а второе число ступени остаётся невидимым.
        labels: {
          '': 'не задана',
          ...Object.fromEntries(
            Object.entries(SWIM_ICON_SIZES).map(([icon, len]) => [icon, `${icon} · ${len}`])
          ),
        },
      },
      {
        kind: 'text',
        name: 'iconSize',
        numeric: true,
        doc: 'Сторона картинки, px. Перебивает картинку из size; не задан ни тот, ни другой — размер из className.',
        def: '',
        presets: ['24', '32', '48', '64', '96', '140'],
        placeholder: '64',
      },
      {
        kind: 'text',
        name: 'lenSize',
        numeric: true,
        doc: 'Кегль дистанции, px (виден при styleType="icon-len"). Перебивает кегль из size; без обоих — 0.35 от iconSize, а без него 1.25em от плитки.',
        def: '',
        presets: ['10', '12', '14', '18', '24', '32'],
        placeholder: '18',
      },
      {
        kind: 'enum',
        name: 'lenPlate',
        doc: 'Подложка под числом. auto = как решает сам компонент: включена в overlay, выключена в below/right.',
        def: 'auto',
        options: ['auto', 'on', 'off'],
        hints: { auto: 'дефолт компонента', on: 'фон всегда', off: 'без фона' },
      },
      {
        kind: 'enum',
        name: 'surface',
        doc: 'Фон под иконкой. auto — в тёмной теме светлый пловец, в светлой тёмно-синий; light — иконка на светлой плите, пловец всегда тёмно-синий; dark — насыщенный фон (выбранная кнопка), пловец всегда светлый.',
        def: 'auto',
        options: ['auto', 'light', 'dark'],
        hints: { auto: 'по теме сайта', light: 'на светлой плите', dark: 'на насыщенном фоне' },
      },
      {
        kind: 'text',
        name: 'styleLen',
        doc: 'Дистанция. Пятизначная («10000») уменьшается сама — иначе не влезает в 46px.',
        def: '',
        presets: ['50', '100', '400', '1500', '3000', '10000'],
        placeholder: '100',
      },
      {
        kind: 'text',
        name: 'className',
        doc: 'Классы вызывающего. Пресеты — реальные строки из кода приложения.',
        def: '',
        presets: [
          'h-10 w-10 shrink-0',
          'font-bold text-base',
          'font-bold text-2xl',
          'w-[46px] shrink-0 rounded-[8px] bg-[rgba(226,240,252,0.92)] px-1 py-0.5 text-[15px]',
        ],
        placeholder: 'h-10 w-10',
      },
    ],
    render: (v) => (
      <UI_SwimmStyleIcon
        styleName={v.styleName}
        styleLen={v.styleLen}
        styleType={v.styleType as 'icon-notext' | 'icon-text' | 'icon-len'}
        lenPlacement={v.lenPlacement as 'overlay' | 'below' | 'right'}
        size={v.size ? (Number(v.size) as SwimIconSize) : undefined}
        iconSize={v.iconSize ? Number(v.iconSize) : undefined}
        lenSize={v.lenSize ? Number(v.lenSize) : undefined}
        lenPlate={v.lenPlate === 'auto' ? undefined : v.lenPlate === 'on'}
        surface={v.surface as 'auto' | 'light' | 'dark'}
        className={v.className}
      />
    ),
  },
  {
    id: 'workout-print-large',
    name: 'LARGE_VIEW',
    file: 'src/projects/hub-groups-project/components/trainings/workout/print/views/large-view.tsx',
    summary:
      'Вид печати large (Ш3): один уровень на одном листе A4 максимально крупным шрифтом — «главный справа» или кубы змейкой со стрелками.',
    notes: [
      'Фикстуры — листы тренера из docs/workouts/sheets/ (Intermediate) и искусственные длинные; подпись над листом — выбранная раскладка и кегль.',
      'Open print preview → Print → «Сохранить как PDF»: ровно одна страница, только лист.',
      '224 lines — не влезает и на полу 8 pt: красная плашка в предпросмотре, в печать не идёт.',
    ],
    defaultWidth: 0,
    props: [
      {
        name: 'fixture',
        kind: 'enum',
        def: 'mid-main',
        options: Object.keys(PRINT_FIXTURES),
        labels: Object.fromEntries(Object.entries(PRINT_FIXTURES).map(([k, f]) => [k, f.label])),
      },
    ],
    render: (v) => <PrintLargePreview fixture={v.fixture} />,
  },
  {
    id: 'workout-print-dialog',
    name: 'WorkoutPrintDialog',
    file: 'src/projects/hub-groups-project/components/trainings/workout/print/workout-print-dialog.tsx',
    summary:
      'Окно печати workout на реестре ПРИМЕРОВ видов (print-demo-views.tsx): сегмент выбора вида и вид в два листа «Large + notes» (duplex).',
    notes: [
      'Сегмент Large · Large + notes появляется сам, потому что в реестре два вида.',
      'Large + notes: в предпросмотре два листа стопкой, подпись «… · 2 pages» и подсказка про «Print on both sides».',
      'Print → «Сохранить как PDF»: ровно две страницы, без пустой третьей.',
    ],
    defaultWidth: 0,
    props: [
      { name: 'view', kind: 'enum', def: 'large-notes', options: Object.keys(DEMO_PRINT_VIEWS) },
    ],
    render: (v) => <PrintDemoViews view={v.view} />,
  },
  {
    id: 'workout-print-numbers',
    name: 'NUMBERS_VIEW · NUMBERS_TWO_SIDES_VIEW · NUMBERS_MAIN_APART_VIEW',
    file: 'src/projects/hub-groups-project/components/trainings/workout/print/views/numbers-sheets.tsx',
    summary:
      'Виды печати Numbers, Two sides и Main apart (хендофф 27.11, вторая версия, и 30.11): «лист кубов» — куб во всю ширину на сет, сверху вниз, колонки «дистанция · текст · время» общие на лист, внизу подпись «R = מנוחה · @ = יציאה»; Two sides — лицо до главного и оборот с главным; Main apart — стр. 1 вся тренировка с заглушкой-стрелкой на месте главных, стр. 2 — только главные.',
    notes: [
      'Листы — в масштабе 0.5, подпись — итог подгонки: «Numbers · 34 pt», «Two sides · 50 pt / 57 pt», «Main apart · 42 pt / 36 pt» (на Windows на 1–2 pt иначе, чем в макетах).',
      'Open print dialog — настоящее окно с прод-реестром (Large · Numbers · Two sides · Main apart), открытое на выбранном виде; Print → PDF: Numbers — 1 страница, Two sides и Main apart — 2.',
      '22.11 без главного: Two sides и Main apart в окне не показываются. 224 lines — не влезает и на полу 8 pt: красная плашка.',
    ],
    defaultWidth: 0,
    props: [
      { name: 'view', kind: 'enum', def: 'numbers', options: [...NUMBERS_STAND_VIEWS] },
      {
        name: 'fixture',
        kind: 'enum',
        def: 'mid-main',
        options: Object.keys(NUMBERS_FIXTURES),
        labels: Object.fromEntries(Object.entries(NUMBERS_FIXTURES).map(([k, f]) => [k, f.label])),
      },
    ],
    render: (v) => <PrintNumbersPreview view={v.view} fixture={v.fixture} />,
  },
  {
    id: 'workout-print-blocks',
    name: 'BLOCKS_VIEW',
    file: 'src/projects/hub-groups-project/components/trainings/workout/print/views/blocks-sheets.tsx',
    summary:
      'Вид печати Blocks (хендофф 14.12, §5): книжный лист, каждая дистанция в блоке — обычный сет тонкой рамкой, главный серым блоком с толстой; одна сетка «блок · текст · время» на лист, время в пилюле, шрифт Rubik.',
    notes: [
      'Подпись — итог подгонки: «Blocks · 32 pt» (макеты §9: 26.11 — 32, 30.11 — 22, 24.11 — 23, 22.11 — 32, English — 41; на Windows ±1–2 pt).',
      'Open print dialog — настоящее окно с прод-реестром, открытое на Blocks; Print → PDF: ровно 1 страница, серый главного виден и без «Background graphics».',
      'scale=1 — лист в натуральную величину (для снимка экрана).',
    ],
    defaultWidth: 0,
    props: [
      {
        name: 'fixture',
        kind: 'enum',
        def: 'mid-main',
        options: Object.keys(BLOCKS_FIXTURES),
        labels: Object.fromEntries(Object.entries(BLOCKS_FIXTURES).map(([k, f]) => [k, f.label])),
      },
      { name: 'scale', kind: 'enum', def: '0.5', options: ['0.5', '1'] },
    ],
    render: (v) => <PrintBlocksPreview fixture={v.fixture} scale={v.scale} />,
  },
  {
    id: 'workout-print-columns',
    name: 'COLUMNS_VIEW',
    file: 'src/projects/hub-groups-project/components/trainings/workout/print/views/columns-sheets.tsx',
    summary:
      'Вид печати Columns (хендофф 14.12, §6): альбомный лист A4, каждый сет — колонка; ширина колонки — вес по содержимому, главный — рамка толще и серая шапка; на ивритском листе сет 1 справа.',
    notes: [
      'Подпись — итог подгонки «Columns · 29 pt»; размер решает самая тесная колонка (§8). На Windows на 1–2 pt иначе, чем в макетах.',
      'scale 1 — лист в натуральную величину (для скриншота); Open print dialog — настоящее окно с прод-реестром, открытое на Columns; Print → PDF: 1 альбомная страница.',
    ],
    defaultWidth: 0,
    props: [
      {
        name: 'fixture',
        kind: 'enum',
        def: 'mid-main',
        options: Object.keys(COLUMNS_FIXTURES),
        labels: Object.fromEntries(Object.entries(COLUMNS_FIXTURES).map(([k, f]) => [k, f.label])),
      },
      { name: 'scale', kind: 'enum', def: '0.5', options: ['0.5', '1'] },
    ],
    render: (v) => <PrintColumnsPreview fixture={v.fixture} scale={v.scale} />,
  },
];

export function defaultValues(entry: ComponentEntry): Record<string, string> {
  return Object.fromEntries(entry.props.map((p) => [p.name, p.def]));
}

/**
 * JSX-вызов для копирования. Пропс со значением по умолчанию не печатаем — кроме
 * обязательных: без них скопированный код не скомпилируется.
 */
export function buildSnippet(
  entry: ComponentEntry,
  values: Record<string, string>,
  /** Порядок печати — тот же, что в панели: переставили пропы там, переставились и в коде. */
  props: PropSpec[] = entry.props
): string {
  const written = props.filter((p) => {
    const value = values[p.name] ?? '';
    if (p.required) return true;
    return value !== '' && value !== p.def;
  });
  if (written.length === 0) return `<${entry.name} />`;
  const lines = written.map((p) =>
    p.numeric ? `  ${p.name}={${values[p.name]}}` : `  ${p.name}="${values[p.name]}"`
  );
  return `<${entry.name}\n${lines.join('\n')}\n/>`;
}
