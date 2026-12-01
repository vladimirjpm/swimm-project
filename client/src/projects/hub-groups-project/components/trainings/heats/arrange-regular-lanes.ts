/**
 * «Auto-arrange» у занятия с заплывами (потоки занятия, этап 3): сервер раскладывает людей по
 * дорожкам 1..N подряд, а здесь ему отдают только ОБЫЧНЫЕ дорожки — как будто бассейн состоит из
 * них, — и переводят ответ обратно в настоящие номера. Дорожки заплывов и люди в клетках в раскладку
 * не попадают: клетки раздаёт тренер и «Auto-fill». Чистые функции; тесты — `heat-grid.test.mjs`.
 */

interface PinnedLane {
  swimmer_id: number;
  lane_no: number;
}

interface ArrangeResult {
  lanes: { lane_no: number; level_id: number | null }[];
  swimmers: { swimmer_id: number; lane_no: number | null; pinned?: boolean }[];
}

/** Вход `auto-lanes` на обычных дорожках: их число и закреплённые с номерами «по порядку». */
export function regularLanesRequest(regularLanes: readonly number[], pinned: readonly PinnedLane[]): {
  lane_count: number;
  pinned: PinnedLane[];
} {
  return {
    lane_count: regularLanes.length,
    pinned: pinned
      .map((p) => ({ swimmer_id: p.swimmer_id, lane_no: regularLanes.indexOf(p.lane_no) + 1 }))
      .filter((p) => p.lane_no > 0),
  };
}

/** Ответ `auto-lanes` в настоящих номерах дорожек (i-я по порядку → i-я обычная). */
export function regularLanesResult(regularLanes: readonly number[], result: ArrangeResult): ArrangeResult {
  const real = (no: number) => regularLanes[no - 1];
  return {
    lanes: result.lanes.filter((l) => real(l.lane_no) != null).map((l) => ({ ...l, lane_no: real(l.lane_no) })),
    swimmers: result.swimmers.map((s) => ({ ...s, lane_no: s.lane_no == null ? null : real(s.lane_no) ?? null })),
  };
}
