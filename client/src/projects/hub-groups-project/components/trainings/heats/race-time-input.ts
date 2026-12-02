/**
 * Время заплыва, как его набирает тренер в сетке (потоки занятия, этап 4) — чистая функция, зеркало
 * серверного `RaceTimeText`. На телефоне открыта цифровая клавиатура без двоеточия, поэтому оно не
 * обязательно: последние две цифры до точки — секунды, что левее — минуты.
 *
 *   129 → 1:29    39 → 0:39    111.08 → 1:11.08    32.3 → 0:32.3    1:29 → 1:29
 *
 * Запятая — то же, что точка. Доли — одна или две цифры. Секунды — до 59: «75» не время (то ли 1:15,
 * то ли опечатка) — набирают «115». Здесь разбор нужен для подсказки под полем и чтобы не слать
 * заведомо негодное; принимает или отказывает всё равно сервер. Тесты — `race-time-input.test.mjs`,
 * примеры те же, что в серверном `RaceTimesRulesTests`.
 */

export interface ParsedRaceTime {
  ms: number;
  /** Запись для показа: «M:SS» или «M:SS.f[f]», доли как набраны. */
  text: string;
}

const RX = /^(?:(\d{1,2}):(\d{1,2})|(\d{1,4}))(?:\.(\d{1,2}))?$/;

/** Зеркало `RaceTimeText.MaxMinutes`. */
const MAX_MINUTES = 59;

/** Разобрать набранное; null — пусто или не время. */
export function parseRaceTime(raw: string | null | undefined): ParsedRaceTime | null {
  const match = RX.exec((raw ?? '').trim().replace(',', '.'));
  if (!match) return null;

  let minutes: number;
  let seconds: number;
  if (match[1] != null) {
    minutes = Number(match[1]);
    seconds = Number(match[2]);
  } else {
    const digits = match[3];
    const split = Math.max(0, digits.length - 2);
    minutes = split === 0 ? 0 : Number(digits.slice(0, split));
    seconds = Number(digits.slice(split));
  }
  if (seconds > 59 || minutes > MAX_MINUTES) return null;

  const fraction = match[4] ?? '';
  const ms = (minutes * 60 + seconds) * 1000 + (fraction ? Number(fraction.padEnd(3, '0')) : 0);
  if (ms <= 0) return null;
  return { ms, text: `${minutes}:${String(seconds).padStart(2, '0')}${fraction ? `.${fraction}` : ''}` };
}
