import React, { useMemo, useState } from 'react';
import { useAppSelector } from '../../../../store/store';
import { useClubSummary } from '../../../../hooks/useClubSummary';
import { routes } from '../../../../utils/routes';
import UI_ClubPointsUnofficialChip from '../../../components/mix/club-points-unofficial-chip/club-points-unofficial-chip';
import UI_ClubNowHint from '../../../components/mix/club-now/club-now';
import type { Result } from '../../../../utils/interfaces/results';
import HelperResults from '../../../../utils/helpers/helper-results';
import type { ClubAgeBand, ClubPointsRule, CompetitionMismatchNote, OverviewClubDivisions } from './types';
import UI_ClubPointsScale from '../../../components/mix/club-points-scale/club-points-scale';
import { unofficialRuleNote } from '../../../components/mix/club-points-scale/club-points-scale-model';
import UI_ThemeSegment from '../../../components/mix/theme-segment/theme-segment';
import ClubSwimmerSheet from './club-swimmer-sheet';
import ClubAgeBandSwitch from './club-age-bands/club-age-band-switch';
import { hasClubPoints } from './overview2/top-clubs-model';
import { effectiveBand, inBand, isBandWithoutPoints, readBandParam, withBandParam } from './club-age-bands/club-age-band-model';
import ClubDivisionSwitch from './club-divisions/club-division-switch';
import ClubDivisionTable from './club-divisions/club-division-table';
import {
  DIVISION_OPTIONS, divisionLines, divisionPointsOf, effectiveDivision, readDivisionParam, withDivisionParam,
  type ClubDivision,
} from './club-divisions/club-division-model';

// Таб Clubs: клубный зачёт источника (/api/club-summary, фаза 3.4) + drill-down по клубу:
// клик по строке → панель клуба справа (пловцы + разбор очков из загруженных результатов)
// + «Open in Swims →». Выбор пишется в ?club=<имя> (НАВ-контракт задумывал clubId, но у
// зачёта нет стабильного id — ключ клуба текстовый, включая эстафетные команды).

const cardStyle: React.CSSProperties = {
  background: 'var(--theme-mode-surface)',
  color: 'var(--theme-mode-text)',
  boxShadow: 'var(--theme-mode-card-shadow)',
  border: '1px solid var(--theme-mode-card-border)',
};

// Панель клуба несёт ту же подсветку, что и выбранная строка зачёта: слева выбрано —
// справа его содержимое. Тон тот же (--theme-primary 8%), но по непрозрачной подложке,
// иначе на тёмной теме поверхность просвечивает и связь со строкой теряется.
const selectedCardStyle: React.CSSProperties = {
  background: 'color-mix(in srgb, var(--theme-primary) 8%, var(--theme-mode-surface))',
  color: 'var(--theme-mode-text)',
  boxShadow: 'var(--theme-mode-card-shadow)',
  border: '1px solid color-mix(in srgb, var(--theme-primary) 35%, var(--theme-mode-card-border))',
};

const ROW_SELECTED_BG = 'color-mix(in srgb, var(--theme-primary) 8%, transparent)';

interface Props {
  sourceParams?: Record<string, string>;
  /** Переход в Swims с фильтром по клубу. */
  onOpenSwimsForClub?(club: string): void;
  /** Официального клубного зачёта нет — подписать зачёт чипом «Unofficial»
   *  (club_points_unofficial из overview, тот же флаг, что у карточки Top clubs). */
  unofficial?: boolean;
  /** Сужение разбора клуба (выбран день события): зачёт слева уже за день по sourceParams,
   *  а загруженные результаты — всего события, их фильтруем тем же днём. */
  rowFilter?(r: Result): boolean;
  /** Кнопки возрастных категорий (`club_age_bands` overview выбранного дня/события). Меньше
   *  двух — ряда нет. Выбор — в ?band=; зачёт слева берётся с ?ageBand=, разбор справа —
   *  строки с тем же `age_band`. */
  ageBands?: ClubAgeBand[];
  /** Шкала очков (`club_points_rules` overview дня/события) — кнопка «Points system» с
   *  подписью у заголовка зачёта, тот же компонент, что на Top clubs. */
  pointsRules?: ClubPointsRule[];
  /** Объяснение расхождения с официальным зачётом — едет в попап шкалы. */
  mismatchNote?: CompetitionMismatchNote | null;
  /** Наши очки сверены и расходятся с официальными — бейдж «★ Differs from official». */
  officialMismatch?: boolean;
  /** Два зачёта — юниоры и взрослые (`club_divisions` overview дня/события, И-72). Есть —
   *  вместо возрастных чипов ряд «All · Youth · Adults» (?division=), слева таблица выбранного
   *  зачёта, разбор клуба справа — очки строк в этом зачёте. Нет — всё как у всех. */
  divisions?: OverviewClubDivisions | null;
}

