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

    public static class Statuses
    {
        /// <summary>Рано: файла на loglig ещё нет (результаты — до старта) или до старта больше окна службы.</summary>
        public const string Waiting = "waiting";
        public const string ToDownload = "to_download";
        /// <summary>Лежит в папке соревнования (папка не прочитана — есть в базе): качать не нужно.</summary>
        public const string Downloaded = "downloaded";
        /// <summary>Есть, но неполный — нужен свежий файл.</summary>
        public const string Redownload = "redownload";
    }

    public const string StartListFile = "start-list.pdf";
    /// <summary>Регламент кладут как <c>takanon.pdf</c>; старое имя <c>regulation.pdf</c> тоже узнаём.</summary>
    public const string RegulationFile = "takanon.pdf";
    public const string ResultsFile = "results.pdf";

    /// <summary>Ключ файла по имени в папке; null — имя не из наших (служебное, чужое).</summary>
    public static string? KeyOf(string? fileName) => fileName?.Trim().ToLowerInvariant() switch
    {
        StartListFile => StartListAll,
        RegulationFile or "regulation.pdf" => Regulation,
        ResultsFile => Results,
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
            var status = ByFolder(f, Results, results);
            InboxCheckDto? check = null;
            if (status is Statuses.ToDownload or Statuses.Redownload)
                check = Gate(ref status, InboxTaskRules.ResultsChecksPerDay, f.ResultsAttempts, f, today, now, null);
            files[Results] = new InboxFileDto(LogligUrls.ResultsPdf(l), ResultsFile, status, null, check);
        }

        return files;
    }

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
