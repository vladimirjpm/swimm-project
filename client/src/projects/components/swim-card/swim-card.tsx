import React, { forwardRef } from 'react';
import CompetitionTile from '../../results-main-project/components/competition-header/competition-tile';
import UI_CompetitionName from '../mix/competition-name/competition-name';
import { SWIM_CARD_LINK_CLS } from './swim-link-cls';
import './swim-card.css';

/** Поверхность карточки (то же, что `hpCardCls` в My media): общий блок не берёт её из фичи. */
const SWIM_CARD_SURFACE = 'rounded-[16px] border border-[var(--t-border)] bg-[var(--t-card)] shadow-[var(--t-shadow)]';

type TileProps = React.ComponentProps<typeof CompetitionTile>;

/**
 * Карточка соревнования — только чтение: шапка (плитка · название · мета-строка) и слот строк.
 * Строки — `UI_SwimCardRow`, полосы дней многодневки — `UI_SwimCardDay`; управление (медиа,
 * счётчики, кнопки) приходит слотами и в самой карточке живёт только у вызывающего.
 *
 * Данные плитки считает `competitionTileData` (`utils/helpers/competition-source`) — своей
 * эвристики по названию здесь нет. Ссылка на соревнование — проп `competitionHref`: у My media
 * и у попапов страницы пловца адреса разные, сам компонент адресов не строит.
 *
 * Корень — контейнер запросов `mmc`: раскладка от ширины КАРТОЧКИ. Ref отдан наружу —
 * My media по нему определяет двухпанельный режим. Портал (`DeepSheet`): компонент не
 * рассчитывает на предков страницы; токены `--t-*` приходят от класса темы deep —
 * `useDeepThemeClass()` у вызывающего.
 */
const UI_SwimCard = forwardRef<HTMLDivElement, {
  /** Результат `competitionTileData(...)` — плитка в шапке (`size="sm"`). */
  tile: TileProps;
  name: string;
  isChampionship?: boolean;
  /** Адрес соревнования. Нет — название просто текст. */
  competitionHref?: string;
  /** 🏅 рядом с названием — на карточке есть призовое место. */
  podium?: boolean;
  /** Над названием, отдельной строкой: имя пловца и логотип клуба (My media). */
  identity?: React.ReactNode;
  /** Мета-строка под названием: «дата · бассейн · N swims». */
  meta: React.ReactNode;
  /** Правая часть шапки: счётчики, кнопки (`.mmc-head__actions`). */
  actions?: React.ReactNode;
  /** Строки: `UI_SwimCardRow` (и `UI_SwimCardDay`) — внутри `.mmc-list`. */
  children: React.ReactNode;
  /** Слот рядом со списком внутри `.mmc-body` (My media: панель медиа). */
  aside?: React.ReactNode;
  /** После тела, внутри карточки: порталы и диалоги вызывающего. */
  footer?: React.ReactNode;
  /** Класс корня — модификаторы вызывающего (`mmc--nomedia`). */
  className?: string;
}>(function UI_SwimCard({
  tile, name, isChampionship, competitionHref, podium = false, identity, meta, actions, children, aside, footer, className,
}, ref) {
  const title = (
    <UI_CompetitionName
      as="div"
      className="text-left text-[15px] font-black leading-tight text-[var(--t-text)]"
      name={name}
      isChampionship={isChampionship}
    />
  );
  return (
    <div ref={ref} className={`${SWIM_CARD_SURFACE} mmc${className ? ` ${className}` : ''}`}>
      <div className="mmc-head">
        <div className="mmc-head__id">
          {/* Плитку без буквы и возраста компонент сам заменяет значком сезона. */}
          <CompetitionTile {...tile} size="sm" />
          {/* Столбик «пловец / название / даты». `items-start` обязателен: ивритский текст с
              dir="auto" в блоке на всю ширину уезжает вправо, а имя должно стоять слева. */}
          <div className="flex min-w-0 flex-1 flex-col items-start gap-0.5">
            {identity}
            <span className="flex max-w-full items-center gap-2">
              {competitionHref
                ? <a href={competitionHref} className={`block min-w-0 ${SWIM_CARD_LINK_CLS}`}>{title}</a>
                : <span className="block min-w-0">{title}</span>}
              {podium && <span className="flex-none" title="Podium finish" role="img" aria-label="Podium finish">🏅</span>}
            </span>
            <span className="mmc-head__meta">{meta}</span>
          </div>
        </div>
        {actions != null && <div className="mmc-head__actions">{actions}</div>}
      </div>

      <div className="mmc-body">
        <div className="mmc-list">{children}</div>
        {aside}
      </div>
      {footer}
    </div>
  );
});

export default UI_SwimCard;
