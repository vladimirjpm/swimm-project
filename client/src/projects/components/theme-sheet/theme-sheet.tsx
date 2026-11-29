import React, { useEffect, useId, useRef } from 'react';
import { createPortal } from 'react-dom';

/**
 * Окно действий на тем-токенах results-страницы: на телефоне (< 640px) — нижний лист во всю
 * ширину с ручкой, на десктопе — компактное окно по центру. Тело прокручивается, подвал с
 * кнопками всегда виден. Первый случай — окно пловца в панели клуба таба Clubs (решение
 * Влада 29.11.2026: «попап на пловцов… чтобы в мобайл было удобно»).
 *
 * Держит сам: портал в `body` (токены `--theme-*` объявлены на `<html>`, поэтому своего
 * класса темы порталу не нужно — в отличие от deep), `z-[125]`, подложку
 * `--theme-mode-overlay` с закрытием по клику и Esc, гашение прокрутки страницы, фокус
 * (при открытии — на `initialFocusRef` либо на само окно; при закрытии — обратно туда, где
 * был), `role="dialog"` + `aria-modal` + заголовок в `aria-labelledby`.
 * Монтируется только открытым — состояния внутри не хранит.
 *
 * Не `DeepSheet` / `ConfirmDialog` (роли deep `--t-*`, на results их нет) и не
 * `MobileFiltersDrawer` (тот всегда в разметке ради состояния фильтров, без Esc и фокуса).
 */
interface Props {
  open: boolean;
  onClose(): void;
  title: React.ReactNode;
  /** Строка под заголовком (клуб, «3 swims»). */
  subtitle?: React.ReactNode;
  /** Подвал — кнопки действий; виден всегда, тело над ним прокручивается. */
  footer?: React.ReactNode;
  /** Куда поставить фокус при открытии (обычно первое действие). */
  initialFocusRef?: React.RefObject<HTMLElement | null>;
  children?: React.ReactNode;
}

export default function ThemeSheet({ open, onClose, title, subtitle, footer, initialFocusRef, children }: Props) {
  const titleId = useId();
  const panelRef = useRef<HTMLDivElement>(null);

  useEffect(() => {
    if (!open) return;
    const prevFocus = document.activeElement as HTMLElement | null;
    const prevOverflow = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    (initialFocusRef?.current ?? panelRef.current)?.focus();

    const onKey = (e: KeyboardEvent) => {
      if (e.key === 'Escape') { e.stopPropagation(); onClose(); }
    };
    document.addEventListener('keydown', onKey);
    return () => {
      document.removeEventListener('keydown', onKey);
      document.body.style.overflow = prevOverflow;
      prevFocus?.focus?.();
    };
    // onClose меняется на каждом рендере вызывающего — подписка живёт, пока окно открыто.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [open]);

  if (!open) return null;

  return createPortal(
    <div className="fixed inset-0 z-[125] flex items-end justify-center sm:items-center sm:p-4">
      <div className="absolute inset-0" style={{ background: 'var(--theme-mode-overlay)' }} onClick={onClose} aria-hidden="true" />
      <div
        ref={panelRef}
        role="dialog"
        aria-modal="true"
        aria-labelledby={titleId}
        tabIndex={-1}
        className="relative flex max-h-[85vh] w-full flex-col rounded-t-[18px] outline-none sm:max-h-[80vh] sm:w-[440px] sm:rounded-[14px]"
        style={{
          background: 'var(--theme-mode-surface)',
          color: 'var(--theme-mode-text)',
          boxShadow: 'var(--theme-mode-modal-shadow)',
          border: '1px solid var(--theme-mode-modal-border)',
        }}
      >
        {/* Ручка — только у нижнего листа: подсказка «это шторка». */}
        <div className="mx-auto mt-2 h-1 w-9 flex-none rounded-full sm:hidden" style={{ background: 'var(--theme-mode-border)' }} />
        <div className="flex flex-none items-start gap-3 px-4 pb-2 pt-3">
          <div className="min-w-0 flex-1">
            <div id={titleId} className="text-[15px] font-extrabold" dir="auto">{title}</div>
            {subtitle && (
              <div className="mt-0.5 text-[12px] font-semibold" style={{ color: 'var(--theme-mode-text-muted)' }}>{subtitle}</div>
            )}
          </div>
          <button
            type="button"
            onClick={onClose}
            className="flex-none cursor-pointer bg-transparent p-1 text-[15px] leading-none"
            style={{ color: 'var(--theme-mode-text-muted)' }}
            aria-label="Close"
          >
            ✕
          </button>
        </div>
        {children && <div className="min-h-0 flex-1 overflow-y-auto px-4 pb-2">{children}</div>}
        {footer && (
          <div className="flex-none border-t px-4 pb-[max(12px,env(safe-area-inset-bottom))] pt-3"
            style={{ borderColor: 'var(--theme-mode-border)' }}>
            {footer}
          </div>
        )}
      </div>
    </div>,
    document.body,
  );
}
