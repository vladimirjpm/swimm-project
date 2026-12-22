using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;

namespace Swimm.Application.Mapping;

/// <summary>Имена фоновых задач по расписанию — ключи строк <c>Sys_JobRuns</c>.</summary>
public static class JobNames
{
    /// <summary>Список стартов isr.org.il → «Входящие» (<c>CompetitionDiscoveryBackgroundService</c>).</summary>
    public const string Discovery = "discovery";

    /// <summary>Проход стартового протокола будущих стартов (тот же сервис, второй проход).</summary>
    public const string StartList = "start-list";

    /// <summary>
    /// Результаты прошедших стартов (П5, docs/plans/prod-auto-pull-plan.md §4.4): третий проход
    /// того же сервиса, одна строка «Входящих» за тик. Режим — настройка <see cref="ResultsAutoModes.SettingKey"/>
    /// (off / report / import); в import (П6) «зелёную» строку импортирует сама и сверяет итог.
    /// </summary>
    public const string ResultsAuto = "results-auto";

    /// <summary>
    /// П6 (Р-5): сводное письмо results-auto Владу раз в сутки, утром по Израилю — что затянуто само,
    /// что не сошлось, что ждёт и почему. Четвёртый проход того же сервиса; идёт, пока results-auto
    /// не off. «Раз в сутки» держит журнал этой задачи и замок П1 (два процесса не пришлют два письма).
    /// </summary>
    public const string ResultsAutoMail = "results-auto-mail";

    /// <summary>
    /// Ночью: игроки loglig по строкам (Р122, с привязкой карточек Р132) и пол с карточек (Р125) у
    /// недавно затянутых стартов, где у личных строк игрока ещё нет (решение Влада 08.12.2026,
    /// prod-auto-pull-plan, «Страницы заплывов после импорта»). Импорт из ProdAdmin страницы дисциплин
    /// больше не обходит. Пятый проход того же сервиса, окно <see cref="LogligRowsNightRules.InNightWindow"/>.
    /// </summary>
    public const string LogligRowsNight = "loglig-rows-night";

    /// <summary>Ночная сверка предложенных loglig-id.</summary>
    public const string LogligVerify = "loglig-verify";

    /// <summary>Пакетная привязка loglig-id.</summary>
    public const string LogligBatch = "loglig-batch";

    /// <summary>
    /// Проверка источников справочника рекордов — то же, что кнопка «Проверить все источники»
    /// на /Admin/Import (docs/plans/records-freshness-plan.md §4): fetch + dry-run дифф, журнал
    /// <c>Sys_RecordSourceChecks</c>. Apply НЕ делает — применяет человек.
    /// </summary>
    public const string RecordsCheck = "records-check";

    /// <summary>
    /// Сверка кандидатов на смену клуба пловца с loglig (Р98, §6 docs/plans/swimmer-club-change-plan.md):
    /// подтверждённую смену применяет, остальные ждут. Суточный прогон — по расписанию; после
    /// импорта служба просыпается по сигналу и сверяет только новых (история — триггер «import»).
    /// </summary>
    public const string SwimmerClubCheck = "swimmer-club-check";

    /// <summary>
    /// Напоминания о тренировках через Web Push (docs/plans/web-push-reminders-plan.md). НЕ в
    /// <see cref="All"/>: тик — минуты, а не часы из Admin/Settings, и работает она на ПРОДЕ под
    /// своим флагом (<c>PushReminders:Enabled</c>), а не под фоновыми расписаниями ProdAdmin.
    /// Карточка /Admin/Jobs — своя.
    /// </summary>
    public const string TrainingReminders = "training-reminders";

    /// <summary>
    /// Проба темпа loglig.com:2053 (решение Влада 16.12.2026): раз в N часов ОДИН GET корня :2053 и запись исхода —
    /// 200 / 429 с Retry-After / «закрыто до» / сбой, сколько запросов процесс сделал с прошлого 429
    /// (<see cref="Loglig2053ProbeRules"/>). Идёт мимо выключателей :2053 и потолка дня (<see cref="Loglig2053Rows.RateProbe"/>),
    /// но уважает «закрыт до». Прод-расписание: та же точка запуска, что у забора (<c>AutoPull:Enabled</c>).
    /// </summary>
    public const string Loglig2053Probe = "loglig-2053-probe";

