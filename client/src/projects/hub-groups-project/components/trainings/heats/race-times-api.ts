import type { RaceTimeEntry, RaceTimes } from '../../../types';
import { request, type ApiResult } from '../../lane-plans-api';

/**
 * Клиент результатов заплывов занятия (потоки занятия, этап 4): `/api/hub-groups/{id}/lane-plans/{key}/race-times`.
 * `key` — ключ занятия `yyyy-MM-dd-HHmm`. Читают управляющие и участники (участник — у опубликованного
 * плана), пишет только управляющий.
 */
const base = (groupId: number, key: string) => `/api/hub-groups/${groupId}/lane-plans/${key}/race-times`;

export const raceTimesApi = {
  /** Старты и времена. Плана нет (или участнику — черновик) — `ok` и `data: null` (сервер отвечает 204). */
  get: async (groupId: number, key: string): Promise<ApiResult<RaceTimes | null>> => {
    const result = await request<RaceTimes>('GET', base(groupId, key));
    return result.ok ? { ...result, data: result.data ?? null } : result;
  },
  /**
   * Времена пловца на стартах его потока: названные старты — записать или (`time: null`) стереть,
   * остальные не меняются. Ответ — свежие времена занятия.
   */
  save: (groupId: number, key: string, swimmerId: number, entries: RaceTimeEntry[]) =>
    request<RaceTimes>('PUT', `${base(groupId, key)}/${swimmerId}`, { entries }),
};
