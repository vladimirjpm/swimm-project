import React, { useState } from 'react';
import UI_InfoPopup from '../../info-popup/info-popup';

/**
 * Чип «Update pending» у национального рекорда (решение Влада 07.12.2026): рекорд страны
 * медленнее мирового, который держит пловец (команда) этой же страны. Так быть не может —
 * World Aquatics обновил мировые, а свои национальные списки ещё нет (после чемпионата мира
 * 02–06.12.2026: США 50 в/с ж 25 м — NR 22.75 при WR 22.57 Kate Douglass).
 *
 * Клиент ничего не решает: признак `pending_update` ставит сервер (`CountryRecordBehindOwnWorld`),
 * здесь только показ. Время национального рекорда остаётся видно как есть — цифру источника
 * не прячем; чип стоит вместо разрыва «+0.18», который в такой строке вводит в заблуждение.
 *
 * По клику — объяснялка `popups/record-pending-update` (EN/RU/HE). Цвета — роли темы deep
 * (`--t-warn*`), как у чипа «Partial results» в календаре: страница `/records` на теме deep.
 */

export const RECORD_PENDING_LABEL = 'Update pending';

interface Props {
  /** Мировой рекорд, который быстрее, — в подсказку. */
  worldTime?: string | null;
  worldHolder?: string | null;
  worldDate?: string | null;
  className?: string;
}

const UI_RecordPendingChip: React.FC<Props> = ({ worldTime, worldHolder, worldDate, className = '' }) => {
  const [open, setOpen] = useState(false);
  const world = [worldTime, worldHolder, worldDate].filter(Boolean).join(' · ');
  const title = (world ? `World record ${world} is faster. ` : '')
    + 'World Aquatics has not updated this national record yet.';

  // Строки и карточки раскрываются по клику — объяснялка их трогать не должна.
  const openInfo = (e: React.MouseEvent) => {
    e.stopPropagation();
    e.preventDefault();
    setOpen(true);
  };

  return (
    <>
      <button
        type="button"
        onClick={openInfo}
        title={title}
        aria-label={`${RECORD_PENDING_LABEL}. ${title}`}
        className={`inline-flex shrink-0 items-center gap-1 whitespace-nowrap rounded-full border px-[9px] py-[2px] text-[10px] font-extrabold leading-none hover:opacity-80 ${className}`}
        style={{
          background: 'var(--t-warn-soft)',
          color: 'var(--t-warn)',
          borderColor: 'var(--t-warn-border)',
        }}
      >
        <span aria-hidden="true">⏳</span>
        {RECORD_PENDING_LABEL}
      </button>
      <UI_InfoPopup open={open} onClose={() => setOpen(false)} contentKey="popups/record-pending-update" />
    </>
  );
};

export default UI_RecordPendingChip;