    /// <summary>
    /// Документы внешних источников (docs/plans/data-sources-plan.md §5, 20.12.2026): раз в интервал читает
    /// архив источника (первый — swim4you.ru) в <c>Sys_SourceCompetitions</c> / <c>Sys_SourceDocuments</c> и
    /// качает итоговые протоколы в папку Azure. Правила и параметры — <see cref="Sources.SourceDocRules"/>.
    /// </summary>
    public const string SourceDocs = "source-docs";

    /// <summary>
    /// Календарь внешнего источника (решение Влада 22.12.2026, выделена из <see cref="SourceDocs"/>): раз в сутки
    /// один запрос swim4you.ru/events — новые старты и переносы дат в <c>Sys_SourceCompetitions</c>.
    /// Пауза между запросами к источнику — общая с <see cref="SourceDocs"/>.
    /// </summary>
    public const string SourceCalendar = "source-calendar";

    /// <summary>Включатель календаря источника — ключ Admin/Settings.</summary>
    public const string SourceCalendarEnabledKey = "SourceCalendarEnabled";

    /// <summary>Шаг календаря источника в часах — ключ Admin/Settings.</summary>
    public const string SourceCalendarIntervalKey = "SourceCalendarIntervalHours";

    /// <summary>Включатель забора документов источников — ключ Admin/Settings.</summary>
    public const string SourceDocsEnabledKey = "SourceDocsEnabled";

    /// <summary>Шаг забора документов источников в часах — ключ Admin/Settings.</summary>
    public const string SourceDocsIntervalKey = "SourceDocsIntervalHours";

    /// <summary>Включатель пробы темпа :2053 — ключ Admin/Settings.</summary>
    public const string Loglig2053ProbeEnabledKey = "Loglig2053ProbeEnabled";

    /// <summary>Шаг пробы темпа :2053 в часах — ключ Admin/Settings.</summary>
    public const string Loglig2053ProbeIntervalKey = "Loglig2053ProbeIntervalHours";

    /// <summary>Шаг обхода стартовых протоколов в часах (П3) — ключ Admin/Settings.</summary>
    public const string StartListIntervalKey = "StartListIntervalHours";

    /// <summary>Окно обхода стартовых протоколов вперёд, дней — ключ Admin/Settings.</summary>
    public const string StartListDaysAheadKey = "StartListDaysAhead";

