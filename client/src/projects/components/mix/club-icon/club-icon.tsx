import { useClubNow } from '../club-now/club-now';
import './club-icon.css';
import { useAppDispatch } from '../../../../store/store';
import React, { useEffect, useMemo, useState } from 'react';
import { routes } from '../../../../utils/routes';

type ClubIconsManifest = {
  files?: string[];
};

let clubIconsManifestPromise: Promise<Set<string> | null> | null = null;

const loadClubIconsManifest = (baseUrl: string) => {
  if (clubIconsManifestPromise) return clubIconsManifestPromise;

  const url = `${baseUrl}data/config/club-icons-manifest.json`;
  clubIconsManifestPromise = fetch(url)
    .then(async (res) => {
      if (!res.ok) return null;
      const json = (await res.json()) as ClubIconsManifest;
      const files = Array.isArray(json?.files) ? json.files : [];
      return new Set(files);
    })
    .catch(() => null);

  return clubIconsManifestPromise;
};

interface UI_ClubIconProps {
  clubName: string;
  /**
   * Id клуба. Задан — эмблема становится ссылкой на /clubs/{id}; не задан — просто картинка
   * (у статических источников и у части агрегатов id клуба в данных нет, см. club_id в ResultDto).
   */
  clubId?: number | null;
  className?: string;
  iconWidth: string;
  styleType?: 'icon-notext' | 'icon-text-bottom' | 'icon-text-right';
  /**
   * Классы подписи с названием (варианты icon-text-*). Задан — ЗАМЕНЯЕТ умолчание целиком:
   * умолчание прибивает кегль `text-2xl` и `w-fit`, с которым обрезка не срабатывает, и в
   * узкой ячейке длинное название вылезает наружу (полоса фильтров, 03.12.2026). `className`
   * до подписи не доходит — он оформляет только обёртку.
   */
  labelClassName?: string;
}

const UI_ClubIcon: React.FC<UI_ClubIconProps> = ({
  clubName,
  clubId,
  className = '',
  iconWidth,
  styleType = 'icon-notext',
  labelClassName,
}) => {
  const labelClass = labelClassName ?? 'w-fit text-2xl truncate overflow-hidden';
  const dispatch = useAppDispatch();

  const base = import.meta.env.BASE_URL;
  // Эмблема — клуба, а не названия: напечатанный под прежним названием клуб (Р97) рисуется
  // своей ТЕКУЩЕЙ эмблемой, если экран положил карту «id → текущее» (ClubNowProvider).
  const logoName = useClubNow(clubName, clubId) ?? clubName;
  const safeClubName = (logoName ?? '').trim();
  const fileBaseName = safeClubName
    .replaceAll(' ', '-')
    .replaceAll('"', '-')
    .replaceAll("'", '-')
    .replaceAll('/', '-')
    .replaceAll('\\', '-')
    .replaceAll('?', '-')
    .replaceAll('#', '-');

  const fallbackSrc = `${base}images/club-icon/no-club.png`;
  const rawFileName = fileBaseName ? `${fileBaseName}.png` : 'no-club.png';
  const iconFileName = fileBaseName ? `${encodeURIComponent(fileBaseName)}.png` : 'no-club.png';
  const imageSrc = `${base}images/club-icon/${iconFileName}`;

  const [resolvedSrc, setResolvedSrc] = useState<string>(imageSrc);

  const resolvedTitle = useMemo(() => clubName, [clubName]);

  useEffect(() => {
    let cancelled = false;

    if (!fileBaseName) {
      setResolvedSrc(fallbackSrc);
      return;
    }

    loadClubIconsManifest(base).then((set) => {
      if (cancelled) return;

      if (!set) {
        setResolvedSrc(imageSrc);
        return;
      }

      if (set.has(rawFileName)) {
        setResolvedSrc(imageSrc);
      } else {
        setResolvedSrc(fallbackSrc);
      }
    });

    return () => {
      cancelled = true;
    };
  }, [base, fallbackSrc, fileBaseName, imageSrc, rawFileName]);
//console.log('imageSrc: ',imageSrc);
  const img = (
    <img
      src={resolvedSrc}
      alt={clubName}
      title={resolvedTitle}
      className={`w-${iconWidth} h-${iconWidth} object-contain`}
      onError={(e) => {
        if (e.currentTarget.src !== fallbackSrc) {
          e.currentTarget.src = fallbackSrc;
        }
      }}
    />
  );

  // Эмблема ведёт на страницу клуба (/clubs/{id}). Это НЕ <a>, а span с role="link":
  // эмблему почти везде рисуют внутри чего-то кликабельного — строка `SwimRow` целиком
  // обёрнута в <a href="/swimmers/{id}", карточки Overview — в <button>. Вложенный <a>
  // там невалиден (React ругается validateDOMNesting) и активируется браузерами
  // по-разному. Навигацию поэтому делаем руками, а внешний клик глушим:
  //  • stopPropagation — чтобы клик не поймал свой onClick строки/карточки;
  //  • preventDefault — чтобы не сработал переход внешней ссылки-обёртки.
  // Ctrl/Cmd/Shift-клик и средняя кнопка открывают клуб в новой вкладке.
  const clubHref = clubId != null && clubId > 0 ? routes.club(clubId) : null;

  const goToClub = (e: React.MouseEvent | React.KeyboardEvent, newTab: boolean) => {
    e.stopPropagation();
    e.preventDefault();
    if (newTab) window.open(clubHref!, '_blank', 'noopener');
    else window.location.href = clubHref!;
  };

  const imgNode = clubHref ? (
    <span
      role="link"
      tabIndex={0}
      title={`${resolvedTitle} — open club page`}
      className="inline-flex cursor-pointer items-center justify-center"
      onClick={(e) => goToClub(e, e.metaKey || e.ctrlKey || e.shiftKey)}
      onAuxClick={(e) => { if (e.button === 1) goToClub(e, true); }}
      onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ' ') goToClub(e, false); }}
    >
      {img}
    </span>
  ) : img;

  if (styleType === 'icon-text-bottom') {
    return (
      <div className={`dv-club-icon flex flex-col items-center space-y-1 text-[var(--theme-mode-text)] text-base  ${className}`}>
        {imgNode}
        <span className={labelClass} dir="auto">{clubName}</span>
      </div>
    );
  }

  if (styleType === 'icon-text-right') {
    return (
      <div className={`dv-club-icon flex flex-row items-center gap-2 text-[var(--theme-mode-text)] text-base w-${iconWidth} h-${iconWidth} ${className}`}>
        {imgNode}
        <span className={labelClass} dir="auto">{clubName}</span>
      </div>
    );
  }

  return (
    <div className={`dv-club-icon h-auto flex items-center justify-center text-[var(--theme-mode-text)] w-${iconWidth} h-${iconWidth} ${className}`}>
      {imgNode}
    </div>
  );
};

export default UI_ClubIcon;
