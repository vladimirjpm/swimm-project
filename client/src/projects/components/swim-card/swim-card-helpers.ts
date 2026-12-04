import type { SwimCardSwim } from './swim-card-swim';

/**
 * Дата соревнования приходит как dd/MM/yyyy, день заплыва — yyyy-MM-dd. Совпали → день в строке
 * не рисуем: он дублирует дату в шапке карточки. Не совпали (многодневка) — рисуем,
 * иначе день заплыва потерялся бы.
 */
export function sameDay(competitionDate: string, swimDate: string): boolean {
  const [d, m, y] = competitionDate.split('/');
  return y != null && `${y}-${m}-${d}` === swimDate;
}

/** yyyy-MM-dd → dd/MM/yyyy — формат даты в шапке карточки (`competition_date`). */
export function isoToDmy(iso: string): string {
  const [y, m, d] = iso.split('-');
  return d ? `${d}/${m}/${y}` : iso;
}

/** Заплывы карточки по дням (`date`, yyyy-MM-dd) в порядке появления — сортировку списка наследуем. */
export function swimsByDay<T extends Pick<SwimCardSwim, 'date'>>(swims: T[]): { date: string; swims: T[] }[] {
  const byDay = new Map<string, T[]>();
  for (const s of swims) {
    const list = byDay.get(s.date) ?? [];
    list.push(s);
    byDay.set(s.date, list);
  }
  return Array.from(byDay, ([date, list]) => ({ date, swims: list }));
}
