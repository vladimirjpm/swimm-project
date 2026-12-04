import React from 'react';
import UI_MedalIcon from '../../components/mix/medal-icon/medal-icon';
import UI_NormativeLevelIcon from '../../components/mix/normative-level-icon/normative-level-icon';
import UI_SwimmerIdentityHero from '../../components/mix/swimmer-identity/swimmer-identity-hero';
import type { SwimmerProfile } from '../use-swimmer-profile';
import type { SwimmerSummary } from '../use-swimmer-page';
import type { NormativeLevelInfo } from '../../../utils/interfaces/normative-level-info';
import PeriodChip from './kpi-popups/period-chip';

/** Разряд плитки + заплыв, по которому он считан (попапу норматива нужна дисциплина). */
export type HeroLevel = NormativeLevelInfo & {
  swim: { stroke: string; distance: string; poolType?: string; resultId?: number; date?: string };
};

/** Какую плитку нажали — страница открывает по этому попап (этап К3). */
export type HeroKpiKind = 'activity' | 'medals' | 'level';

/**
 * Шапка страницы спортсмена (BLOCKS.md §1–2, вариант 2a «Card DNA»).
 *
 * Устройство десктопа: аватар с флагом и действиями | имя и мета | KPI-плитки.
 * В мобайле KPI уезжают отдельным рядом под баром.
 *
 * Сама идентичность (аватар, имя, возраст, клуб, ♡/★) живёт в общем
 * `UI_SwimmerIdentityHero` — том же семействе, что карточка-попап и будущий мини-вариант.
 * Здесь остались ЦИФРЫ страницы: KPI-плитки, медали, разряд, достижения — они приезжают
 * в шапку слотом `aside`.
 *
 * Плитки — настоящие кнопки, все три следуют за каруселью сезонов. У каждой сверху чип
 * периода; когда выбран сезон и карьера от него отличается — снизу золотая строка «∞ за всё
 * время». Хендофф: `!design_handoff/design_handoff_swimmer_hero_kpi/README.md` §1.
 */

/**
 * Вход плитки достижений. Правила, что и когда показывать, — в
 * `docs/swimmer-achievements-tile.md`; здесь только отрисовка.
 */
export interface HeroAchievements {
  /** Подпись периода: «All time» либо метка сезона («2025/26»). */
  scopeLabel: string;
  /**
   * Рекорды ВЫБРАННОГО ПЕРИОДА: при сезоне — установленные в этом сезоне (`record.season`),
   * при ∞ — все (`recordsHeld`).
   */
  records: number;
  /**
   * Season bests выбранного периода: SB сезона (`/season-ranks`) либо при ∞ — всех сезонов.
   * null — неизвестно (при ∞ ответ не пришёл или запрос упал): счётчик SB не рисуется.
   */
  seasonBests: number | null;
  /** Рекорды за всё время — для золотой строки. */
  careerRecords: number;
  /** SB за всё время (`/season-best-titles`); null — ответ ещё не пришёл (или упал). */
  careerSeasonBests: number | null;
  /** `/season-best-titles` упал: золотая строка показывает то, что известно, — без SB. */
  careerSeasonBestsError: boolean;
}

interface Props {
  profile: SwimmerProfile;
  /** Сводка выбранного периода (сезон карусели или карьера). */
  summary: SwimmerSummary | null;
  /** Сводка за карьеру — для золотой строки; null, пока не доехала. */
  careerSummary: SwimmerSummary | null;
  /** Сезон карусели; null — выбрано ∞. */
  season: number | null;
  /** Лучший разряд выбранного периода (нормативы клиентские). */
  level: HeroLevel | null;
  /** Лучший разряд за карьеру — для золотой строки. */
  careerLevel: HeroLevel | null;
  achievements: HeroAchievements;
  /**
   * Цифры плитки ещё не относятся к выбранному периоду (ответ нового сезона не пришёл):
   * вместо старых чисел — спокойный прочерк той же высоты, без золотой строки.
   */
  pending: Record<HeroKpiKind, boolean>;
  onOpen: (kind: HeroKpiKind) => void;
}

