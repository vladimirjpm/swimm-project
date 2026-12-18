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
/// </summary>
public static class InboxDownloadRules
{
    /// <summary>Общий стартовый лист всех дней одним PDF.</summary>
    public const string StartListAll = "SL_ALL";
    public const string Regulation = "REGULATION";
    public const string Results = "RESULTS";

    public static class Statuses
    {
        /// <summary>Рано: файла на loglig ещё нет (результаты — до старта).</summary>
        public const string Waiting = "waiting";
        public const string ToDownload = "to_download";
        /// <summary>Уже есть в базе — качать не нужно.</summary>
        public const string Downloaded = "downloaded";
        /// <summary>Есть, но неполный — нужен свежий файл.</summary>
        public const string Redownload = "redownload";
    }

    public static IReadOnlyDictionary<string, InboxFileDto> Build(
        InboxStatusFacts f, string startListState, string regulationState, string protocolState)
    {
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
            files[StartListAll] = new InboxFileDto(LogligUrls.StartListAll(l), "start-list.pdf", startList, counts);
        }

        var regulation = regulationState switch
        {
            RegulationStates.Have => Statuses.Downloaded,
            RegulationStates.Needed => Statuses.ToDownload,
            _ => null,
        };
        if (regulation is not null)
            files[Regulation] = new InboxFileDto(f.RegulationUrl is { Length: > 0 } url ? url : null, "regulation.pdf", regulation);

        var results = protocolState switch
        {
            ProtocolStates.Have => Statuses.Downloaded,
            ProtocolStates.Partial => Statuses.Redownload,
            ProtocolStates.Needed or ProtocolStates.Today => Statuses.ToDownload,
            ProtocolStates.AfterStart => Statuses.Waiting,
            _ => null,
        };
        if (results is not null)
            files[Results] = new InboxFileDto(LogligUrls.ResultsPdf(l), "results.pdf", results);

        return files;
    }
}
