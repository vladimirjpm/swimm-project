using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using static Swimm.Application.Inbox.InboxStatusRules;

namespace Swimm.Application.Inbox;

/// <summary>
/// Поле <c>files</c> JSON-ответа «что качать» (просьба Влада 18.12.2026): по каждому файлу соревнования —
/// откуда качать, под каким именем положить и одно слово «что с ним делать». Для программы друга:
/// ей не нужно самой сводить <c>startListState</c>/<c>protocolState</c>/<c>links</c>.
///
/// В словаре только файлы, с которыми есть что делать или которые уже есть: ненужного
/// (старт прошёл, отменено) и соревнования без loglig-id в нём нет.
///
/// Папка соревнования в хранилище тоже считается (Влад, 18–19.12.2026): файл уже есть у нас в базе ИЛИ лежит
/// в папке — <c>downloaded</c>; нет ни там, ни там — <c>to_download</c>. Качать повторно то, что уже разобрано,
/// незачем. Папку прочитать не удалось
/// (<see cref="InboxStatusFacts.FolderFiles"/> = null: хранилище не настроено или не ответило) —
/// считаем только по базе.
///
/// Стартовый лист и таканон просим не раньше, чем за них берётся служба (Влад, 19.12.2026): до первого слота
/// уровня 1 — <see cref="InboxStatusFacts.DownloadWindowDays"/> дней до старта — статус <c>waiting</c>,
/// с этого дня <c>to_download</c>. Старт 01.01 → <c>to_download</c> с 29.12.
/// </summary>
public static class InboxDownloadRules
{
    /// <summary>Общий стартовый лист всех дней одним PDF.</summary>
    public const string StartListAll = "SL_ALL";
    public const string Regulation = "REGULATION";
    public const string Results = "RESULTS";
    /// <summary>Результаты с промежуточными, один PDF на соревнование; только у многодневных (<see cref="InboxDailyRules"/>).</summary>
    public const string ResultsSplits = "RESULTS_SPLITS";

    public static class Statuses
    {
        /// <summary>Рано: файла на loglig ещё нет (результаты — до старта) или до старта больше окна службы.</summary>
        public const string Waiting = "waiting";
        public const string ToDownload = "to_download";
        /// <summary>Лежит в папке соревнования (папка не прочитана — есть в базе): качать не нужно.</summary>
        public const string Downloaded = "downloaded";
        /// <summary>Есть, но неполный или мог устареть — нужен свежий файл.</summary>
        public const string Redownload = "redownload";
    }

    public const string StartListFile = "start-list.pdf";
    /// <summary>Регламент кладут как <c>takanon.pdf</c>; старое имя <c>regulation.pdf</c> тоже узнаём.</summary>
    public const string RegulationFile = "takanon.pdf";
    public const string ResultsFile = "results.pdf";
    public const string ResultsSplitsFile = "results-splits.pdf";

    /// <summary>Ключ файла по имени в папке; null — имя не из наших (служебное, чужое).</summary>
    public static string? KeyOf(string? fileName) => fileName?.Trim().ToLowerInvariant() switch
    {
        StartListFile => StartListAll,
        RegulationFile or "regulation.pdf" => Regulation,
        ResultsFile => Results,
        ResultsSplitsFile => ResultsSplits,
        _ => null,
    };