// '—' — хелпер так помечает «норматива не выполнено»; для плитки это тот же прочерк, что и пустой сезон.
const hasLevel = (l: HeroLevel | null): l is HeroLevel =>
  !!l && l.currentLevel !== 'none' && l.currentLevel !== '—';

/** Золотая строка «за всё время» под подписью плитки. */
function CareerRow({ children }: { children: React.ReactNode }) {
  return (
    <span className="deep-kpi-career">
      <span className="deep-kpi-career__tag">
        ∞<span className="deep-kpi-career__tag-text"> ALL TIME</span>
      </span>
      {children}
    </span>
  );
}

/** Одна плитка-кнопка: чип · центр · подпись · (золотая строка). */
function Tile({ kind, season, label, career, pending, onOpen, children }: {
  kind: HeroKpiKind;
  pending: boolean;
  season: number | null;
  label: string;
  career: React.ReactNode;
  onOpen: (kind: HeroKpiKind) => void;
  children: React.ReactNode;
}) {
  return (
    <button
      type="button"
      className={`deep-kpi-tile${season == null ? ' deep-kpi-tile--all' : ''}`}
      onClick={() => onOpen(kind)}
      aria-busy={pending || undefined}
    >
      <PeriodChip season={season} />
      <span className="deep-kpi-body">
        {pending ? <span className="deep-kpi-value deep-kpi-value--empty" aria-label="Loading">…</span> : children}
      </span>
      <span className="deep-kpi-label">{label}</span>
      {!pending && career != null && <CareerRow>{career}</CareerRow>}
    </button>
  );
}

/** Одна цифра плитки достижений: значение сверху, подпись под ним. */
function Stat({ value, caption, gold = false, title, empty = false }: {
  value: React.ReactNode; caption: string; gold?: boolean; title?: string; empty?: boolean;
}) {
  return (
    <span className="deep-achv__stat" title={title}>
      <span
        className={`deep-achv__num${gold ? ' deep-achv__num--gold' : ''}${empty ? ' deep-achv__num--empty' : ''}`}
      >
        {value}
      </span>
      <span className="deep-achv__cap">{caption}</span>
    </span>
  );
}

/** «🏆 3 · SB 5» — нулевой счётчик не рисуется (§2 docs/swimmer-achievements-tile.md). */
function AchievementsInline({ records, seasonBests }: { records: number; seasonBests: number }) {
  return (
    <span className="deep-kpi-career__val">
      {records > 0 && <>🏆 {records}</>}
      {records > 0 && seasonBests > 0 && ' · '}
      {seasonBests > 0 && <>SB {seasonBests}</>}
    </span>
  );
}

/** «12 meets · 1,340 pts»; на телефоне слова прячутся, как в золотой строке. */
function ActivityInline({ summary, className }: { summary: SwimmerSummary; className: string }) {
  return (
    <span className={className}>
      {summary.competitionCount}
      <span className="deep-kpi-career__word"> meets</span>
      {' · '}
      {summary.points.toLocaleString('en-US')}
      <span className="deep-kpi-career__word"> pts</span>
    </span>
  );
}

/**
 * Первая плитка (правила — docs/swimmer-achievements-tile.md, доработка 04.12.2026).
 * Тело — про ВЫБРАННЫЙ ПЕРИОД: есть рекорды и/или SB периода — крупно они, мелко старты и
 * очки; нет — крупно старты и очки. Золотая строка — про КАРЬЕРУ: рекорды и SB за всё время,
 * а у пловца без них — старты и очки за карьеру.
 */