function writeClubUrl(club: string | null) {
  const url = new URL(window.location.href);
  if (club) url.searchParams.set('club', club);
  else url.searchParams.delete('club');
  window.history.replaceState(null, '', url.toString());
}

/** Ключ клуба у строки результата — как в зачёте (сервер: club → relay_team_name → club_en).
 *  Эстафеты обязаны попадать в тот же клуб, что и личные заплывы. */
function clubKeyOf(r: Result): string | null {
  return r.club?.trim() || r.relay_team_name?.trim() || r.club_en?.trim() || null;
}

/** Имя в разборе: у эстафеты — команда (состав ног не показываем), у личного — пловец. */
function entrantOf(r: Result): string {
  if (r.is_relay) return r.relay_team_name?.trim() || 'Relay team';
  return `${r.first_name ?? ''} ${r.last_name ?? ''}`.trim() || '—';
}

/** Дисциплина строки: «100 freestyle», у эстафеты дистанция вида «4X50». */
function eventOf(r: Result): string {
  return `${r.event_style_len ?? ''} ${r.event_style_name ?? ''}`.trim() || r.event || '—';
}

export default function CompetitionClubs({ sourceParams, onOpenSwimsForClub, unofficial = false, rowFilter, ageBands = [], pointsRules, mismatchNote = null, officialMismatch = false, divisions = null }: Props) {
  // Два зачёта (юниоры / взрослые): таблица выбранного — с сервера целиком; «All» — обычный
  // общий зачёт ниже (сумма двух), со срезами по категориям и медалями.
  const [divisionParam, setDivisionParam] = useState<ClubDivision | null>(() => readDivisionParam(window.location.search));
  const division = effectiveDivision(divisions, divisionParam);
  const selectDivision = (d: ClubDivision) => {
    setDivisionParam(d);
    window.history.replaceState(null, '', withDivisionParam(window.location.href, d));
  };
  const lines = divisionLines(divisions, division);
  const divisionLabel = lines ? DIVISION_OPTIONS.find((o) => o.key === division)?.label : undefined;

  const [bandParam, setBandParam] = useState<string | null>(() => readBandParam(window.location.search));
  // Категория, которой у этой выборки нет (другой день, ссылка с чужого соревнования), — это «All».
  // Категории — срез общего зачёта; у таблицы юниоров/взрослых их нет.
  const band = divisions ? null : effectiveBand(ageBands, bandParam);
  const selectBand = (b: string | null) => {
    setBandParam(b);
    window.history.replaceState(null, '', withBandParam(window.location.href, b));
  };
  const bandLabel = band ? ageBands.find((b) => b.key === band)?.label : undefined;
  // Зачёт категории считает сервер тем же движком (места и очки — общего зачёта).
  const summaryParams = useMemo(
    () => (sourceParams && band ? { ...sourceParams, ageBand: band } : sourceParams),
    [sourceParams, band],
  );
  const clubs = useClubSummary(summaryParams, !!summaryParams && !lines);
  const selectedSource = useAppSelector((s) => s.dataSourceSelected);
  // Тоггл «Combine All Results»: он же управляет зачётом слева, поэтому разбор справа
  // обязан брать ту же пару «место + очки», иначе панели противоречат друг другу.
  const isCombined = useAppSelector((s) => !!s.filterSelected.is_recalculated);
  const [selectedClub, setSelectedClub] = useState<string | null>(
    () => new URLSearchParams(window.location.search).get('club'),
  );
  const [panelTab, setPanelTab] = useState<'swimmers' | 'points'>('swimmers');
  /** Пловец, чьё окно открыто (тап по строке вкладки Swimmers); null — окна нет. */
  const [sheetSwimmer, setSheetSwimmer] = useState<{ id: number; name: string } | null>(null);

  const selectClub = (club: string | null) => {
    setSelectedClub(club);
    writeClubUrl(club);
  };

  // Заплывы выбранного клуба из загруженных результатов источника (в paged-режиме это
  // может быть не весь протокол — отсюда сноска под разбором очков).
  const clubRows = useMemo<Result[]>(() => {
    if (!selectedClub) return [];
    return (selectedSource?.results ?? []).filter((r: Result) =>
      clubKeyOf(r) === selectedClub && (!rowFilter || rowFilter(r)) && inBand(r, band)
      // В таблице зачёта — только заплывы, принёсшие очки в этот зачёт.
      && (!lines || divisionPointsOf(r, division, 0) > 0));
  }, [selectedClub, selectedSource, rowFilter, band, lines, division]);

  /** Место с учётом тоггла: объединённое место дисциплины либо протокольное. */
  const placeOf = (r: Result): number | null =>
    (isCombined ? r.combined_place ?? r.position : r.position) ?? null;

  /** Очки за заплыв — считает сервер (Э6), клиент только выбирает поле по тогглу. */
  const pointsOf = (r: Result): number => divisionPointsOf(r, division,
    (isCombined ? r.combined_club_points ?? r.club_points : r.club_points) ?? 0);

  const clubSwimmers = useMemo(() => {
    // ⚠ У эстафеты «участник» — это КОМАНДА, а имя команды равно названию клуба, поэтому
    // все эстафеты клуба схлопываются в одну строку с названием клуба. Без пометки она
    // читается как пловец-фантом («кто этот пловец с именем клуба на 8 заплывов?»).
    // Бейдж «relay» тут такой же, как на вкладке Points.
    // swims — проплытые, entered — все строки протокола: неявка (NS) даёт «2/3».
    const bySwimmer = new Map<string, { name: string; swimmerId: number | null; swims: number; entered: number; gold: number; silver: number; bronze: number; bestPts: number; isRelay: boolean }>();
    for (const r of clubRows) {
      const name = entrantOf(r);
      const e = bySwimmer.get(name) ?? { name, swimmerId: null, swims: 0, entered: 0, gold: 0, silver: 0, bronze: 0, bestPts: 0, isRelay: false };
      e.entered += 1;
      if (!r.is_relay && e.swimmerId == null && r.swimmer_id) e.swimmerId = r.swimmer_id;
      if (!HelperResults.isNoStart(r)) e.swims += 1;
      if (r.is_relay) e.isRelay = true;
      const pos = placeOf(r);
      if (pos === 1) e.gold += 1;
      else if (pos === 2) e.silver += 1;
      else if (pos === 3) e.bronze += 1;
      e.bestPts = Math.max(e.bestPts, r.international_points ?? 0);
      bySwimmer.set(name, e);
    }
    return [...bySwimmer.values()].sort(
      (a, b) => b.gold - a.gold || b.silver - a.silver || b.bronze - a.bronze || b.bestPts - a.bestPts,
    );
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [clubRows, isCombined]);

  // Разбор очков: только очковые заплывы (остальные в сумму не входят — ровно они и есть
  // «scoring swims» в зачёте). Эстафеты идут строкой команды, без состава ног: очки
  // эстафеты уже с множителем правила (обычно ×2) и принадлежат команде, а не ноге.
  const pointRows = useMemo(() => {
    return clubRows
      .map((r, i) => ({
        key: r.id ?? `${entrantOf(r)}|${eventOf(r)}|${i}`,
        entrant: entrantOf(r),
        event: eventOf(r),
        place: placeOf(r),
        points: pointsOf(r),
        isRelay: !!r.is_relay,
        // Личный заплыв — строка открывает окно пловца (как во вкладке Swimmers).
        swimmerId: r.is_relay ? null : r.swimmer_id ?? null,
      }))
      .filter((r) => r.points > 0)
      // Сначала все эстафеты, потом личные (Влад, 29.11.2026: «так удобнее»); внутри группы —
      // по очкам, при равных — по месту.
      .sort((a, b) => Number(b.isRelay) - Number(a.isRelay)
        || b.points - a.points || (a.place ?? 999) - (b.place ?? 999));
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [clubRows, isCombined, division]);

  const pointsTotal = pointRows.reduce((sum, r) => sum + r.points, 0);

  // Окно пловца: его заплывы в рамках панели (клуб, день, категория уже применены) —
  // личные и эстафеты, где он в составе (членство по RelayMembers, docs/relays.md).
  const sheetRows = useMemo<Result[]>(() => {
    if (!sheetSwimmer) return [];
    return clubRows.filter((r) => (r.is_relay
      ? !!r.member_swimmer_ids?.includes(sheetSwimmer.id)
      : r.swimmer_id === sheetSwimmer.id));
  }, [sheetSwimmer, clubRows]);
  /**
   * Строка таблицы панели (Swimmers и Points): у пловца — кнопка его окна (заплывы + профиль /
   * заплывы в протоколе), у команды-эстафеты (swimmerId null) — обычная строка: профиля у
   * команды нет, а её заплывы уже во вкладке Points и в «Open in Swims →» клуба.
   */
  const swimmerRowProps = (swimmerId: number | null | undefined, name: string) => {
    const base = { className: 'border-t', style: { borderColor: 'var(--theme-mode-border)' } };
    if (swimmerId == null) return base;
    const open = () => setSheetSwimmer({ id: swimmerId, name });
    return {
      ...base,
      className: 'border-t cursor-pointer hover:bg-[color-mix(in_srgb,var(--theme-primary)_6%,transparent)]',
      role: 'button', tabIndex: 0, 'aria-haspopup': 'dialog' as const,
      'aria-label': `${name}: swims and links`,
      onClick: open,
      onKeyDown: (e: React.KeyboardEvent) => {
        if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); open(); }
      },
    };
  };
  // «Заплывы в протоколе»: день — адресом дня, событие — всем событием (routes.competitionSwims).
  const swimsHrefOf = (swimmerId: number): string | null => {
    if (sourceParams?.competitionId) return routes.competitionSwims(sourceParams.competitionId, { swimmerId });
    if (sourceParams?.eventId) return routes.competitionSwims(sourceParams.eventId, { swimmerId, eventId: Number(sourceParams.eventId) });
    return null;
  };
  const selectedSummary = selectedClub && !lines ? clubs.find((c) => c.club === selectedClub) : null;
  const selectedLine = selectedClub && lines ? lines.find((l) => l.club === selectedClub) ?? null : null;
  // Id клуба для ссылки на его страницу: сперва из зачёта (сервер отдаёт clubId), затем из
  // загруженных строк. Второй путь нужен эстафетным командам и старым источникам, где
  // ключ зачёта — имя, а id приходит только со строкой результата. Нет ни там, ни там
  // (псевдоклуб/статический источник) — ссылки просто нет, панель остаётся прежней.
  const selectedClubId = selectedSummary?.clubId || selectedLine?.club_id || clubRows.find((r) => r.club_id)?.club_id || null;
  // Загруженных строк меньше, чем в зачёте (paged-режим / фильтр) — сумма разбора не сойдётся
  // с рейтингом клуба. Молча расходиться нельзя: это ровно тот случай, когда цифру идут проверять.
  // Очков нет ни у кого — колонку, сумму и вкладку очков не рисуем: одни нули. Таблица зачёта
  // (юниоры / взрослые) — всегда с очками: общий зачёт для неё не загружается.
  const scored = lines ? true : hasClubPoints(clubs);
  const activeTab = scored ? panelTab : 'swimmers';
  const standingPoints = selectedSummary?.points ?? selectedLine?.points ?? null;
  const partial = standingPoints != null && pointsTotal !== standingPoints;

  return (
    // Две колонки 50/50: слева полный зачёт, справа панель выбранного клуба. Без выбора
    // зачёт занимает всю ширину. На узком экране колонки схлопываются в одну, и панель
    // клуба идёт ПЕРВОЙ (order-first) — это ответ на только что сделанный тап по строке.
    <div className="mt-4">
    {divisions && <ClubDivisionSwitch value={division} onChange={selectDivision} />}
    {/* У чемпионата с двумя зачётами возрастных чипов нет: очки идут по зачёту, а не по
        возрасту пловца (юниор в вечернем финале приносит очки взрослым) — И-88. */}
    {!divisions && <ClubAgeBandSwitch bands={ageBands} value={band} onChange={selectBand} />}
    <div className={`grid gap-3 ${selectedClub ? 'lg:grid-cols-2 lg:items-start' : ''}`}>
      {/* Полный зачёт */}
      <div className="min-w-0 overflow-x-auto rounded-[12px] p-4" style={cardStyle}>
        <div className="mb-2 flex flex-wrap items-center gap-2">
          <span className="text-[14px] font-extrabold">
            Club standings
            {bandLabel && <span style={{ color: 'var(--theme-mode-text-secondary)' }}> · {bandLabel}</span>}
            {divisionLabel && <span style={{ color: 'var(--theme-mode-text-secondary)' }}> · {divisionLabel}</span>}
          </span>
          {unofficial && <UI_ClubPointsUnofficialChip note={unofficialRuleNote(pointsRules)} />}
          <UI_ClubPointsScale
            rules={pointsRules} mismatchNote={mismatchNote} unofficial={unofficial} officialMismatch={officialMismatch}
          />
        </div>
        {isBandWithoutPoints(ageBands, band) && clubs.length > 0 && (
          <div className="mb-2 text-[12px] font-semibold" style={{ color: 'var(--theme-mode-text-secondary)' }}>
            No points are awarded in this age group — clubs are listed by medals.
          </div>
        )}
        {!band && clubs.length > 0 && !scored && (
          <div className="mb-2 text-[12px] font-semibold" style={{ color: 'var(--theme-mode-text-secondary)' }}>
            No club points at this competition — clubs are listed by medals.
          </div>
        )}
        {divisions && !lines && clubs.length > 0 && (
          <div className="mb-2 text-[12px] font-semibold" style={{ color: 'var(--theme-mode-text-secondary)' }}>
            Youth + Adults together. The federation publishes the two standings separately — pick one above.
          </div>
        )}
        {lines ? (
          <ClubDivisionTable
            lines={lines}
            selectedClub={selectedClub}
            onSelect={(club) => selectClub(selectedClub === club ? null : club)}
          />
        ) : clubs.length === 0 ? (
          <div className="py-6 text-center text-[12.5px] font-semibold" style={{ color: 'var(--theme-mode-text-muted)' }}>
            No club data for this competition.
          </div>
        ) : (
          <table className="w-full border-collapse text-[12.5px]">
            <thead>
              <tr className="text-left text-[10px] font-extrabold uppercase tracking-wide" style={{ color: 'var(--theme-mode-text-muted)' }}>
                <th className="py-1 pr-2">#</th>
                <th className="py-1 pr-2">Club</th>
                <th className="py-1 pr-2">Swimmers</th>
                <th className="py-1 pr-2">Medals</th>
                {scored && <th className="py-1 text-right">Rating</th>}
              </tr>
            </thead>
            <tbody>
              {clubs.map((c, i) => (
                <tr
                  key={c.club}
                  className={`cursor-pointer border-t ${selectedClub === c.club ? 'font-extrabold' : ''}`}
                  style={{
                    borderColor: 'var(--theme-mode-border)',
                    background: selectedClub === c.club ? ROW_SELECTED_BG : undefined,
                  }}
                  onClick={() => selectClub(selectedClub === c.club ? null : c.club)}
                >
                  <td className="py-1.5 pr-2 font-bold" style={{ color: 'var(--theme-mode-text-muted)' }}>{i + 1}</td>
                  <td className="py-1.5 pr-2 font-bold">
                    <span dir="auto">{c.club}</span>{' '}
                    {/* Зачёт соревнования — как в протоколе (Р97), текущее мелко. */}
                    <UI_ClubNowHint printed={c.club} clubId={c.clubId} now={c.clubNow} />
                  </td>
                  <td className="py-1.5 pr-2">{c.swimmerCount}</td>
                  <td className="py-1.5 pr-2 whitespace-nowrap">🥇{c.gold} 🥈{c.silver} 🥉{c.bronze}</td>
                  {scored && <td className="py-1.5 text-right font-extrabold" style={{ color: 'var(--theme-primary)' }}>{c.points}</td>}
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </div>

      {/* Панель выбранного клуба (drill-down) — правая колонка, липнет при скролле
          длинного зачёта (59 клубов на событии). */}
      {selectedClub && (
        <div
          className="order-first min-w-0 rounded-[12px] p-4 lg:order-none lg:sticky lg:top-4"
          style={selectedCardStyle}
        >
          <div className="mb-2 flex flex-wrap items-center justify-between gap-2">
            <div className="min-w-0 text-[15px] font-extrabold" dir="auto">
              {selectedClub}
              {selectedSummary && (
                <span className="ml-2 whitespace-nowrap text-[12.5px] font-bold" style={{ color: 'var(--theme-mode-text-secondary)' }}>
                  🥇{selectedSummary.gold} 🥈{selectedSummary.silver} 🥉{selectedSummary.bronze}{scored && ` · ${selectedSummary.points} pts`}
                </span>
              )}
              {selectedLine && (
                <span className="ml-2 whitespace-nowrap text-[12.5px] font-bold" style={{ color: 'var(--theme-mode-text-secondary)' }}>
                  {divisionLabel} · ♂{selectedLine.men} ♀{selectedLine.women} · {selectedLine.points} pts
                </span>
              )}
            </div>
            <span className="flex items-center gap-2">
              {onOpenSwimsForClub && (
                <button
                  type="button"
                  onClick={() => onOpenSwimsForClub(selectedClub)}
                  className="cursor-pointer bg-transparent p-0 text-[12px] font-extrabold hover:underline"
                  style={{ color: 'var(--theme-primary)' }}
                >
                  Open in Swims →
                </button>
              )}
              {selectedClubId && (
                <a
                  href={routes.club(selectedClubId)}
                  className="text-[12px] font-extrabold hover:underline"
                  style={{ color: 'var(--theme-primary)' }}
                >
                  Open in club page →
                </a>
              )}
              <button
                type="button"
                onClick={() => selectClub(null)}
                className="cursor-pointer bg-transparent p-0 text-[13px]"
                style={{ color: 'var(--theme-mode-text-muted)' }}
                aria-label="Close club details"
              >
                ✕
              </button>
            </span>
          </div>

          {/* Табы панели: кто плыл / из чего сложился рейтинг — сегмент-контролом. */}
          {scored && (
            <UI_ThemeSegment<'swimmers' | 'points'>
              className="mb-2"
              ariaLabel="Club details"
              value={panelTab}
              onChange={setPanelTab}
              options={[{ key: 'swimmers', label: 'Swimmers' }, { key: 'points', label: 'Points' }]}
            />
          )}

          {clubRows.length === 0 ? (
            <div className="py-3 text-[12.5px] font-semibold" style={{ color: 'var(--theme-mode-text-muted)' }}>
              Swimmer details appear when results are loaded.
            </div>
          ) : activeTab === 'swimmers' ? (
            <div className="overflow-x-auto">
              <table className="w-full border-collapse text-[12.5px]">
                <thead>
                  <tr className="text-left text-[10px] font-extrabold uppercase tracking-wide" style={{ color: 'var(--theme-mode-text-muted)' }}>
                    <th className="py-1 pr-2">Swimmer</th>
                    <th className="py-1 pr-2">Swims</th>
                    <th className="py-1 pr-2">Medals</th>
                    <th className="py-1 text-right">Best pts</th>
                  </tr>
                </thead>
                <tbody>
                  {clubSwimmers.map((s) => (
                    <tr key={s.name} {...swimmerRowProps(s.isRelay ? null : s.swimmerId, s.name)}>
                      <td className="py-1.5 pr-2 font-bold" dir="auto">
                        {s.name}
                        {s.isRelay && (
                          <span className="ml-1.5 rounded-full px-1.5 py-px text-[9.5px] font-extrabold uppercase tracking-wide"
                            style={{ background: ROW_SELECTED_BG, color: 'var(--theme-primary)' }}>
                            relay
                          </span>
                        )}
                      </td>
                      <td className="py-1.5 pr-2"
                        title={s.entered > s.swims ? `${s.swims} swum of ${s.entered} entered` : undefined}>
                        {HelperResults.swimsLabel(s.swims, s.entered)}
                      </td>
                      <td className="py-1.5 pr-2 whitespace-nowrap">
                        {s.gold > 0 && `🥇${s.gold} `}
                        {s.silver > 0 && `🥈${s.silver} `}
                        {s.bronze > 0 && `🥉${s.bronze}`}
                      </td>
                      <td className="py-1.5 text-right font-extrabold" style={{ color: 'var(--theme-primary)' }}>
                        {s.bestPts > 0 ? s.bestPts : ''}
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          ) : pointRows.length === 0 ? (
            <div className="py-3 text-[12.5px] font-semibold" style={{ color: 'var(--theme-mode-text-muted)' }}>
              No scoring swims in the loaded results.
            </div>
          ) : (
            <div className="overflow-x-auto">
              <table className="w-full border-collapse text-[12.5px]">
                <thead>
                  <tr className="text-left text-[10px] font-extrabold uppercase tracking-wide" style={{ color: 'var(--theme-mode-text-muted)' }}>
                    <th className="py-1 pr-2">Swimmer</th>
                    <th className="py-1 pr-2">Event</th>
                    {/* У взрослых очки — за общее место по времени в вечернем финале, а в строке
                        протокола место секции: колонка объясняла бы не те очки (сноска ниже). */}
                    {division !== 'adult' && <th className="py-1 pr-2 text-right">Place</th>}
                    <th className="py-1 text-right">Pts</th>
                  </tr>
                </thead>
                <tbody>
                  {pointRows.map((r) => (
                    <tr key={r.key} {...swimmerRowProps(r.swimmerId, r.entrant)}>
                      <td className="py-1.5 pr-2 font-bold" dir="auto">
                        {r.entrant}
                        {r.isRelay && (
                          <span className="ml-1.5 rounded-full px-1.5 py-px text-[9.5px] font-extrabold uppercase tracking-wide"
                            style={{ background: ROW_SELECTED_BG, color: 'var(--theme-primary)' }}>
                            relay
                          </span>
                        )}
                      </td>
                      <td className="py-1.5 pr-2 whitespace-nowrap">{r.event}</td>
                      {division !== 'adult' && <td className="py-1.5 pr-2 text-right font-bold">{r.place ?? '—'}</td>}
                      <td className="py-1.5 text-right font-extrabold" style={{ color: 'var(--theme-primary)' }}>{r.points}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
              <div
                className="mt-2 flex items-baseline justify-between gap-2 border-t pt-2 text-[12px] font-extrabold"
                style={{ borderColor: 'var(--theme-mode-border)' }}
              >
                <span>{pointRows.length} scoring swims{isCombined && !lines ? ' · combined places' : ''}</span>
                <span style={{ color: 'var(--theme-primary)' }}>{pointsTotal} pts</span>
              </div>
              {division === 'adult' && (
                <div className="mt-1 text-[11px] font-semibold" style={{ color: 'var(--theme-mode-text-muted)' }}>
                  Adults points go by overall place on time in the evening final (all ages together).
                </div>
              )}
              {partial && (
                <div className="mt-1 text-[11px] font-semibold" style={{ color: 'var(--theme-mode-text-muted)' }}>
                  Standings show {standingPoints} pts — the breakdown covers only the swims loaded on this page.
                </div>
              )}
            </div>
          )}
        </div>
      )}
    </div>
    {sheetSwimmer && (
      <ClubSwimmerSheet
        open
        onClose={() => setSheetSwimmer(null)}
        name={sheetSwimmer.name}
        club={selectedClub ?? ''}
        rows={sheetRows}
        placeOf={placeOf}
        pointsOf={pointsOf}
        profileHref={routes.swimmer(sheetSwimmer.id)}
        swimsHref={swimsHrefOf(sheetSwimmer.id)}
      />
    )}
    </div>
  );
}
