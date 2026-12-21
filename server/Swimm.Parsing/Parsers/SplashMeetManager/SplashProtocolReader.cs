using Swimm.Application.Abstractions;

namespace Swimm.Parsing.Parsers.SplashMeetManager;

/// <summary>
/// Читалка итогового протокола Splash Meet Manager для задачи <c>source-docs</c>: PDF → JSON-контракт
/// импорта (<see cref="SplashResultsParser"/> → <see cref="SplashMeetCheck"/> → <see cref="SplashImportMapper"/>).
/// Правило то же, что у пробной команды <c>--splash-import</c>: протокол, разобранный НЕ чисто
/// (непонятые строки или расхождения самопроверок), не вносится — лучше пустое место, чем кривые
/// результаты на сайте. Замечания переводчика (неизвестный стиль и т. п.) — тоже отказ: при ручной
/// пробе их читает человек, здесь читать некому.
/// </summary>
public sealed class SplashProtocolReader : ISourceProtocolReader
{
    public SourceProtocolRead Read(byte[] content, SourceProtocolRequest request)
    {
        var meet = new SplashResultsParser().Parse(content);
        var check = SplashMeetCheck.Run(meet);
        if (meet.Unparsed.Count > 0 || check.Findings.Count > 0)
            return Refuse($"протокол разобран не чисто: непонятых строк {meet.Unparsed.Count}, " +
                          $"расхождений самопроверок {check.Findings.Count} — смотреть --splash-report");

        var file = SplashImportMapper.Map(meet, new SplashImportOptions(
            request.CompetitionName, request.Country, request.FallbackDate, request.SourceKey, request.SourceExternalKey));
        if (file.Rows.Count == 0) return Refuse("в протоколе не найдено ни одного результата");
        if (file.Notes.Count > 0)
            return Refuse("переводчик не всё узнал: " + string.Join("; ", file.Notes.Take(5)));

        var days = file.Rows.Select(r => r.Date).Distinct(StringComparer.Ordinal).Count();
        return new SourceProtocolRead(null, file.ToJson(), file.Rows.Count, days, file.Notes);
    }

    private static SourceProtocolRead Refuse(string reason) => new(reason, null, 0, 0, []);
}