function AchievementsTile({ a, summary, careerSummary, season, pending, onOpen }: {
  pending: boolean;
  a: HeroAchievements;
  summary: SwimmerSummary | null;
  careerSummary: SwimmerSummary | null;
  season: number | null;
  onOpen: (kind: HeroKpiKind) => void;
}) {
  const seasonBests = a.seasonBests ?? 0;
  const hasAny = a.records > 0 || seasonBests > 0;
  const noSwims = !!summary && summary.competitionCount === 0 && summary.points === 0;
  const periodWord = season == null ? 'all time' : `season ${a.scopeLabel}`;

  // Золотая строка — только при сезоне и когда карьера отличается от сезона. Сначала рекорды
  // и SB за всё время; совпали с сезонными (всё взято в этом сезоне) или их нет вовсе — старты
  // и очки за карьеру, если отличаются. SB неизвестен (запрос упал) — строка без него, по тому,
  // что известно; ещё грузится — строки нет.
  let career: React.ReactNode = null;
  const careerKnown = a.careerSeasonBests != null || a.careerSeasonBestsError;
  if (season != null && careerKnown) {
    const careerSb = a.careerSeasonBests ?? 0;
    const careerHasAny = a.careerRecords > 0 || careerSb > 0;
    const achievementsDiffer = a.careerRecords !== a.records
      || (a.careerSeasonBests != null && a.careerSeasonBests !== seasonBests);
    if (careerHasAny && achievementsDiffer) {
      career = <AchievementsInline records={a.careerRecords} seasonBests={careerSb} />;
    } else if (summary && careerSummary
      && (careerSummary.competitionCount !== summary.competitionCount
        || careerSummary.points !== summary.points)) {
      career = <ActivityInline summary={careerSummary} className="deep-kpi-career__val" />;
    }
  }

  return (
    <Tile
      kind="activity"
      season={season}
      label={hasAny ? 'Achievements' : 'Activity'}
      career={career}
      pending={pending}
      onOpen={onOpen}
    >
      {hasAny ? (
        <span className="deep-achv-col">
          {/* Два счётчика + строка активности: на телефоне подписи под числами прячутся
              (`--pair`), иначе плитка выше остальных состояний. 🏆 и «SB» говорят сами. */}
          <span className={`deep-achv${a.records > 0 && seasonBests > 0 ? ' deep-achv--pair' : ''}`}>
            {a.records > 0 && (
              <Stat
                value={<>🏆 {a.records}</>}
                caption={a.records === 1 ? 'record' : 'records'}
                gold
                title={`Official records set — ${periodWord}`}
              />
            )}
            {seasonBests > 0 && (
              <Stat
                value={<>SB {seasonBests}</>}
                caption={seasonBests === 1 ? 'season best' : 'season bests'}
                gold
                title={`Fastest in the age group — ${periodWord}`}
              />
            )}
          </span>
          {summary && <ActivityInline summary={summary} className="deep-achv__sub" />}
        </span>
      ) : (
        <span className="deep-achv">
          <Stat value={summary ? summary.competitionCount : '—'} caption="meets" empty={noSwims} />
          <Stat
            value={summary ? summary.points.toLocaleString('en-US') : '—'}
            caption="points"
            empty={noSwims}
          />
        </span>
      )}
    </Tile>
  );
}

function MedalsRow({ summary, size }: { summary: SwimmerSummary | null; size: 'medal-16' | 'medal-24' }) {
  return (
    <span className={size === 'medal-16' ? 'deep-kpi-medals deep-kpi-medals--mini' : 'deep-kpi-medals'}>
      {/* Нулевые номиналы приглушены, а не спрятаны: пустая полка это тоже факт (§2). */}
      {(['1', '2', '3'] as const).map((place, i) => {
        const count = summary
          ? [summary.medals.gold, summary.medals.silver, summary.medals.bronze][i]
          : 0;
        return (
          <span key={place} className={count > 0 ? '' : 'deep-medal--empty'}>
            <UI_MedalIcon
              place={place}
              styleType="icon-place"
              styleSize={size}
              placeReplace={String(count)}
            />
          </span>
        );
      })}
    </span>
  );
}

function sameMedals(a: SwimmerSummary, b: SwimmerSummary): boolean {
  return a.medals.gold === b.medals.gold && a.medals.silver === b.medals.silver
    && a.medals.bronze === b.medals.bronze;
}

function sameLevel(a: HeroLevel | null, b: HeroLevel | null): boolean {
  if (!hasLevel(a) || !hasLevel(b)) return !hasLevel(a) && !hasLevel(b);
  return a.currentLevel === b.currentLevel && (a.normativeAgeGroup ?? '') === (b.normativeAgeGroup ?? '');
}

