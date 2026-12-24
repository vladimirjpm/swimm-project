import React from 'react';
import UI_ClubIcon from '../../components/mix/club-icon/club-icon';
import UI_SwimmStyleIcon from '../../components/mix/swimm-style-icon/swimm-style-icon';
import UI_PoolIcon from '../../components/mix/pool-icon/pool-icon';
import UI_NormativeLevelIcon from '../../components/mix/normative-level-icon/normative-level-icon';
import UI_SwimmerNameCell from '../../components/mix/swimmer-name-cell/swimmer-name-cell';
import UI_SwimmerGallery from '../../components/mix/swimmer-gallery/swimmer-gallery';
import UI_SwimmerTimeCell from '../../components/mix/swimmer-time-cell/swimmer-time-cell';
import { ResultsTableRowProps, buildResultsGridTemplate } from './types';
import UI_AgeLabel from '../../components/mix/age-label/age-label';
import UI_FavoriteControls from '../../components/mix/favorite-controls/favorite-controls';
import UI_PositionBadge from '../../components/mix/position-badge/position-badge';
import UI_MedalIcon from '../../components/mix/medal-icon/medal-icon';
import UI_PrelimLabel from '../../components/mix/prelim-label/prelim-label';
import UI_RoundLabel from '../../components/mix/round-label/round-label';
import ResultRowDateInfo from './result-row-date-info';
import UI_AddVideoIcon from '../../components/mix/add-video-icon/add-video-icon';
import HelperResults from '../../../utils/helpers/helper-results';
import UI_SeasonBestBadge from '../../components/mix/season-best-badge/season-best-badge';
import UI_CheerButton from '../../components/mix/cheer-button/cheer-button';

