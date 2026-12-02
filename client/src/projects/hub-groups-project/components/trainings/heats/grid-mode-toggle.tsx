import React from 'react';

/** Режим сетки заплывов тренера: рассадка по клеткам или ввод результатов (этап 4 потоков). */
export type GridMode = 'arrange' | 'times';

const MODES: readonly { key: GridMode; label: string; title: string }[] = [
  { key: 'arrange', label: 'Arrange', title: 'Place swimmers in heats and lanes' },
  { key: 'times', label: 'Times', title: 'Enter the race results — they go to the training times' },
];

/**
 * Переключатель «Arrange · Times» в шапке сетки заплывов (решение Влада 02.12.2026). В «Times»
 * плашки не двигаются: тап по клетке открывает ввод времён её пловца.
 */
function GridModeToggle({ mode, onChange, desktop }: { mode: GridMode; onChange: (mode: GridMode) => void; desktop: boolean }) {
  return (
    <div
      className="inline-flex flex-none rounded-[10px] border p-[2px]"
      style={{ borderColor: 'var(--deep-ow-border)' }}
      role="group"
      aria-label="Races grid mode"
    >
      {MODES.map((m) => {
        const on = m.key === mode;
        return (
          <button
            key={m.key}
            type="button"
            aria-pressed={on}
            title={m.title}
            onClick={() => onChange(m.key)}
            className={`cursor-pointer rounded-[8px] border-0 px-3 text-[12px] font-extrabold ${desktop ? 'h-[30px]' : 'h-[34px]'}`}
            style={on
              ? { background: 'var(--deep-ow-chip)', color: 'var(--deep-ow)' }
              : { background: 'transparent', color: 'var(--t-text-3)' }}
          >
            {m.label}
          </button>
        );
      })}
    </div>
  );
}

export default GridModeToggle;