    /// <summary>Все задачи по расписанию в порядке показа на /Admin/Jobs.</summary>
    public static readonly IReadOnlyList<JobDefinition> All =
    [
        new(Discovery, "DiscoveryEnabled", false, "DiscoveryIntervalHours", 24),
        // Календарь swim4you (22.12.2026) — рядом с израильским. Включена по умолчанию: один запрос в сутки,
        // раньше шла внутри source-docs; без неё документы будущих стартов не появятся.
        new(SourceCalendar, SourceCalendarEnabledKey, true, SourceCalendarIntervalKey, 24),
        // П3 (prod-auto-pull-plan §4.3, Р-4): свой интервал — это ШАГ обхода, а не частота
        // старта. Кого смотреть в тик, решает StartListSweepRules по близости старта (раз в
        // сутки … каждые 3 ч), поэтому шаг 3 ч; был общим с discovery (С10, решение 5) — сутки.
        new(StartList, "StartListEnabled", false, StartListIntervalKey, 3),
        // П5: включена по умолчанию, а главный выключатель — ResultsAutoMode (умолчание off): иначе
        // включать пришлось бы двумя ключами. ResultsAutoEnabled = false — аварийный рычаг.
        // Шаг 1 ч: за тик одна строка, а перепроверку каждой решает ResultsAutoRules.RecheckAfter.
        new(ResultsAuto, "ResultsAutoEnabled", true, "ResultsAutoIntervalHours", 1),
        // П6: шаг 20 ч, а не 24 — вместе с окном «с 08:00 по Израилю» (ResultsAutoMailRules) письмо
        // каждый день приходит около восьми утра, а не уползает на тик позже каждые сутки.
        new(ResultsAutoMail, "ResultsAutoMailEnabled", true, "ResultsAutoMailIntervalHours", 20),
        // Шаг 20 ч вместе с окном ночи (LogligRowsNightRules: 01–06 по Израилю) — раз за ночь.
        new(LogligRowsNight, "LogligRowsNightEnabled", true, "LogligRowsNightIntervalHours", 20),
        // Включена по умолчанию: без неё предложения пользователей зависали бы в Suggested навсегда.
        new(LogligVerify, "LogligVerifyEnabled", true, "LogligVerifyIntervalHours", 24),
        // Выключена по умолчанию: каждый пловец — 1–3 платных запроса Serper.
        new(LogligBatch, "LogligBatchEnabled", false, "LogligBatchIntervalHours", 24),
        // Включена по умолчанию: пять скачиваний в сутки, ничего не применяет (решение Влада
        // 16.11.2026 — расписание, отложенное «до Azure», records-freshness-plan §7-2).
        new(RecordsCheck, "RecordsCheckEnabled", true, "RecordsCheckIntervalHours", 24),
        // Включена по умолчанию: без неё смена клуба не применилась бы никогда (Р98). Бесплатно —
        // карточка loglig публичная; ~1 запрос в секунду, ответ кэшируется на сутки.
        new(SwimmerClubCheck, "SwimmerClubCheckEnabled", true, "SwimmerClubCheckIntervalHours", 24),
        // Проба темпа :2053 (16.12.2026): выключена по умолчанию — включает Влад, когда пора мерить; шаг 3 ч для начала.
        new(Loglig2053Probe, Loglig2053ProbeEnabledKey, false, Loglig2053ProbeIntervalKey, 3),
        // Документы источников (20.12.2026): выключена по умолчанию — включает Влад, когда у папки Azure
        // есть право записи. Умолчание 24 ч; на проде раз в час (проверки по дате старта).
        new(SourceDocs, SourceDocsEnabledKey, false, SourceDocsIntervalKey, 24),
    ];

    public static JobDefinition Get(string name) => All.First(j => j.Name == name);
}

/// <summary>
/// Кто запустил прогон (колонка <c>Trigger</c> в <c>Sys_JobRunLog</c>). Строки, а не enum:
/// читаются прямо из SQL и стоят в CHECK <c>CK_Sys_JobRunLog_Trigger</c>.
/// </summary>
public static class JobTriggers
{
    /// <summary>Фоновое расписание (<c>ScheduledJob</c>).</summary>
    public const string Schedule = "schedule";

    /// <summary>Кнопка в админке.</summary>
    public const string Manual = "manual";

    /// <summary>Консольная команда (<c>--discovery-sync</c>).</summary>
    public const string Cli = "cli";

    /// <summary>Проход сразу после импорта (сверка новых кандидатов на смену клуба, Р98).</summary>
    public const string Import = "import";
}

/// <summary>
/// Настройки задачи по расписанию (Admin/Settings): включена ли и раз во сколько часов. Одно
/// место и для фонового сервиса, и для страницы /Admin/Jobs — иначе умолчания разъедутся.
/// </summary>
public sealed record JobDefinition(
    string Name, string EnabledKey, bool EnabledDefault, string IntervalKey, int DefaultIntervalHours)
{
    public bool IsEnabled(ISettingsService settings) => settings.GetValue(EnabledKey, EnabledDefault);

    /// <summary>Интервал между успешными прогонами; не меньше часа.</summary>
    public TimeSpan Interval(ISettingsService settings) =>
        TimeSpan.FromHours(Math.Max(1, settings.GetValue(IntervalKey, DefaultIntervalHours)));
}

