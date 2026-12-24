import { configureStore, createSlice, PayloadAction } from '@reduxjs/toolkit';
import { TypedUseSelectorHook, useDispatch, useSelector } from 'react-redux';
import { FilterSelected } from '../utils/interfaces/filter-selected';
import { Result, ResultWrap } from '../utils/interfaces/results';
import { DebugConfig } from '../utils/interfaces/debug-config';
import { Enums } from "../utils/interfaces/enums";
// Универсальный интерфейс для состояния (динамическая структура)
export interface IIndexable {
  [key: string]: any;
}

// Интерфейс для состояния приложения
export interface BestLevelInfo {
  levelName: string;
  styleName: string;
  styleLen: string;
  poolType: string;
  isMasters: boolean;
}

/** Paged-режим (этап 3.2 роадмапа): метаданные текущей страницы результатов из /api/results. */
export interface ResultsPaging {
  page: number;
  pageSize: number;
  total: number;
  hasMore: boolean;
}

export interface StateInterface extends IIndexable {
  isDebug:boolean;
  debigConfig:DebugConfig
  testP1: string;
  testP2:string;
  dataSourceSelected?:ResultWrap;
  isPopup: boolean;
  popUpType: Enums.PopupType;
  popUpObj: any;
  filterSelected:FilterSelected;
  bestLevelInfo?: BestLevelInfo | null;
  showCombineAllResults: boolean;
  resultsPaging?: ResultsPaging;
  /** Результаты выбранного соревнования: undefined — ещё не просили. Пока 'loading', шапка уже
   *  стоит, а таб Swims пишет «Loading results…». Пишет use-results-loader. */
  resultsStatus?: ResultsStatus;
  /** Клубные очки текущего соревнования — наша оценка, официального зачёта нет (Р80).
   *  Пишет results-main-project из overview (`club_points_unofficial`), читает фильтр Club
   *  в табе Swims: в full-режиме sourceParams в стор не попадают, и сам он overview не знает. */
  clubPointsUnofficial: boolean;
  /** Попап деталей пловца (`SportsmenDetails`); ЧЕЙ он — решает `filterSelected.selected_name`.
   *  Выбор в фильтре Name только фильтрует таблицу, попап открывают отдельно:
   *  'row' — клик по имени в строке таблицы (закрытие снимает и фильтр по имени),
   *  'quickview' — ссылка Quick view под фильтром Name (закрытие фильтр оставляет). */
  sportsmenPopup: SportsmenPopupMode;
}

export type ResultsStatus = 'loading' | 'ready' | 'error';

export type SportsmenPopupMode = 'closed' | 'row' | 'quickview';

// Начальное состояние (может быть заполнено динамически)
const initialState: StateInterface = {
  isDebug: false,
  debigConfig:{config_1:'config_1_val'},
  testP1: 'testP1_456',
  testP2: 'testP2_2',
  dataSourceSelected: undefined,
  isPopup: false,
  popUpType: Enums.PopupType.none,
  popUpObj: null,
  bestLevelInfo: null,
  showCombineAllResults: false,
  clubPointsUnofficial: false,
  sportsmenPopup: 'closed',
  filterSelected:{
    selected_name: "all", // спортсмен
    date: (new Date()).toString(), // Текущая дата
    date_str: new Date().toISOString().split("T")[0], // Строка в формате YYYY-MM-DD
    pool_type: "all",
    age: "all",
    club: "all",
    gender: "all",
    style_name: "freestyle",
    style_len: 50,
    training_table:{ mode: 'showTable' },
    rating_mode: 'no',
    activity_type: 'competition',
    position_filter: 'top',
    level_filter: 'all',
    event_date: 'all',
    is_recalculated: false,
  },
};

// Основной slice для управления состоянием
const rootSlice = createSlice({
  name: 'root',
  initialState,
  reducers: {
    updateState: (state, action: PayloadAction<Partial<StateInterface>>) => {
      return {
        ...state,
        ...action.payload, // Позволяет обновлять любые поля состояния динамически
      };
    },
  },
});

// Создание Redux Store
const store = configureStore({
  reducer: rootSlice.reducer,
});

export const rootActions = rootSlice.actions;
export default store;

/**
 * Типы для работы с Redux (использование в селекторах и dispatch)
 */
export type RootState = ReturnType<typeof store.getState>;
export type AppDispatch = typeof store.dispatch;

// Хуки для работы с Redux
export const useAppDispatch = () => useDispatch<AppDispatch>();
export const useAppSelector: TypedUseSelectorHook<RootState> = useSelector;
