import React from 'react';
import UI_SwimmStyleIcon from '../mix/swimm-style-icon/swimm-style-icon';
import type { SwimCardSwim } from './swim-card-swim';
import './swim-card.css';

/** Иконка стиля с дистанцией на плите 52px (картинка 46 + поля) — одна на строку и панель. */
export default function UI_SwimStylePlate({ swim }: { swim: SwimCardSwim }) {
  return (
    <UI_SwimmStyleIcon
      styleName={swim.style}
      styleLen={swim.distance}
      styleType="icon-len"
      lenPlacement="below"
      iconSize={46}
      lenSize={11}
      className="src-swim-style-plate mmc-plate"
    />
  );
}