/// <summary>История прогонов (<c>Sys_JobRunLog</c>): сколько строк держим на задачу.</summary>
public static class JobRunLog
{
    /// <summary>
    /// Последние прогоны каждой задачи; старше — удаляются при записи. 50 суточных прогонов —
    /// почти два месяца.
    /// </summary>
    public const int KeepPerJob = 50;

    /// <summary>Длина итога и ошибки в строке истории (колонки varchar(1000)).</summary>
    public const int MaxTextLength = 1000;

    /// <summary>Обрезать текст под колонку; пустой — null.</summary>
    public static string? Clip(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null
        : text.Length > MaxTextLength ? text[..MaxTextLength] : text;
}

/// <summary>
/// Итог прогона одной строкой — то, что видно в истории на /Admin/Jobs. Один текст на задачу,
/// кто бы её ни запустил (фон, кнопка, CLI).
/// </summary>
public static class JobRunSummaries
{
    public static string Discovery(DiscoverySyncResult r) =>
        $"на сайте {r.TotalOnSite}, новых {r.Added}, обновлено {r.Updated}, перенесено {r.Postponed}, пропало {r.Missing}";

    /// <summary>
    /// «окно 14 дн.: посмотрели 3 из 20 (рано 16, уже начались 1), забрано 3 из 3; loglig-id добыт у 1 из 4».
    /// Суточной догрузки loglig-id в тике не было — «loglig-id — в суточном тике». Заборы со статусом error
    /// в «забрано» не входят: «забрано 0 из 10, ошибка 10».
    /// </summary>
    public static string StartList(StartListSweepReport r, int daysAhead) =>
        r.Skipped is { } skipped
            ? $"окно {daysAhead} дн.: в окне {r.Total}, пора {r.Due} — заборы {skipped}; " +
              (r.DetailsRan ? $"loglig-id добыт у {r.DetailsResolved} из {r.DetailsChecked}" : "loglig-id — в суточном тике")
            :
        $"окно {daysAhead} дн.: посмотрели {r.Due} из {r.Total} (рано {r.TooEarly}, уже начались {r.Started}), " +
        $"забрано {r.Pulled} из {r.Due}" +
        (r.Failed > 0 ? $", ошибка {r.Failed}" : "") +
        // «Сначала SL» (08.12.2026): сколько заборов обошлись листом дня, без заплывов.
        (r.SheetEmpty + r.SheetUnchanged + r.SheetFailed > 0
            ? $" (SL пуст {r.SheetEmpty}, SL без изменений {r.SheetUnchanged}" +
              (r.SheetFailed > 0 ? $", SL не прочитался {r.SheetFailed}" : "") + ")"
            : "") + "; " +
        (r.DetailsRan
            ? $"loglig-id добыт у {r.DetailsResolved} из {r.DetailsChecked}"
            : "loglig-id — в суточном тике");

    /// <summary>
    /// «report: в окне 3, пора 1 — «ליגה …» #1234: взяла бы сама, 25m (venue)» или «…: ждёт тебя —
    /// бассейн не задан: …». П6: «import: … — затянула сама → #1923, 176 строк, 25m (venue)».
    /// </summary>
    public static string ResultsAuto(ResultsAutoTickReport r)
    {
        if (r.Mode == ResultsAutoModes.Off) return "режим off — ничего не делала";
        var head = $"{r.Mode}: в окне {r.InWindow}, пора {r.Due}";
        if (r.Row is not { } row)
            return r.InWindow == 0 ? $"{head} — прошедших стартов без результатов нет" : $"{head} — все проверены недавно";

        var verdict = ResultsAutoVerdicts.Label(row.Verdict);
        var imported = row.Import is { CompetitionId: int id } imp ? $" → #{id}, {imp.Created} строк" : "";
        var alerted = row.Import is { Alerted: true } ? "; письмо ушло" : "";
        var tail = row.Verdict is ResultsAutoVerdicts.WouldTake or ResultsAutoVerdicts.Imported
            ? $"{verdict}{imported}, {row.PoolType} ({row.PoolTypeSource})"
            : $"{verdict}{imported} — {ResultsAutoRules.JoinReasons(row.Reasons)}{alerted}";
        return $"{head} — «{row.Name}» #{row.OrgCompId}: {tail}";
    }

