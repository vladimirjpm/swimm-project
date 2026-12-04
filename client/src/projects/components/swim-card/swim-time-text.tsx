import React from 'react';
import UI_SwimTime from '../mix/swim-time/swim-time';
import HelperResults from '../../../utils/helpers/helper-results';
import type { SwimCardSwim } from './swim-card-swim';
import type { SwimMarks } from './swim-marks';

/**
 * Время заплыва: `UI_SwimTime` (единственный вывод времени) или пометка протокола DNS / DQ.
 * `quality` — из `swimMarks(swim).quality`; носитель пометки — сама строка (`swimFlaggedRowProps`).
 */
export default function UI_SwimTimeText({ swim, quality }: { swim: SwimCardSwim; quality: SwimMarks['quality'] }) {
  return swim.time_fail
    ? <>{HelperResults.failLabel(swim)}</>
    : <UI_SwimTime time={swim.time} quality={quality} />;
}
