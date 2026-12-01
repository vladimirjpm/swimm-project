import React from 'react';

/**
 * «dive» — старт с прыжка (с тумбочки): признак тренировочного повтора `training.isDive` / `dive`
 * (Р131, docs/data-integrity.md; 01.12.2026). Метки нет — старт из воды или неизвестно.
 *
 * Словом, а не рисунком: в строке ленты метка 14 px высотой, пиктограмма прыжка на таком размере
 * не читалась (проверено 01.12.2026). Цвет — роль `--deep-accent` темы deep (вне её — синий): это не инвентарь (у него
 * goldenrod), а способ старта.
 */
function UI_DiveBadge({ className = '' }: { className?: string }) {
  return (
    <span
      title="Dive start"
      className={`inline-flex flex-none items-center rounded-full border px-1.5 text-[10px] font-extrabold uppercase leading-[15px] tracking-[.04em] ${className}`}
      style={{ borderColor: 'var(--deep-accent, #2f8fd8)', color: 'var(--deep-accent, #2f8fd8)' }}
    >
      dive
    </span>
  );
}

export default UI_DiveBadge;