    /// <summary>«сводка ушла 1 адресату: затянуто 2, проблем 0, ждут 3» или «не отправлена — нечего сообщать».</summary>
    public static string ResultsAutoMail(ResultsAutoDigestReport r) =>
        r.Sent
            ? $"сводка ушла {r.Recipients} адрес.: затянуто {r.Imported}, проблем {r.Problems}, ждут {r.Waiting}"
            : $"не отправлена — {r.Skipped ?? "нечего сообщать"}";

    /// <summary>Ночь :2053 (этап 2б) одной строкой — <see cref="LogligNightRules.Summary"/>.</summary>
    public static string LogligRowsNight(LogligNightReport r) => LogligNightRules.Summary(r);

    public static string LogligVerify(LogligSuggestionVerifyReport r) =>
        r.Checked == 0
            ? "предложений нет"
            : $"проверено {r.Checked}, подтверждено {r.Verified}, отклонено {r.Rejected}, отложено {r.Skipped}";

    public static string TrainingReminders(TrainingReminderReport r) =>
        $"групп {r.Groups}: к отправке {r.Planned}, отправлено {r.Sent}, уже было {r.Skipped}, " +
        $"не доставлено {r.Failed}, умерших устройств удалено {r.RemovedDevices}";

    /// <summary>«сверено 12: confirmed 9 · archive 2 · old 1; запросов 10, из кэша 2, применено 9».</summary>
    public static string SwimmerClubCheck(SwimmerClubCheckReport r) =>
        r.Checked == 0
            ? "кандидатов нет"
            : r.Skipped is { } skipped && r.FromCache == 0
                ? $"кандидатов {r.Checked}, карточки loglig не открывались: {skipped}; вердикты прежние"
                : $"сверено {r.Checked}: " + string.Join(" · ", r.ByVerdict.OrderByDescending(v => v.Value).Select(v => $"{v.Key} {v.Value}"))
                  + $"; запросов {r.Requests}, из кэша {r.FromCache}, применено {r.Applied}"
                  + (r.Skipped is { } s ? $"; без кэша не сверяли: {s}" : "");

    /// <summary>Проба темпа :2053 одной строкой — <see cref="Loglig2053ProbeRules.Summary"/>.</summary>
    public static string Loglig2053Probe(Loglig2053ProbeOutcome o) => Loglig2053ProbeRules.Summary(o);

    /// <summary>Документы источников одной строкой — <see cref="Sources.SourceDocRules.Summary"/>.</summary>
    public static string SourceDocs(Sources.SourceDocsReport r) => Sources.SourceDocRules.Summary(r);

    /// <summary>Календарь источника одной строкой — <see cref="Sources.SourceDocRules.CalendarSummary"/>.</summary>
    public static string SourceCalendar(Sources.SourceCalendarReport r) => Sources.SourceDocRules.CalendarSummary(r);

    public static string LogligBatch(LogligBatchReport r, int perRun) =>
        r.Skipped is { } skipped ? $"лимит {perRun}: {skipped}" :
        $"лимит {perRun}: обработано {r.Processed}, привязано {r.Linked}, с кандидатами {r.WithCandidates}, впустую {r.NothingFound}";

