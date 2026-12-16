import React, { useEffect, useRef, useState } from 'react';
import { useAuth } from '../../../hooks/useAuth';
import { useProfileSetup, profileSubtitle, STEP_TITLES, type ProfileSetup } from '../../../hooks/useProfileSetup';
import LoginModal from '../login-modal/login-modal';
import UI_BrandMark from '../mix/brand-mark/brand-mark';
import UI_ModeToggle from '../mix/mode-toggle/mode-toggle';
import { routes } from '../../../utils/routes';
import { PAGE_CONTAINER } from '../../../utils/layout';

/**
 * AppTopbar — глобальная полоса навигации + auth (design_handoff_topbar/README.md).
 * Ставится на все страницы, КРОМЕ главной (home.html остаётся с HomeHeader).
 * Цвета полосы — токены --theme-topbar-* (index.css), деривируются из активной темы.
 *
 * Auth: компонент сам дёргает useAuth() (модульный синглтон, один /auth/me на
 * страницу) — пропсы user/onLogin/onLogout НЕобязательные override'ы для случаев,
 * когда страница хочет управлять auth снаружи. Хендофф писался до useAuth-синглтона.
 */

export type TopbarActivePage = 'home' | 'competitions' | 'groups' | 'h2h' | 'season-best' | 'normatives' | 'records' | 'about';

export interface AppTopbarProps {
  /** Активный пункт. Не передан (results_main) — ни один пункт не подсвечен. */
  active?: TopbarActivePage;
  /** Override auth-состояния; по умолчанию компонент читает useAuth() сам. */
  user?: { name: string; avatarUrl?: string } | null;
  onLogin?: () => void;
  onLogout?: () => void;
  /**
   * Переключатель Light/Dark (у гостя — кнопка рядом с Login, у вошедшего — пункт меню).
   * `false` — у страницы без тёмной темы (About): кнопка там ничего бы не меняла.
   */
  modeToggle?: boolean;
}

/** Пункты навигации. Пункт без `href` рендерится неактивным span (сейчас таких нет). */
const NAV_LINKS: { label: string; href?: string; key?: TopbarActivePage }[] = [
  { label: 'Home', href: routes.home(), key: 'home' },
  { label: 'Competitions', href: routes.competitionsList(), key: 'competitions' },
  { label: 'Groups', href: routes.groupsList(), key: 'groups' },
  // Пустой `/h2h` — законный адрес: обе стороны выбираются прямо на экране, поэтому пункт
  // ведёт именно туда, а не требует сперва найти пловца (решение Влада 03.09.2026).
  { label: 'Head to head', href: routes.h2h(), key: 'h2h' },
  // Без параметров: сезон страница берёт витринный с сервера, срез выбирается на экране.
  { label: 'Season best', href: routes.seasonBest(), key: 'season-best' },
  // Без параметров: страница сама откроет вольный стиль в 25-метровом бассейне.
  { label: 'Normatives', href: routes.normatives(), key: 'normatives' },
  // Пустой `/records` — законный адрес: дисциплина выбирается на самом экране, и без
  // параметров страница открывает 50 вольным (11.2.2).
  { label: 'Records', href: routes.records(), key: 'records' },
  { label: 'About', href: routes.about(), key: 'about' },
];

function TopbarLogo() {
  return (
    <a href={routes.home()} className="flex shrink-0 items-center gap-2 no-underline">
      <UI_BrandMark className="h-[26px] w-[26px]" />
      <span className="text-[11px] font-black tracking-[0.22em] text-[var(--theme-topbar-text)]">
        SWIM<span className="text-[var(--theme-topbar-accent)]">HUB</span>
      </span>
    </a>
  );
}

/** Аватар: картинка или кружок-инициал на accent-фоне (30px по хендоффу). */
function TopbarAvatar({ name, avatarUrl, size }: { name: string; avatarUrl: string | null; size: number }) {
  if (avatarUrl) {
    return (
      <img
        src={avatarUrl}
        alt=""
        referrerPolicy="no-referrer"
        className="rounded-full border border-[var(--theme-topbar-text-muted)]"
        style={{ width: size, height: size }}
      />
    );
  }
  return (
    <span
      className="flex items-center justify-center rounded-full bg-[var(--theme-topbar-accent)] font-black text-[var(--theme-topbar-accent-text)]"
      style={{ width: size, height: size, fontSize: size * 0.45 }}
    >
      {(name || '?').charAt(0).toUpperCase()}
    </span>
  );
}