    public static IReadOnlyDictionary<string, InboxFileDto> Build(
        InboxStatusFacts f, string startListState, string regulationState, string protocolState, DateOnly today,
        DateTime? nowUtc = null)
    {
        var now = nowUtc ?? DateTime.SpecifyKind(today.ToDateTime(new TimeOnly(12, 0)), DateTimeKind.Utc);
        var early = f.Start.DayNumber - today.DayNumber > f.DownloadWindowDays;
        var files = new Dictionary<string, InboxFileDto>(3);
        if (f.LogligId is not int l) return files;

        var startList = startListState switch
        {
            StartListStates.Have => f.LastPullStatus == "partial" ? Statuses.Redownload : Statuses.Downloaded,
            StartListStates.Needed => Statuses.ToDownload,
            _ => null,
        };
        if (startList is not null)
        {
            // Числа программы loglig «записалось/участвует». Участников 0 — посева нет, листа ещё нет: ждём.
            // Что уже есть в базе (downloaded), ждать не заставляем.
            var counts = f is { LogligRegistered: int reg, LogligParticipants: int part }
                ? FormattableString.Invariant($"{reg}/{part}")
                : null;
            if (f.LogligParticipants == 0 && startList != Statuses.Downloaded) startList = Statuses.Waiting;
            var status = NotBeforeWindow(ByFolder(f, StartListAll, startList), early);
            // Попытки друга (links.json): листа ещё нет — просим не чаще, чем положено уровнем 1.
            InboxCheckDto? check = null;
            if (status is Statuses.ToDownload or Statuses.Waiting)
            {
                var morning = f.Sweep.QuietToLocalHour;
                check = early
                    ? InboxAttemptRules.BeforeWindow(f.StartListAttempts, today, f.Start.AddDays(-f.DownloadWindowDays), morning)
                    : InboxAttemptRules.Build(
                        Mapping.StartListSweepRules.SlotsFor(f.Start.DayNumber - today.DayNumber, f.Sweep).Count,
                        f.StartListAttempts, today, morning);
                if (status == Statuses.ToDownload && !InboxAttemptRules.Due(check, now)) status = Statuses.Waiting;
            }
            // Лист есть, но посев могли поменять: накануне и в дни соревнования просим свежий раз в день.
            else if (status == Statuses.Downloaded && StartListRefreshDue(f, startListState, protocolState, today, now))
            {
                status = Statuses.Redownload;
                check = EveningFinalsDue(f, today, now) ? EveningFinalsCheck(f, today) : StartListRefreshCheck(f, today);
            }
            // Причина отказа видна, пока лежащий файл не заменён и лист всё ещё нужен.
            var rejected = status == Statuses.Downloaded ? null : f.StartListRejected;
            files[StartListAll] = new InboxFileDto(LogligUrls.StartListAll(l), StartListFile, status, counts, check, rejected);
        }

        var regulation = regulationState switch
        {
            RegulationStates.Have => Statuses.Downloaded,
            RegulationStates.Needed => Statuses.ToDownload,
            _ => null,
        };
        if (regulation is not null)
        {
            var status = NotBeforeWindow(ByFolder(f, Regulation, regulation), early);
            // Перед результатами таканон берём ещё раз (Влад, 19.12.2026): к старту его могли поменять.
            if (status == Statuses.Downloaded && InboxTaskRules.RegulationRecheckDue(f, protocolState, today))
                status = Statuses.Redownload;
            var check = Gate(ref status, InboxTaskRules.RegulationChecksPerDay, f.RegulationAttempts, f, today, now,
                early ? f.Start.AddDays(-f.DownloadWindowDays) : null);
            var url = f.RegulationUrl is { Length: > 0 } own ? own
                : f.ReportedRegulationUrl is { Length: > 0 } reported ? reported : null;
            files[Regulation] = new InboxFileDto(url, RegulationFile, status, null, check);
        }

        var results = protocolState switch
        {
            ProtocolStates.Have => Statuses.Downloaded,
            ProtocolStates.Partial => Statuses.Redownload,
            ProtocolStates.Needed or ProtocolStates.Today => Statuses.ToDownload,
            ProtocolStates.AfterStart => Statuses.Waiting,
            _ => null,
        };
        if (results is not null)
        {
            // Многодневное: PDF растёт каждый день — решает свежесть файла, а не то, что он лежит.
            var daily = InboxDailyRules.IsMultiDay(f) && protocolState != ProtocolStates.Have;
            var status = daily ? InboxDailyRules.ResultsStatus(f, now) : ByFolder(f, Results, results);
            InboxCheckDto? check = null;
            if (status is Statuses.ToDownload or Statuses.Redownload)
                check = Gate(ref status, InboxTaskRules.ResultsChecksPerDay, f.ResultsAttempts, f, today, now, null);
            files[Results] = new InboxFileDto(LogligUrls.ResultsPdf(l), ResultsFile, status, null, check);

            if (daily)
            {
                var splits = InboxDailyRules.SplitsStatus(f, now);
                InboxCheckDto? splitsCheck = null;
                if (splits is Statuses.ToDownload or Statuses.Redownload)
                    splitsCheck = Gate(ref splits, InboxTaskRules.ResultsChecksPerDay, f.SplitsAttempts, f, today, now, null);
                files[ResultsSplits] = new InboxFileDto(
                    LogligUrls.ResultsPdf(l, splits: true), ResultsSplitsFile, splits, null, splitsCheck);
            }
        }

        return files;
    }