const ResultsTableDesktop: React.FC<ResultsTableRowProps> = ({
  res,
  index,
  showAge,
  showClub,
  showEvent,
  showPoolType,
  showDate,
  showCompetition,
  hasInternationalPoints,
  levelInfo,
  updateFilter,
  isMastersResult,
  isAwardSource,
  isRecordHolder,
  isRecordTime,
  recordHolderMark,
  recordTimeMark,
  isSeasonBestTime,
  isPrimaryFavorite,
  isFavorite,
  isFamily,
  onToggleFavorite,
  onTogglePrimary,
  favoriteBlockedHint,
  onAddVideo,
  showAddVideo,
}) => {
  const handleNameClick = () => {
    updateFilter({ selected_name: `${res.first_name}${res.last_name ? ' ' + res.last_name : ''}` });
  };

  const gridTemplate = buildResultsGridTemplate({ showClub, showEvent, showPoolType, showDate, hasInternationalPoints, showAddVideo });

  // Медаль красится только если ЭТОТ заплыв award-eligible (res.is_award — денормализовано
  // с API; для статических источников используем общий флаг источника isAwardSource).
  // Медаль только за награждаемый заплыв: prelim-место — ранжир сессии, не награда.
  // Правило медали — ОДНО на продукт (`HelperResults.isMedalPlace`): раньше каждый экран
  // считал по-своему, и медаль появлялась там, где её не вручали. `isAwardSource` —
  // фоллбек для статических источников, где наградность лежит на источнике, а не в строке.
  const rowIsAward = HelperResults.isMedalPlace({
    place: res.position,
    heatType: res.heat_type,
    round: (res as any).round,
    timeFail: (res as any).time_fail,
    competitionIsAward: res.is_award ?? isAwardSource ?? false,
  });

  return (
    <div
      className={`grid gap-[14px] px-6 py-[13px] items-center border-b border-[var(--theme-mode-border-row)] border-l-4 ${isPrimaryFavorite ? 'border-l-[#f5b800] bg-[var(--theme-mode-me-highlight)]' : 'border-l-transparent'}`}
      style={{ gridTemplateColumns: gridTemplate }}
    >
      {/* FAV / ME (ведущая колонка) */}
      <div className="flex flex-col items-center justify-center self-center gap-1">
        <UI_FavoriteControls
          swimmerId={res.swimmer_id}
          isFavorite={isFavorite}
            isFamily={isFamily}
          isPrimaryFavorite={isPrimaryFavorite}
          onToggleFavorite={onToggleFavorite}
          addBlockedHint={favoriteBlockedHint}
          showPrimary={false}
        />
        <UI_CheerButton resultId={res.id} noStart={HelperResults.isNoStart(res)} />
      </div>

      {/* POS */}
      <div className="flex flex-col items-center self-center gap-1">
        {/* При пересчёте (Combine All Results): большой badge — новое место,
            маленький внахлёст снизу — оригинальное место. */}
        <div className="relative">
          {/* Место — только из БД (при Combine All Results сюда уже подставлен position_recalc,
              оригинал — в маленьком бейдже ниже). Никаких фолбэков на номер строки. */}
          <UI_MedalIcon place={String(res.position ?? '—')} styleType={rowIsAward ? 'icon-place' : 'icon-noplace'} styleSize="medal-40" />
          {(res as any).position_original != null && (res as any).position_original !== res.position && (
            <UI_PositionBadge
              position={(res as any).position_original}
              size={18}
              className="absolute -bottom-1 -right-1.5 border-2 border-[var(--theme-mode-surface)]"
              isAward={rowIsAward}
            />
          )}
        </div>
        <UI_PrelimLabel heatType={res.heat_type} />
        <UI_RoundLabel round={res.round} />
        {showAge && <UI_AgeLabel age={HelperResults.ageLabel(res)} eventCategory={res.event_category} isRelay={res.is_relay} gender={res.event_style_gender} isMasters={isMastersResult} ageGroup={res.age_group} className="items-center text-[var(--theme-mode-text-muted)] [&>div]:text-[9px] [&>div]:mt-0 [&>div]:font-bold [&_span]:text-[9px] [&_span]:font-bold" />}
      </div>

      {/* SWIMMER */}
      <div className="min-w-0">
        <UI_SwimmerNameCell
          firstName={res.first_name}
          lastName={res.last_name}
          club={res.club}
          clubNow={res.club_now}
          clubId={res.club_id}
          isRelay={res.is_relay}
          relaySwimmersList={res.relay_swimmers}
          relaySwimmersName={res.relay_swimmers_name}
          onClick={handleNameClick}
          firstLineClassName="text-[15px] font-bold overflow-hidden text-[var(--theme-mode-text)]"
          secondLineClassName="text-xs text-[var(--theme-mode-text-secondary)]"
          isRecordHolder={isRecordHolder}
          recordKind={recordHolderMark?.kind ?? (isMastersResult ? 'masters' : 'age')}
          recordScope={recordHolderMark?.scope ?? undefined}
          isMe={isPrimaryFavorite}
        />
        {showDate && (
          <ResultRowDateInfo date={res.date} competition={res.competition} isChampionship={res.is_championship} showCompetition={showCompetition} />
        )}
        <UI_SwimmerGallery gallery={res.gallery} />
      </div>

      {/* CLUB (иконка — отдельной колонкой; размер обёрткой, см. mobile) */}
      {showClub && (
        <div className="self-center flex justify-center">
          <div style={{ width: 30, height: 30 }}>
            <UI_ClubIcon clubName={res.club_now ?? res.club} clubId={res.club_id} iconWidth="full" styleType="icon-notext" />
          </div>
        </div>
      )}

      {/* STYLE (иконка стиля/дистанция — размер ограничен колонкой) */}
      {(showEvent || showPoolType) && (
        <div className="self-center w-[88px] mx-auto [&_img]:w-full [&_img]:h-auto">
          {showEvent && (
            <UI_SwimmStyleIcon styleName={res.event_style_name} styleLen={res.event_style_len} styleType="icon-len" className="src-results-table-desktop result-table-desctop font-bold text-base" />
          )}
          {showPoolType && <UI_PoolIcon styleType="icon-text-center" label={res.pool_type} labelClassName="text-xs" />}
        </div>
      )}

      {/* TIME */}
      <div className="self-center text-right pl-4">
        <UI_SwimmerTimeCell
          time={res.time}
          time_split={res.time_split}
          time_fail={res.time_fail}
          time_fail_note={res.time_fail_note}
          firstLineClassName="text-[21px] font-bold tabular-nums tracking-tight flex justify-start"
          secondLineClassName="text-xs justify-start"
          isRecordHolder={isRecordTime}
          recordKind={recordTimeMark?.kind ?? (isMastersResult ? 'masters' : 'age')}
          recordScope={recordTimeMark?.scope ?? undefined}
          quality={res.suspect_reason ? { kind: 'protocol', reason: res.suspect_reason } : null}
          qualityMarker="chip"
        />
        {isSeasonBestTime && <UI_SeasonBestBadge className="mt-0.5" />}
      </div>

      {/* LEVEL (gauge) */}
      <div className="self-center flex justify-center">
        <UI_NormativeLevelIcon
          levelName={levelInfo.currentLevel}
          styleType="gauge"
          styleSize="size-2"
          className="text-xs"
          styleName={res.event_style_name}
          styleLen={res.event_style_len}
          poolType={res.pool_type}
          isMasters={isMastersResult}
          normativeAgeGroup={levelInfo.normativeAgeGroup}
          progressPercent={levelInfo.progressToNextLevel}
          nextTime={levelInfo.nextTime}
        />
      </div>

      {/* PTS */}
      {hasInternationalPoints && (
        <div className="self-center text-right">
          <div className="text-base font-extrabold text-[var(--theme-mode-text)] tabular-nums leading-none">{HelperResults.pointsLabel(res)}</div>
          <div className="text-[8.5px] font-bold tracking-wide text-[var(--theme-mode-text-muted)] mt-0.5">PTS</div>
        </div>
      )}

      {/* ADD VIDEO — отдельная колонка справа, под кнопкой режима в шапке. Пустая, пока
          режим выключен или строка не подходит (эстафета, нет id результата). */}
      {showAddVideo && (
        <div className="self-center flex justify-center">
          {onAddVideo && (
            <button
              type="button"
              title="Add video"
              aria-label="Add video"
              onClick={onAddVideo}
              className="flex items-center justify-center w-10 h-10 rounded-full border border-[var(--theme-mode-border)] bg-[var(--theme-mode-surface)] text-[var(--theme-mode-accent-on-surface)] transition-colors hover:bg-[var(--theme-primary)] hover:text-[var(--theme-mode-accent-text)] hover:border-transparent"
            >
              <UI_AddVideoIcon size={20} />
            </button>
          )}
        </div>
      )}
    </div>
  );
};

export default ResultsTableDesktop;