/**
 * Точка «профиль не настроен» на аватаре (хендофф set-up-profile 1a): 9px цвета текста полосы
 * с кольцом цвета полосы — отделяет её от аватара на любой теме. Видна, пока виден пункт
 * «Set up profile».
 */
function SetupDot({ warn }: { warn?: boolean }) {
  // `warn` — появился новый шаг (хендофф ex2, 3b): точка жёлтая.
  return (
    <span
      aria-hidden="true"
      className={`absolute right-[-1px] top-[-1px] h-[9px] w-[9px] rounded-full shadow-[0_0_0_2px_var(--theme-topbar-bg)] ${
        warn ? 'bg-[var(--theme-topbar-warn)]' : 'bg-[var(--theme-topbar-text)]'
      }`}
    />
  );
}

/** Залитый круг с галочкой («профиль готов») или с «!» («новое поле») — 16px, хендофф ex2. */
function StatusCircle({ kind }: { kind: 'ok' | 'warn' }) {
  return (
    <svg width="16" height="16" viewBox="0 0 16 16" aria-hidden="true" className="shrink-0">
      <circle cx="8" cy="8" r="8" fill={kind === 'ok' ? 'var(--theme-topbar-ok)' : 'var(--theme-topbar-warn)'} />
      {kind === 'ok' ? (
        <path d="M4.6 8.3l2.2 2.2 4.6-4.8" fill="none" stroke="var(--theme-topbar-bg)" strokeWidth="1.8" strokeLinecap="round" strokeLinejoin="round" />
      ) : (
        <>
          <path d="M8 4.2v4.6" stroke="var(--theme-topbar-bg)" strokeWidth="1.8" strokeLinecap="round" />
          <circle cx="8" cy="11.4" r="1.05" fill="var(--theme-topbar-bg)" />
        </>
      )}
    </svg>
  );
}

/**
 * Тихий пункт «My profile» (хендофф set-up-profile-ex2, 3b) — первым в меню, когда «Set up profile»
 * не нужен: всё заполнено или закрыто Dismiss. Без фона, по hover — как соседние пункты. Под
 * заголовком — роли из опроса через « · ». Ведёт на /setup-profile: там итог «You're all set».
 * Галочка — только у заполненного; после Dismiss с незаполненным — без значка.
 */
function MyProfileItem({ subtitle, complete, mobile }: { subtitle: string; complete: boolean; mobile?: boolean }) {
  return (
    <a
      href={routes.setupProfile()}
      className={`mb-[2px] flex items-center gap-2 no-underline transition-colors hover:bg-[color-mix(in_srgb,var(--theme-topbar-accent)_16%,transparent)] ${
        mobile ? 'rounded-[10px] px-4 py-[10px]' : 'rounded-[8px] px-3 py-[9px]'
      }`}
    >
      {complete && <StatusCircle kind="ok" />}
      <span className="min-w-0 flex-1">
        <span className={`block font-bold text-[var(--theme-topbar-text)] ${mobile ? 'text-[14px]' : 'text-[13px]'}`}>My profile</span>
        <span className="block truncate text-[11px] text-[color-mix(in_srgb,var(--theme-topbar-text)_78%,transparent)]">{subtitle}</span>
      </span>
    </a>
  );
}

/** Разделитель перед Sign out (хендофф ex2, 3b). */
function MenuDivider() {
  return <div aria-hidden="true" className="mx-2 my-1 h-px bg-[color-mix(in_srgb,var(--theme-topbar-text)_12%,transparent)]" />;
}

/**
 * Пункт «Set up profile» с прогрессом — первым в меню пользователя, пока шаги не сделаны и не
 * нажат Dismiss (docs/plans/profile-setup-plan.md §4). Фон — как hover соседних пунктов, чтобы
 * пункт читался «уже подсвеченным». `mobile` — отступы и скругление пунктов бургера.
 *
 * Отступление от хендоффа (S5, замер по 9 темам × 2 режима): счётчик «0/3» хендофф красил
 * `--theme-topbar-accent`, а на этой подложке акцент даёт 2.4–2.5 в competition-blue и training*
 * — цифры текстом цвета полосы, акцент остался у заливки полоски. Подсказка: `-text-muted`
 * в тёмных режимах давала 3.8–4.3 на 11px — взят текст полосы на 78%.
 */
