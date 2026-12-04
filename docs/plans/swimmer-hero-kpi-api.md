# Плитки шапки пловца — контракт API (этап С1)

Дата: 04.12.2026. План — `docs/plans/swimmer-hero-kpi-plan.md` §4. По этому файлу пишет клиент этап К3
(попапы Medals и Activity).

Оба метода публичные, без авторизации, в `SwimmersPublicController`. Кэш как у соседних методов
(`CachedJson`): `ETag` + `Cache-Control: public, max-age=60`, на сервере 5 мин, сброс по меткам
таблиц сам (К4). Ключи — вид `http:swimmer` (`http:swimmer:{id}:swims:…`, `http:swimmer:{id}:records`).
Пловца нет → `404`.

---

## 1. `GET /api/swimmers/{id}/swims`

Заплывы пловца строками карточки соревнования — **тот же формат строки, что у My media**
(`MySwimDto` / `use-my-swims.ts`), только без медиа и реакций (`media`, `congrats_count`, `my_cheer`
в ответе нет).

| Параметр | Значения | Как у сводки |
|---|---|---|
| `season` | `2025` (стартовый год сезона) · `all` (карьера) · нет — сезон последнего старта | тот же разбор, что `/summary` (`ResolveSeasonAsync`) |
| `medals` | `true` — только строки с медалью · `false`/нет — все | правило `MedalRule` = `HelperResults.isMedalPlace` |

**Гарантия:** при одном и том же `season` длина `swims` в ответе `?medals=true` равна
`medals.gold + medals.silver + medals.bronze` из `/api/swimmers/{id}/summary`. Держит тест
`SwimmerMedalsParityTests` (эстафета по членству, строка с `suspect_reason`, prelim, «כללי», DQ, лига).

### Ответ

```jsonc
{
  "swimmer_id": 7387,
  "season": 2025,          // null — карьера (season=all) или заплывов нет
  "medals_only": true,
  "swims": [ /* SwimCard[], свежие сверху: date ↓, затем result_id */ ]
}
```

### Строка `SwimCard`

| Поле | Тип | Смысл |
|---|---|---|
| `result_id` | number | id строки результата (для `routes.competitionSwims(..., { resultId })`) |
| `swimmer_id` | number | «владелец» строки; **у эстафеты — нога-якорь, не обязательно этот пловец** |
| `club_id`, `club_name` | number, string | клуб на момент заплыва, название на иврите |
| `competition_id` | number | день старта |
| `event_id` | number \| null | событие многодневки (для ссылки Р4) |
| `competition_name`, `competition_date` | string | дата `dd/MM/yyyy` |
| `pool_type` | string | `25m` / `50m` / `open` |
| `category` | string \| null | канонический таб соревнования (плитка `CompetitionTile`) |
| `is_championship` | bool | 🏆 |
| `emblem_url` | string \| null | значок серии |
| `gender`, `birth_year`, `event_style_age` | | ключи ступени рекорда/SB |
| `date` | string | ISO-дата заплыва `yyyy-MM-dd` |
| `distance`, `style`, `style_id` | | `"100"`, `"freestyle"` |
| `is_relay` | bool | эстафета |
| `member_swimmer_ids` | number[] | все ноги эстафеты; у личного заплыва `[]` |
| `place` | number \| null | место **как в протоколе** (включая prelim) — медаль из него не выводить |
| `heat_type`, `round`, `time_fail`, `is_award` | | входы правила медали — передавать в `HelperResults.isMedalPlace` |
| `points` | number | очки FINA (пара-очки = 0) |
| `time` | string | время как в протоколе (`UI_SwimTime`) |
| `suspect_reason` | string \| null | И11: признак качества. Р76 — строка с ним медаль сохраняет, показывать с чипом «Under review» |
| `time_fail_note` | string \| null | NS / DQ… у строки без времени |
| `is_pb` | bool | личный рекорд (по всей карьере, помеченные не получают) |
| `is_sb` | bool | быстрейший в стране в сезоне на своей ступени (как в My media) |

### Пример (`/api/swimmers/7387/swims?season=2025&medals=true`, одна строка из 17)

