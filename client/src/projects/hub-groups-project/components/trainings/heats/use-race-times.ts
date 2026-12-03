import { useCallback, useEffect, useRef, useState } from 'react';
import type { RaceTimeEntry, RaceTimes } from '../../../types';
import { raceTimesApi } from './race-times-api';

/**
 * Старты и времена заплывов занятия (потоки занятия, этап 4) — загрузка и запись. `enabled` false —
 * не спрашиваем вовсе (у будущего занятия участнику времён нет). Запись отвечает свежими временами —
 * они сразу встают на место загруженных.
 */
export interface RaceTimesState {
  /** null — ещё не загружено, плана нет или запрос не удался (`error`). */
  data: RaceTimes | null;
  loading: boolean;
  error: string | null;
  reload: () => void;
  /** Записать времена пловца; вернул текст ошибки или null. */
  save: (swimmerId: number, entries: RaceTimeEntry[]) => Promise<string | null>;
}

export function useRaceTimes(groupId: number, planKey: string | null, enabled = true): RaceTimesState {
  const [data, setData] = useState<RaceTimes | null>(null);
  const [loading, setLoading] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const [tick, setTick] = useState(0);
  // Ответ опоздавшего запроса (сменили занятие) не должен лечь поверх нового.
  const current = useRef('');

  useEffect(() => {
    const id = `${groupId}:${planKey}:${tick}`;
    current.current = id;
    if (!enabled || !planKey) {
      setData(null);
      setLoading(false);
      setError(null);
      return;
    }
    setLoading(true);
    void raceTimesApi.get(groupId, planKey).then((result) => {
      if (current.current !== id) return;
      setLoading(false);
      setData(result.ok ? result.data ?? null : null);
      setError(result.ok ? null : result.error ?? 'Could not load the times. Check the connection.');
    });
  }, [groupId, planKey, enabled, tick]);

  const reload = useCallback(() => setTick((n) => n + 1), []);

  const save = useCallback(async (swimmerId: number, entries: RaceTimeEntry[]) => {
    if (!planKey) return 'There is no such training.';
    const result = await raceTimesApi.save(groupId, planKey, swimmerId, entries);
    if (!result.ok) return result.error ?? 'Could not save. Check the connection and try again.';
    if (result.data) setData(result.data);
    return null;
  }, [groupId, planKey]);

  return { data, loading, error, reload, save };
}