function SetupProfileItem({ done, total, newTitle, mobile }: { done: number; total: number; newTitle?: string; mobile?: boolean }) {
  const pct = total > 0 ? Math.round((done / total) * 100) : 0;
  return (
    <a
      href={routes.setupProfile()}
      className={`mb-[2px] flex flex-col gap-[6px] bg-[color-mix(in_srgb,var(--theme-topbar-accent)_16%,transparent)] no-underline ${
        mobile ? 'rounded-[10px] px-4 py-[10px]' : 'rounded-[8px] px-3 py-[9px]'
      }`}
    >
      <span className="flex items-center gap-[6px]">
        {/* Новый шаг после завершения (хендофф ex2, 3b) — жёлтый «!». */}
        {newTitle && <StatusCircle kind="warn" />}
        <span className={`flex-1 font-bold text-[var(--theme-topbar-text)] ${mobile ? 'text-[14px]' : 'text-[13px]'}`}>
          Set up profile
        </span>
        <span className="text-[12px] font-bold text-[var(--theme-topbar-text)]">
          {done}/{total}
        </span>
      </span>
      <span
        className="block h-[3px] rounded-[2px] bg-[color-mix(in_srgb,var(--theme-topbar-text)_14%,transparent)]"
        role="progressbar"
        aria-valuemin={0}
        aria-valuemax={total}
        aria-valuenow={done}
        aria-label="Profile setup progress"
      >
        <span className="block h-full rounded-[2px] bg-[var(--theme-topbar-accent)]" style={{ width: `${pct}%` }} />
      </span>
      <span className="text-[11px] leading-[1.35] text-[color-mix(in_srgb,var(--theme-topbar-text)_78%,transparent)]">
        {newTitle ? `New: ${newTitle}` : 'Add yourself, your club and group'}
      </span>
    </a>
  );
}

/**
 * Первый пункт меню про профиль: «Set up profile» (нужно заполнить; «New: …», если появился
 * новый шаг) или тихий «My profile». null — статуса ещё нет (гость, загрузка, override).
 */
function ProfileMenuItem({ setup, mobile }: { setup: ProfileSetup | null; mobile?: boolean }) {
  if (!setup) return null;
  if (setup.visible) {
    const newKey = setup.newSteps[0];
    return <SetupProfileItem done={setup.done} total={setup.total} newTitle={newKey ? STEP_TITLES[newKey] : undefined} mobile={mobile} />;
  }
  return <MyProfileItem subtitle={profileSubtitle(setup)} complete={setup.complete} mobile={mobile} />;
}

function TopbarNavItem({
  link,
  active,
  mobile,
  onSelect,
}: {
  link: (typeof NAV_LINKS)[number];
  active?: TopbarActivePage;
  mobile?: boolean;
  onSelect?: () => void;
}) {
  const isActive = !!link.key && link.key === active;
  if (mobile) {
    const cls =
      'flex items-center rounded-[10px] px-4 py-[12px] text-[15px] font-extrabold no-underline transition-colors';
    if (!link.href) {
      return <span className={`${cls} cursor-default text-[var(--theme-topbar-text-muted)]`}>{link.label}</span>;
    }
    return (
      <a
        href={link.href}
        onClick={onSelect}
        className={`${cls} ${
          isActive ? 'text-[var(--theme-topbar-text)] bg-[color-mix(in_srgb,var(--theme-topbar-accent)_16%,transparent)]' : 'text-[var(--theme-topbar-text-muted)] hover:text-[var(--theme-topbar-text)]'
        }`}
      >
        {link.label}
      </a>
    );
  }
  // Десктоп: активный пункт — текст + underline 2px accent; высота полосы 46px,
  // underline рисуем border-b на всю высоту пункта, чтобы прижался к низу полосы.
  const base = 'flex h-[46px] items-center border-b-2 text-[13px] font-bold no-underline transition-colors';
  if (!link.href) {
    return (
      <span className={`${base} cursor-default border-transparent text-[var(--theme-topbar-text-muted)]`}>
        {link.label}
      </span>
    );
  }
  return (
    <a
      href={link.href}
      className={`${base} ${
        isActive
          ? 'border-[var(--theme-topbar-accent)] text-[var(--theme-topbar-text)]'
          : 'border-transparent text-[var(--theme-topbar-text-muted)] hover:text-[var(--theme-topbar-text)]'
      }`}
    >
      {link.label}
    </a>
  );
}