```json
{
  "swimmer_id": 7387,
  "season": 2025,
  "medals_only": true,
  "swims": [
    {
      "result_id": 6056929,
      "swimmer_id": 7452,
      "club_id": 446,
      "club_name": "מכבי שוהם",
      "competition_id": 1482,
      "event_id": 5,
      "competition_name": "Maccabiah 2026 Masters",
      "competition_date": "09/07/2026",
      "pool_type": "50m",
      "category": "masters",
      "is_championship": false,
      "emblem_url": null,
      "gender": "male",
      "birth_year": 1967,
      "event_style_age": "240",
      "date": "2026-07-09",
      "distance": "4X100",
      "style": "freestyle",
      "style_id": 1,
      "is_relay": true,
      "member_swimmer_ids": [7251, 7309, 7387, 7452],
      "place": 1,
      "heat_type": null,
      "round": null,
      "is_award": true,
      "points": 0,
      "time": "05:05.23",
      "suspect_reason": null,
      "time_fail": false,
      "time_fail_note": null,
      "is_pb": false,
      "is_sb": false
    }
  ]
}
```

Группировку по соревнованию (и по сезонам при ∞) делает клиент — как в My media.

---

## 2. `GET /api/swimmers/{id}/records`

Официальные рекорды, где пловец записан держателем. Массив `SwimmerHeldRecord` — **те же объекты, что
`profile.records`** (`GET /api/swimmers/{id}`), плюс два поля для `UI_RecordBadge`. Тот же запрос и тот же
маппинг (`SwimmerHeldRecordMapping`), поэтому `length === profile.recordsHeld`.

⚠ Связь со справочником — по ИМЕНИ держателя (у `Records` нет `SwimmerId`), тёзка заберёт чужой
рекорд. Это правило `recordsHeld` с самого начала; подпись в попапе должна это допускать.

| Поле | Тип | Смысл |
|---|---|---|
| `kind` | `world` \| `national` \| `age` \| `masters` | проп `kind` у `UI_RecordBadge` (то же правило, что `recordKindOf` стены клуба) |
| `scope` | string | проп `scope`: `"age 12"`, `"masters 55-59"`, `"open"` |
| `regionType`, `regionCode` | string | `country` / `ISR` … |
| `category`, `ageKey`, `gender` | string | ось справочника |
| `poolType`, `stroke`, `distance` | string | `"25m"`, `"butterfly"`, `"100"` (без «m») |
| `time`, `date` | string | время рекорда, дата `dd/MM/yyyy` |
| `quality` | `{kind:"record", reason}` \| null | И11: спорная запись справочника (`Sys_RecordIssues`) |
| `relayLeadOff`, `relayTeam`, `relayHolders` | | эстафетный рекорд |
| `meet` | `{competitionId, eventId, name, isChampionship, resultId}` \| null | где поставлен, если старт есть в базе |
| `worldRecord` | object \| null | мировой эталон (карточка «рекорд против мирового») |

Порядок — как в профиле (страна выше, дальше как отдаёт справочник).

### Пример (`/api/swimmers/7387/records`, одна запись из 5)

```json
[
  {
    "kind": "masters",
    "scope": "masters 55-59",
    "regionType": "country",
    "regionCode": "ISR",
    "category": "masters",
    "ageKey": "55-59",
    "gender": "female",
    "poolType": "25m",
    "stroke": "butterfly",
    "distance": "100",
    "time": "01:20.75",
    "date": "09/01/2026",
    "quality": null,
    "relayLeadOff": false,
    "relayTeam": null,
    "relayHolders": null,
    "meet": {
      "competitionId": 1679,
      "eventId": 34,
      "name": "אליפות ישראל ARENA מאסטרס חורף 2026",
      "isChampionship": true,
      "resultId": 21214
    },
    "worldRecord": {
      "kind": "masters",
      "band": null,
      "time": "01:07.65",
      "date": "17/02/2024",
      "holder": "BOSISIO Franca",
      "countryCode": "ITA",
      "quality": null
    }
  }
]
```

(Пол записи `female` у пловца-мужчины — тот самый случай тёзки, данные локальной базы.)

---

## 3. Правило медали (что изменилось на сервере)

Серверный двойник `HelperResults.isMedalPlace` — `Swimm.Domain/MedalRule.cs`: награждаемое соревнование,
время зачтено, не prelim/extra (Р34), не «כללי» (`round = final-open`, Р43), место 1–3. `SuspectReason`
медаль не снимает (Р76). Им считают сводка пловца (`medals` в `/summary` и у строк `competitions`),
`/swims?medals=true` и группы (`HubGroupCompetitionsBuilder`, «последний старт»).

До 04.12.2026 сводка пловца не проверяла «כללי» и снятых: строка общей секции с местом 1–3 шла в
счётчик плитки, а клиент её медалью не рисовал. На локальной базе таких строк 203 у 66 пловцов
(пример: 7834, 200 на #1698 «אליפות ישראל arena לנוער…» 20/07/2026 — карьера была 21 медаль, стала 20).
Снятых с местом 1–3 в базе нет (И-18).