    /// <summary>
    /// Стартовый лист пора скачать заново (Влад, 22.12.2026): посев меняют и накануне, и в дни соревнования
    /// (16923: за двое суток 26 новых заявок и 359 перестановок), а лежащий файл сам об этом не скажет.
    /// Раз в день, с утра (конец тихих часов), от кануна старта до последнего дня. Не просим, если сегодня лист
    /// уже занесён, сегодня уже была попытка (с любым итогом) или результаты затянуты целиком.
    /// Лист в папке, которого ещё нет в базе, сюда не входит: он только что положен и ждёт занесения.
    /// </summary>
    private static bool StartListRefreshDue(
        InboxStatusFacts f, string startListState, string protocolState, DateOnly today, DateTime nowUtc)
    {
        if (startListState != StartListStates.Have || f.Cancelled) return false;
        if (today < f.Start.AddDays(-1) || today > f.End) return false;
        if (protocolState is not (ProtocolStates.AfterStart or ProtocolStates.Today or ProtocolStates.Partial)) return false;

        if (Local(nowUtc).Hour < f.Sweep.QuietToLocalHour) return false;
        if (EveningFinalsDue(f, today, nowUtc)) return true;
        if (f.LastPullStatus == "ok" && f.LastPullAt is { } pulled
            && DateOnly.FromDateTime(Local(pulled)) >= today) return false;

        return InboxAttemptRules.Due(StartListRefreshCheck(f, today), nowUtc);
    }

    /// <summary>
    /// Второй раз за день — за вечерними финалами (Влад, 23.12.2026): loglig расставляет их после утра, и утренний
    /// лист кончается последним предварительным. С <see cref="InboxTaskRules.EveningFinalsFromHour"/>:00, если за
    /// сегодня есть предварительные без финалов. Одна просьба: попытка или занесение после этого часа её снимают,
    /// утренние — нет.
    /// </summary>
    public static bool EveningFinalsDue(InboxStatusFacts f, DateOnly today, DateTime nowUtc)
    {
        if (!f.FinalsPendingDays.Contains(today)) return false;
        var from = today.ToDateTime(new TimeOnly(InboxTaskRules.EveningFinalsFromHour, 0));
        if (Local(nowUtc) < from) return false;
        if (f.LastPullStatus == "ok" && f.LastPullAt is { } pulled && Local(pulled) >= from) return false;
        return f.StartListAttempts?.CheckedAt is not { } tried || Local(tried.UtcDateTime) < from;
    }

    /// <summary>Утренняя попытка вечерней не мешает: в лимит дня всегда входит ещё одна.</summary>
    private static InboxCheckDto EveningFinalsCheck(InboxStatusFacts f, DateOnly today)
    {
        var check = StartListRefreshCheck(f, today);
        return check with { ChecksPerDay = check.AttemptsToday + 1, NextCheckAt = null };
    }

    private static InboxCheckDto StartListRefreshCheck(InboxStatusFacts f, DateOnly today) =>
        InboxAttemptRules.Build(
            InboxTaskRules.StartListRefreshChecksPerDay, f.StartListAttempts, today, f.Sweep.QuietToLocalHour);

    private static DateTime Local(DateTime utc) => IsraelTime.ToLocal(DateTime.SpecifyKind(utc, DateTimeKind.Utc));

    /// <summary>
    /// Блок попыток файла, который ещё нужен, и поправка статуса: попытки на сегодня выбраны или пауза после
    /// последней не прошла — «нужен» становится «ждём». <paramref name="opens"/> — день открытия окна службы,
    /// когда до него ещё рано. Файлу, который уже есть, блок не нужен — null.
    /// </summary>
    private static InboxCheckDto? Gate(ref string status, int checksPerDay, InboxAttempts? attempts,
        InboxStatusFacts f, DateOnly today, DateTime nowUtc, DateOnly? opens)
    {
        if (status is not (Statuses.ToDownload or Statuses.Redownload or Statuses.Waiting)) return null;
        var morning = f.Sweep.QuietToLocalHour;
        var check = opens is { } day
            ? InboxAttemptRules.BeforeWindow(attempts, today, day, morning)
            : InboxAttemptRules.Build(checksPerDay, attempts, today, morning);
        if (status != Statuses.Waiting && !InboxAttemptRules.Due(check, nowUtc)) status = Statuses.Waiting;
        return check;
    }

    /// <summary>Рано просить: до окна службы «нужен» превращается в «ждём». Что уже лежит — не трогаем.</summary>
    private static string NotBeforeWindow(string status, bool early) =>
        early && status == Statuses.ToDownload ? Statuses.Waiting : status;

    /// <summary>
    /// Статус с поправкой на папку: «нужен» становится «скачан», если файл уже лежит в папке. Остальное папка
    /// не меняет: что есть в базе — и так скачано, «ждём» — файла ещё нет на loglig, «нужен свежий» — лежит неполный.
    /// </summary>
    private static string ByFolder(InboxStatusFacts f, string key, string byDatabase)
    {
        if (f.FolderFiles is not { } folder) return byDatabase;
        // Лист в папке занесение не приняло (И2) — он не «скачан», нужен новый.
        if (key == StartListAll && f.StartListRejected is not null) return byDatabase;
        return byDatabase == Statuses.ToDownload && folder.Contains(key) ? Statuses.Downloaded : byDatabase;
    }
}