function AppTopbar({ active, user, onLogin, onLogout, modeToggle = true }: AppTopbarProps) {
  const auth = useAuth();
  const [menuOpen, setMenuOpen] = useState(false);
  const [loginOpen, setLoginOpen] = useState(false);
  const [userMenuOpen, setUserMenuOpen] = useState(false);
  const userMenuRef = useRef<HTMLDivElement>(null);

  // Override-пропсы: user !== undefined → auth-состояние управляется снаружи.
  const overridden = user !== undefined;
  const authLoading = overridden ? false : auth.loading;
  const isAuthenticated = overridden ? user !== null : auth.isAuthenticated;
  const userName = overridden ? user?.name || 'User' : auth.displayName || auth.email || 'User';
  const avatarUrl = overridden ? user?.avatarUrl || null : auth.avatarUrl;

  // «Set up profile»: только для своего входа (при override шапка не знает, чей профиль).
  const { setup } = useProfileSetup();
  const showSetup = !overridden && isAuthenticated && !!setup?.visible;
  // Статус профиля для первого пункта меню («Set up profile» / «My profile») — только свой вход.
  const profileSetup = !overridden && isAuthenticated ? setup : null;

  // Клик мимо дропдауна закрывает его (эталон — home-header.tsx).
  useEffect(() => {
    if (!userMenuOpen) return;
    const onDown = (e: MouseEvent) => {
      if (userMenuRef.current && !userMenuRef.current.contains(e.target as Node)) setUserMenuOpen(false);
    };
    document.addEventListener('mousedown', onDown);
    return () => document.removeEventListener('mousedown', onDown);
  }, [userMenuOpen]);

  const handleLogin = () => {
    if (onLogin) return onLogin();
    setLoginOpen(true);
  };

  const logoutHref = `/auth/logout?returnUrl=${encodeURIComponent(window.location.href)}`;

  const signOutEverywhere = async () => {
    try {
      await fetch('/auth/logout-all', { method: 'POST', credentials: 'include' });
    } finally {
      setUserMenuOpen(false);
      setMenuOpen(false);
      auth.refresh();
    }
  };

  const dropdownItemClass =
    'block w-full rounded-[8px] px-3 py-[9px] text-left text-[13px] font-bold text-[var(--theme-topbar-text)] no-underline transition-colors hover:bg-[color-mix(in_srgb,var(--theme-topbar-accent)_16%,transparent)]';

  // Switch темы: дорожка — рамкой полосы, бегунок — её акцентом. Один на три места: рядом с
  // Login у гостя, строкой в меню аккаунта и в бургере у вошедшего.
  const modeSwitch = modeToggle ? (
    <UI_ModeToggle
      className="border-[color-mix(in_srgb,var(--theme-topbar-text)_18%,transparent)]"
      knobClassName="bg-[var(--theme-topbar-accent)]"
    />
  ) : null;

  const authBlock = authLoading ? null : !isAuthenticated ? (
    <button
      type="button"
      className="rounded-[8px] bg-[var(--theme-topbar-accent)] px-3.5 py-[6px] text-[12px] font-extrabold text-[var(--theme-topbar-accent-text)] transition-opacity hover:opacity-90"
      onClick={handleLogin}
    >
      Login
    </button>
  ) : (
    <div className="relative" ref={userMenuRef}>
      <button
        type="button"
        className="flex items-center gap-2"
        aria-haspopup="menu"
        aria-expanded={userMenuOpen}
        onClick={() => setUserMenuOpen((open) => !open)}
      >
        <span className="relative flex">
          <TopbarAvatar name={userName} avatarUrl={avatarUrl} size={30} />
          {showSetup && <SetupDot warn={(setup?.newSteps.length ?? 0) > 0} />}
        </span>
        <span className="hidden max-w-[140px] truncate text-[12px] font-bold text-[var(--theme-topbar-text)] sm:block">
          {userName}
        </span>
        <span className="text-[9px] text-[var(--theme-topbar-accent)]">▾</span>
      </button>
      {userMenuOpen && (
        <div className="absolute right-0 top-[40px] w-[210px] rounded-[12px] border border-[color-mix(in_srgb,var(--theme-topbar-text)_18%,transparent)] bg-[var(--theme-topbar-bg)] p-1.5 shadow-[0_18px_44px_rgba(0,0,0,0.45)]">
          <ProfileMenuItem setup={profileSetup} />
          <a href={routes.myMedia()} className={dropdownItemClass}>
            My media
          </a>
          {/* «My groups» переехали сюда из шапки /my-media (хендофф 2a): там это был чип
              рядом с заголовком, а ссылка на соседний раздел — дело меню профиля. */}
          <a href={routes.groupsList()} className={dropdownItemClass}>
            My groups
          </a>
          {/* Своё избранное и пометка «семья» (family-favorites-plan.md) — только здесь. */}
          <a href={routes.myFavorites()} className={dropdownItemClass}>
            My favorites
          </a>
          {/* Напоминания о тренировках через Web Push (web-push-reminders-plan.md). */}
          <a href={routes.reminders()} className={dropdownItemClass}>
            Reminders
          </a>
          {modeSwitch && <div className="px-3 py-[7px]">{modeSwitch}</div>}
          <MenuDivider />
          {onLogout ? (
            <button type="button" className={dropdownItemClass} onClick={() => { setUserMenuOpen(false); onLogout(); }}>
              Sign out
            </button>
          ) : (
            <a href={logoutHref} className={dropdownItemClass}>
              Sign out
            </a>
          )}
          {!onLogout && (
            <button type="button" className={dropdownItemClass} onClick={signOutEverywhere}>
              Sign out everywhere
            </button>
          )}
        </div>
      )}
    </div>
  );

  return (
    // Полоса остаётся LTR и на RTL-страницах (правило хендоффа).
    // data-app-topbar — крючок для тех, кому нужна ВЫСОТА липкой полосы (стики-бар
    // соревнования считает от неё смещение для своих липких строк). Мерить по нему, а не
    // хардкодить 46px: высота задаётся классом ниже и может измениться.
    <header dir="ltr" data-app-topbar className="sticky top-0 z-50 bg-[var(--theme-topbar-bg)]">
      {/* Фон полосы — край-в-край; содержимое в общем контейнере (handoff v2, 5a). */}
      <div className={`${PAGE_CONTAINER} flex h-[46px] items-center justify-between gap-4`}>
        <TopbarLogo />

        {/* Восемь пунктов на 768px в gap-6 не влезают: пункты из двух слов переносились, и
            Login вылезал за край. Поэтому на md зазор теснее, а подписи — в одну строку. */}
        <nav className="hidden items-center gap-2.5 whitespace-nowrap md:flex lg:gap-6" aria-label="Main">
          {NAV_LINKS.map((link) => (
            <TopbarNavItem key={link.label} link={link} active={active} />
          ))}
        </nav>

        <div className="flex items-center gap-2">
          {/* Гостю — кнопка темы рядом с Login; вошедшему она в меню аккаунта. */}
          {!authLoading && !isAuthenticated && modeSwitch}
          {authBlock}
          {/* Бургер (мобильный): nav сворачивается, лого + auth остаются */}
          <button
            type="button"
            className="flex h-9 w-9 flex-col items-end justify-center gap-[4px] md:hidden"
            aria-label={menuOpen ? 'Close menu' : 'Open menu'}
            aria-expanded={menuOpen}
            onClick={() => setMenuOpen((open) => !open)}
          >
            {menuOpen ? (
              <span className="w-full text-center text-[17px] font-bold leading-none text-[var(--theme-topbar-text)]">✕</span>
            ) : (
              <>
                <span className="h-[2px] w-[19px] rounded-[2px] bg-[var(--theme-topbar-text)]" />
                <span className="h-[2px] w-[13px] rounded-[2px] bg-[var(--theme-topbar-text)]" />
              </>
            )}
          </button>
        </div>
      </div>

      {menuOpen && (
        <div className="absolute left-2 right-2 top-[50px] rounded-[14px] border border-[color-mix(in_srgb,var(--theme-topbar-text)_18%,transparent)] bg-[var(--theme-topbar-bg)] p-2 shadow-[0_18px_44px_rgba(0,0,0,0.45)] md:hidden">
          {NAV_LINKS.map((link) => (
            <TopbarNavItem key={link.label} link={link} active={active} mobile onSelect={() => setMenuOpen(false)} />
          ))}
          {!authLoading && !isAuthenticated && (
            <div className="mt-2 border-t border-[color-mix(in_srgb,var(--theme-topbar-text)_18%,transparent)] pt-2">
              <button
                type="button"
                className="w-full rounded-[10px] bg-[var(--theme-topbar-accent)] px-4 py-[10px] text-[14px] font-extrabold text-[var(--theme-topbar-accent-text)]"
                onClick={() => { setMenuOpen(false); handleLogin(); }}
              >
                Login
              </button>
            </div>
          )}
          {!authLoading && isAuthenticated && (
            <div className="mt-2 border-t border-[color-mix(in_srgb,var(--theme-topbar-text)_18%,transparent)] pt-1">
              <div className="flex items-center gap-3 px-4 py-[8px]">
                <TopbarAvatar name={userName} avatarUrl={avatarUrl} size={28} />
                <span className="truncate text-[13px] font-extrabold text-[var(--theme-topbar-text)]">{userName}</span>
              </div>
              <ProfileMenuItem setup={profileSetup} mobile />
              <a
                href={routes.myMedia()}
                className="block rounded-[10px] px-4 py-[10px] text-[14px] font-extrabold text-[var(--theme-topbar-text)] no-underline transition-colors hover:bg-[color-mix(in_srgb,var(--theme-topbar-accent)_16%,transparent)]"
              >
                My media
              </a>
              <a
                href={routes.myFavorites()}
                className="block rounded-[10px] px-4 py-[10px] text-[14px] font-extrabold text-[var(--theme-topbar-text)] no-underline transition-colors hover:bg-[color-mix(in_srgb,var(--theme-topbar-accent)_16%,transparent)]"
              >
                My favorites
              </a>
              <a
                href={routes.reminders()}
                className="block rounded-[10px] px-4 py-[10px] text-[14px] font-extrabold text-[var(--theme-topbar-text)] no-underline transition-colors hover:bg-[color-mix(in_srgb,var(--theme-topbar-accent)_16%,transparent)]"
              >
                Reminders
              </a>
              {modeSwitch && <div className="px-4 py-[8px]">{modeSwitch}</div>}
              <MenuDivider />
              {onLogout ? (
                <button
                  type="button"
                  className="block w-full rounded-[10px] px-4 py-[10px] text-left text-[14px] font-extrabold text-[var(--theme-topbar-text)] transition-colors hover:bg-[color-mix(in_srgb,var(--theme-topbar-accent)_16%,transparent)]"
                  onClick={() => { setMenuOpen(false); onLogout(); }}
                >
                  Sign out
                </button>
              ) : (
                <>
                  <a
                    href={logoutHref}
                    className="block rounded-[10px] px-4 py-[10px] text-[14px] font-extrabold text-[var(--theme-topbar-text)] no-underline transition-colors hover:bg-[color-mix(in_srgb,var(--theme-topbar-accent)_16%,transparent)]"
                  >
                    Sign out
                  </a>
                  <button
                    type="button"
                    className="block w-full rounded-[10px] px-4 py-[10px] text-left text-[14px] font-extrabold text-[var(--theme-topbar-text)] transition-colors hover:bg-[color-mix(in_srgb,var(--theme-topbar-accent)_16%,transparent)]"
                    onClick={signOutEverywhere}
                  >
                    Sign out everywhere
                  </button>
                </>
              )}
            </div>
          )}
        </div>
      )}

      {/* Свой стейт модалки, как в HomeHeader — работает без LoginModalProvider */}
      {!overridden && <LoginModal open={loginOpen} onClose={() => setLoginOpen(false)} onLoggedIn={() => auth.refresh()} />}
    </header>
  );
}

export default AppTopbar;
