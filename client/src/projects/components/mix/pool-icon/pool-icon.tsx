import React from 'react';
import './pool-icon.css';
import { useAppDispatch } from '../../../../store/store';

interface UI_PoolIconProps {
  className?: string;
  iconWidth?: string;
  styleType?: 'icon-notext' | 'icon-text-bottom' | 'icon-text-top' | 'icon-text-center' | 'divider';
  label?: string;
  labelClassName?: string;
}

const UI_PoolIcon: React.FC<UI_PoolIconProps> = ({
  className = '',
  iconWidth = '64',
  styleType = 'icon-notext',
  label = 'Pool',
  labelClassName = 'text-base',
}) => {
  const dispatch = useAppDispatch();

  /**
   * Открытая вода (курс `openwater`): бассейна нет, поэтому ни дорожек, ни «--25m--».
   * Текстовый бейдж «Open water» во всех вариантах — раньше незнакомое значение падало в SVG
   * с дорожками и подписывалось как бассейн (docs/plans/open-water-course-plan.md, Ф3).
   */
  if (label.trim().toLowerCase() === 'openwater') {
    if (styleType === 'divider') {
      return (
        <div className={`dv-PoolIcon-divider ${className}`.trim()}>
          <span className="dv-PoolIcon-divider__line" />
          <span className="dv-PoolIcon-divider__text">
            <span className="dv-PoolIcon-divider__len">Open water</span>
          </span>
          <span className="dv-PoolIcon-divider__line" />
        </div>
      );
    }
    return (
      <div
        className="dv-PoolIcon-icon dv-PoolIcon-openwater flex items-center justify-center text-[var(--theme-mode-text)]"
        title="Open water"
      >
        <span
          className={`whitespace-nowrap rounded-full border border-current px-2 py-0.5 font-semibold opacity-80 ${labelClassName}`}
        >
          Open water
        </span>
      </div>
    );
  }

  const svg = (
    <svg
      viewBox="0 0 366 170"
      width={iconWidth}
      height="auto"
      xmlns="http://www.w3.org/2000/svg"
      className={`object-contain ${className}`}
    >
      {/* waves */}
      <g
        fill="none"
        stroke="#32B1CC"
        strokeWidth="8"
        strokeLinecap="round"
      >
        <path d="M10 65 C40 45,70 85,100 65 S160 85,190 65 S250 85,280 65 S340 85,360 65" />
        <path d="M10 95 C40 75,70 115,100 95 S160 115,190 95 S250 115,280 95 S340 115,360 95" />
      </g>

      {/* elongated pills */}
      <g transform="translate(25,135)">
        <ellipse cx="0" cy="0" rx="11" ry="18" fill="#1C5C85" />
        <ellipse cx="18" cy="0" rx="11" ry="18" fill="#1C5C85" />
        <ellipse cx="36" cy="0" rx="11" ry="18" fill="#1C5C85" />
        <ellipse cx="54" cy="0" rx="11" ry="18" fill="#216492" />
        <ellipse cx="72" cy="0" rx="11" ry="18" fill="#87CEE9" />
        <ellipse cx="90" cy="0" rx="11" ry="18" fill="#216492" />
        <ellipse cx="108" cy="0" rx="11" ry="18" fill="#1C5C85" />
        <ellipse cx="126" cy="0" rx="11" ry="18" fill="#216492" />
        <ellipse cx="144" cy="0" rx="11" ry="18" fill="#87CEE9" />
        <ellipse cx="162" cy="0" rx="11" ry="18" fill="#1C5C85" />
        <ellipse cx="180" cy="0" rx="11" ry="18" fill="#1C5C85" />
        <ellipse cx="198" cy="0" rx="11" ry="18" fill="#87CEE9" />
        <ellipse cx="216" cy="0" rx="11" ry="18" fill="#216492" />
        <ellipse cx="234" cy="0" rx="11" ry="18" fill="#1C5C85" />
        <ellipse cx="252" cy="0" rx="11" ry="18" fill="#216492" />
        <ellipse cx="270" cy="0" rx="11" ry="18" fill="#87CEE9" />
        <ellipse cx="288" cy="0" rx="11" ry="18" fill="#1C5C85" />
        <ellipse cx="306" cy="0" rx="11" ry="18" fill="#216492" />
        <ellipse cx="324" cy="0" rx="11" ry="18" fill="#1C5C85" />
      </g>
    </svg>
  );

  if (styleType === 'icon-text-bottom') {
    return (
      <div className="dv-PoolIcon-icon flex flex-col items-center space-y-1 text-[var(--theme-mode-text)] text-base">
        {svg}
        <span className={labelClassName}>{label}</span>
      </div>
    );
  }

  if (styleType === 'icon-text-top') {
    return (
      <div className="dv-PoolIcon-icon flex flex-col items-center text-[var(--theme-mode-text)] text-base">
        <div className={labelClassName}>{label}</div>
        {svg}
      </div>
    );
  }
   if (styleType === 'icon-text-center' && (label === '25' || label === '25m' || label === '50' || label === '50m')) {
    let decoratedLabel = label;
    if (label === '25' || label === '25m') {
      decoratedLabel = `--${label}--`;
    } else if (label === '50' || label === '50m') {
      decoratedLabel = `-----${label}-----`;
    }

    return (
      <div className="dv-PoolIcon-icon flex flex-col items-center text-[var(--theme-mode-text)] text-base">
        <div className={labelClassName}>{decoratedLabel}</div>
      </div>
    );
  }

  /**
   * Подпись-разделитель над строкой бассейна: линия · «50m POOL» · линия (выбор Влада
   * 18.11.2026, вариант 1 макета «H2H: длина бассейна»). Заведена потому, что подпись
   * `-----50m-----` в центре полосы H2H терялась рядом с разрывом и читалась как дистанция:
   * «50m» стоит и на иконке стиля. Слово «pool» обязательно — без него число снова спорит
   * с дистанцией. Цвет числа — парный токен `--deep-pool-len`, кегль — `--pool-len-size`
   * (стили в pool-icon.css). `className` здесь ложится на корень, а не на svg.
   */
  if (styleType === 'divider') {
    const len = /^\d+$/.test(label) ? `${label}m` : label;
    return (
      <div className={`dv-PoolIcon-divider ${className}`.trim()}>
        <span className="dv-PoolIcon-divider__line" />
        <span className="dv-PoolIcon-divider__text">
          <span className="dv-PoolIcon-divider__len">{len}</span>
          <span className="dv-PoolIcon-divider__cap">pool</span>
        </span>
        <span className="dv-PoolIcon-divider__line" />
      </div>
    );
  }

  return (
    <div
      className="dv-PoolIcon-icon w-fit h-auto flex items-center justify-center"
      title={label}
    >
      {svg}
    </div>
  );
};

export default UI_PoolIcon;