function Kpi({ summary, careerSummary, season, level, careerLevel, achievements, pending, onOpen }: {
  pending: Record<HeroKpiKind, boolean>;
  summary: SwimmerSummary | null;
  careerSummary: SwimmerSummary | null;
  season: number | null;
  level: HeroLevel | null;
  careerLevel: HeroLevel | null;
  achievements: HeroAchievements;
  onOpen: (kind: HeroKpiKind) => void;
}) {
  const medalsCareer = season != null && summary && careerSummary && !sameMedals(summary, careerSummary)
    ? <MedalsRow summary={careerSummary} size="medal-16" />
    : null;

  const levelCareer = season != null && hasLevel(careerLevel) && !sameLevel(level, careerLevel)
    ? (
      <span className="deep-kpi-career__gauge">
        <UI_NormativeLevelIcon
          levelName={careerLevel.currentLevel}
          styleType="gauge"
          styleSize="size-2"
          isMasters={!!careerLevel.normativeAgeGroup}
          normativeAgeGroup={careerLevel.normativeAgeGroup}
          progressPercent={careerLevel.progressToNextLevel}
          showProgress
          disableClick
          colorOverride="var(--deep-gold)"
        />
      </span>
    )
    : null;

  return (
    <div className="deep-kpi-row">
      <AchievementsTile
        a={achievements}
        summary={summary}
        careerSummary={careerSummary}
        season={season}
        pending={pending.activity}
        onOpen={onOpen}
      />

      <Tile kind="medals" season={season} label="Medals" career={medalsCareer} pending={pending.medals} onOpen={onOpen}>
        <MedalsRow summary={summary} size="medal-24" />
      </Tile>

      <Tile kind="level" season={season} label="Level" career={levelCareer} pending={pending.level} onOpen={onOpen}>
        <span className="deep-kpi-level">
          {hasLevel(level) ? (
            <UI_NormativeLevelIcon
              levelName={level.currentLevel}
              styleType="gauge"
              styleSize="size-2"
              // Полоса мастерса под дугой — тот же признак, что в строках результата.
              isMasters={!!level.normativeAgeGroup}
              normativeAgeGroup={level.normativeAgeGroup}
              progressPercent={level.progressToNextLevel}
              showProgress
              // Клик по плитке — её собственный (попап К3): старый попап норматива не нужен,
              // а подсказка «% to next» (над дугой) под overflow плитки обрезалась бы — nextTime
              // не передаём. Данные заплыва (`level.swim`) остаются в HeroLevel для попапа К3.
              disableClick
              colorOverride={season == null ? 'var(--deep-gold)' : undefined}
            />
          ) : (
            <span className="deep-kpi-value deep-kpi-value--empty">—</span>
          )}
        </span>
      </Tile>
    </div>
  );
}

function SwimmerHero({
  profile, summary, careerSummary, season, level, careerLevel, achievements, pending, onOpen,
}: Props) {
  return (
    <UI_SwimmerIdentityHero
      identity={{
        id: profile.id,
        name: profile.fullName,
        birthYear: profile.birthYear,
        ageInSeason: profile.ageInSeason,
        clubName: profile.clubName,
        clubId: profile.clubId,
        clubHistory: profile.clubHistory,
        countryCode: profile.countryCode,
        avatarUrl: profile.avatarUrl,
        gender: profile.gender,
      }}
      chips={(
        <>
          {profile.ageGroup && (
            <span className="deep-chip deep-chip--accent">
              {profile.ageGroup.badge ? `${profile.ageGroup.badge} · ` : ''}{profile.ageGroup.label}
            </span>
          )}
          {(profile.programs ?? []).includes('open') && (
            <span className="deep-chip deep-chip--ow">🌊 open water</span>
          )}
          {profile.origin === 'local' && <span className="deep-chip">local</span>}
        </>
      )}
      aside={(
        <Kpi
          summary={summary}
          careerSummary={careerSummary}
          season={season}
          level={level}
          careerLevel={careerLevel}
          achievements={achievements}
          pending={pending}
          onOpen={onOpen}
        />
      )}
    />
  );
}

export default SwimmerHero;