    /// <summary>
    /// «источников 5: без изменений 3 · ждут Apply: wa-masters +2 ~1 · сбой: wa-junior».
    /// Счёт изменений — как в журнале: клетка с двумя хозяевами (country/*/open, И-13) не
    /// считается, иначе worldrecords «ждал бы Apply» каждый день.
    /// </summary>
    public static string RecordsCheck(IReadOnlyList<RecordSourceCheckResultDto> results)
    {
        var changed = results.Where(r => r.Outcome == RecordSourceCheckOutcomes.ChangesFound).ToList();
        var failed = results.Where(r => r.Outcome == RecordSourceCheckOutcomes.Failed).ToList();
        var unchanged = results.Count - changed.Count - failed.Count;

        var parts = new List<string> { $"источников {results.Count}: без изменений {unchanged}" };
        if (changed.Count > 0)
            parts.Add("ждут Apply: " + string.Join(", ", changed.Select(r =>
            {
                var added = r.Diff?.Added.Count(e => !RecordPlausibility.IsContestedSlot(e)) ?? 0;
                var edited = r.Diff?.Changed.Count(e => !RecordPlausibility.IsContestedSlot(e)) ?? 0;
                return $"{r.Source} +{added} ~{edited}";
            })));
        if (failed.Count > 0)
            parts.Add("сбой: " + string.Join(", ", failed.Select(r => r.Source)));
        return string.Join(" · ", parts);
    }
}

/// <summary>
/// «Пора ли запускать задачу» (решение В12, docs/plans/competitions-home-plan.md, часть В). Чистая
/// функция: время и журнал приходят снаружи (<c>IJobRunStore</c>), поэтому перезапуск процесса
/// задачу заново не запускает — раньше «последний запуск» был локальной переменной
/// (<see cref="DateTime.MinValue"/>), и каждый рестарт API сразу шёл наружу.
/// </summary>
public static class JobSchedule
{
    /// <summary>После неудачной попытки — не чаще раза в час: сайт лёг, долбить его каждые 5 минут незачем.</summary>
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);

    /// <summary>
    /// Через сколько заявка на прогон (<c>Sys_JobRuns.ClaimedAt</c>) считается брошенной: процесс
    /// убит (деплой, перезагрузка) и снять её некому. Самый долгий прогон расписания — минуты,
    /// так что два часа — с большим запасом; цена ошибки в обе стороны мала (задачи идемпотентны).
    /// </summary>
    public static readonly TimeSpan ClaimStaleAfter = TimeSpan.FromHours(2);

    /// <summary>Длина колонки <c>ClaimedBy</c>.</summary>
    public const int MaxClaimOwnerLength = 200;

    /// <summary>Заявка есть и ещё не протухла — задача идёт прямо сейчас.</summary>
    public static bool IsClaimLive(DateTime now, DateTime? claimedAt) =>
        claimedAt is { } at && now - at < ClaimStaleAfter;

    /// <summary>
    /// Никогда не запускалась → пора. Последняя попытка неудачна (позже последнего успеха или
    /// успеха не было) → пора, когда с неё прошло <paramref name="retryAfterFailure"/>. Иначе —
    /// когда с последнего успеха прошло <paramref name="interval"/>.
    /// </summary>
    public static bool IsDue(
        DateTime now, DateTime? lastSuccess, DateTime? lastAttempt, TimeSpan interval, TimeSpan retryAfterFailure)
    {
        if (lastSuccess is null && lastAttempt is null) return true;

        var failed = lastAttempt is DateTime attempt && (lastSuccess is null || attempt > lastSuccess.Value);
        if (failed) return now - lastAttempt!.Value >= retryAfterFailure;

        return now - lastSuccess!.Value >= interval;
    }

    /// <summary>
    /// Когда задаче станет пора — по тому же правилу, что <see cref="IsDue"/>. null — пора сразу
    /// (не запускалась). Фон смотрит журнал раз в несколько минут, так что реальный запуск —
    /// ближайший тик после этого момента.
    /// </summary>
    public static DateTime? NextDueAt(
        DateTime? lastSuccess, DateTime? lastAttempt, TimeSpan interval, TimeSpan retryAfterFailure)
    {
        if (lastSuccess is null && lastAttempt is null) return null;

        var failed = lastAttempt is DateTime attempt && (lastSuccess is null || attempt > lastSuccess.Value);
        return failed ? lastAttempt!.Value + retryAfterFailure : lastSuccess!.Value + interval;
    }
}
