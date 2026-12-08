using System.Globalization;
using System.Net;
using System.Text;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Когда шлём сводку results-auto (П6, Р-5: раз в сутки). Чистые правила — тесты без часов и почты.
/// </summary>
public static class ResultsAutoMailRules
{
    /// <summary>Сводка — не раньше этого часа по Израилю: утром, когда вечерние импорты уже прошли.</summary>
    public const int FromLocalHour = 8;

    /// <summary>Адресаты сводки и писем «не сошлось» — ключ Admin/Settings; пусто — все активные Admin.</summary>
    public const string RecipientsKey = "ResultsAutoMailTo";

    /// <summary>Пора ли по часам: с <see cref="FromLocalHour"/> по Израилю. «Раз в сутки» держит журнал задачи.</summary>
    public static bool InSendWindow(DateTime nowUtc) => IsraelTime.ToLocal(nowUtc).Hour >= FromLocalHour;

    /// <summary>
    /// Начало периода сводки: прошлое отправленное письмо (успех задачи), но не дальше двух суток —
    /// после долгого простоя сводка не должна вспоминать всё с начала времён.
    /// </summary>
    public static DateTime Since(DateTime? lastSuccessUtc, DateTime nowUtc)
        => lastSuccessUtc is { } at && at > nowUtc.AddDays(-2) ? at : nowUtc.AddDays(-1);

    /// <summary>Адресаты из настройки: через запятую/точку с запятой/пробел, без дублей; пусто — пустой список.</summary>
    public static IReadOnlyList<string> ParseRecipients(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? []
            : value.Split([',', ';', ' ', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(e => e.Contains('@'))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
}

/// <summary>Строка «Входящих», которую results-auto затянула сама (или пыталась) — для сводки.</summary>
public sealed record ResultsAutoMailRow(
    int DiscoveredId, int OrgCompId, string Name, DateTime DateEnd, string Verdict, string? Reason,
    DateTime? CheckedAt, int? CompetitionId, string? PoolType);

/// <summary>
/// Тексты писем results-auto (П6). По-русски: письмо — часть админки (правило «UI только English» —
/// про витрину). Имена и причины экранируются: они приходят с isr.org.il и из протокола.
/// </summary>
public static class ResultsAutoMail
{
    private const string AdminHint = "в ProdAdmin: /Admin/Competitions";

    /// <summary>Письмо сразу: автоимпорт не сошёлся или не удался.</summary>
    public static (string Subject, string Html) Alert(ResultsAutoRowOutcome row, string siteBase)
    {
        var failed = row.Verdict == ResultsAutoVerdicts.ImportFailed;
        var subject = failed
            ? $"SwimHub: автоимпорт не удался — {row.Name}"
            : $"SwimHub: автоимпорт затянул, но не сошлось — {row.Name}";
        var html = new StringBuilder();
        html.Append("<p>results-auto (режим import), ").Append(E(row.Name))
            .Append(" — compID ").Append(row.OrgCompId).Append(", ").Append(Day(row.DateEnd)).Append("</p>");
        html.Append(failed
            ? "<p><b>Импорт ничего не записал.</b> Строка ждёт тебя — сама задача её больше не возьмёт.</p>"
            : "<p><b>Результаты на сайте</b> (Р76: напечатанное в протоколе показываем), но проверка после импорта не сошлась — посмотри.</p>");
        html.Append("<ul>");
        foreach (var r in row.Reasons) html.Append("<li>").Append(E(r)).Append("</li>");
        html.Append("</ul>");
        if (row.Import is { } imp)
        {
            if (imp.CompetitionId is int id)
                html.Append("<p>Соревнование: <a href=\"").Append(E(CompetitionUrl(siteBase, id))).Append("\">#").Append(id).Append("</a>, строк ")
                    .Append(imp.Created).Append(", бассейн ").Append(E(row.PoolType ?? "?")).Append("</p>");
            if (!string.IsNullOrWhiteSpace(imp.Reconciliation))
                html.Append("<p>Сверка: ").Append(E(imp.Reconciliation)).Append("</p>");
            if (!string.IsNullOrWhiteSpace(imp.DataChecks))
                html.Append("<p>").Append(E(imp.DataChecks)).Append("</p>");
        }
        html.Append("<p>").Append(E(AdminHint)).Append(", /Admin/Health; isr.org.il: ")
            .Append("<a href=\"https://isr.org.il/comp.asp?compID=").Append(row.OrgCompId).Append("\">comp.asp?compID=")
            .Append(row.OrgCompId).Append("</a></p>");
        return (subject, html.ToString());
    }

    /// <summary>
    /// Сводка за период. null — сообщать нечего (ничего не затянуто и никто не ждёт): письмо не шлём.
    /// </summary>
    /// <param name="auto">Затянутые сами за период (imported / import-mismatch / import-failed).</param>
    /// <param name="waiting">Ждут Влада сейчас — тот же список, что «Требует внимания» на /Admin/Jobs.</param>
    public static (string Subject, string Html)? Digest(
        IReadOnlyList<ResultsAutoMailRow> auto, IReadOnlyList<ResultsAutoWaitingRow> waiting,
        DateTime sinceUtc, DateTime nowUtc, string siteBase)
    {
        if (auto.Count == 0 && waiting.Count == 0) return null;

        var ok = auto.Where(a => a.Verdict == ResultsAutoVerdicts.Imported).ToList();
        var mismatch = auto.Where(a => a.Verdict == ResultsAutoVerdicts.ImportMismatch).ToList();
        var failed = auto.Where(a => a.Verdict == ResultsAutoVerdicts.ImportFailed).ToList();

        var parts = new List<string>();
        if (ok.Count + mismatch.Count > 0) parts.Add($"затянуто само {ok.Count + mismatch.Count}");
        if (mismatch.Count + failed.Count > 0) parts.Add($"проблем {mismatch.Count + failed.Count}");
        if (waiting.Count > 0) parts.Add($"ждут тебя {waiting.Count}");
        var subject = "SwimHub: результаты стартов — " + string.Join(", ", parts);

        var html = new StringBuilder();
        html.Append("<p>results-auto, ").Append(Local(sinceUtc)).Append(" — ").Append(Local(nowUtc)).Append(" (время Израиля)</p>");

        Section(html, "Затянуто само, сверка сошлась", ok, a =>
            $"{Link(a, siteBase)} — {E(Day(a.DateEnd))}, {E(a.PoolType ?? "?")}");
        Section(html, "Затянуто, но не сошлось — посмотри", mismatch, a =>
            $"{Link(a, siteBase)} — {E(Day(a.DateEnd))}: {E(a.Reason ?? "причина не записана")}");
        Section(html, "Импорт не удался — ждёт тебя", failed, a =>
            $"{E(a.Name)} (compID {a.OrgCompId}, {E(Day(a.DateEnd))}): {E(a.Reason ?? "причина не записана")}");
        Section(html, "Ждут тебя (не взяты сами)", waiting.ToList(), w =>
            $"{E(w.Name)}{(w.OrgCompId > 0 ? $" (compID {w.OrgCompId})" : "")}: {E(WaitingLabel(w))} — {E(w.Reason ?? "причина не записана")}");

        html.Append("<p>").Append(E(AdminHint)).Append(" (фильтр «ждут тебя»), /Admin/Jobs.</p>");
        return (subject, html.ToString());
    }

    private static void Section<T>(StringBuilder html, string title, IReadOnlyList<T> rows, Func<T, string> line)
    {
        if (rows.Count == 0) return;
        html.Append("<h3>").Append(E(title)).Append(" — ").Append(rows.Count).Append("</h3><ul>");
        foreach (var r in rows) html.Append("<li>").Append(line(r)).Append("</li>");
        html.Append("</ul>");
    }

    private static string WaitingLabel(ResultsAutoWaitingRow w) => w.Verdict switch
    {
        ResultsAutoVerdicts.NotFinished => "результаты до сих пор неполные",
        ResultsAutoVerdicts.Empty => "протокола до сих пор нет",
        ResultsAutoVerdicts.ImportFailed => "автоимпорт не удался",
        PartialResultsWaiting.Verdict => "затянуто неполным",
        _ => "не взят сам",
    };

    private static string Link(ResultsAutoMailRow a, string siteBase) =>
        a.CompetitionId is int id
            ? $"<a href=\"{E(CompetitionUrl(siteBase, id))}\">{E(a.Name)}</a>"
            : E(a.Name);

    /// <summary>Страница соревнования на сайте (<c>routes.competition</c>).</summary>
    public static string CompetitionUrl(string siteBase, int id) => $"{siteBase.TrimEnd('/')}/competitions/{id}";

    private static string Day(DateTime d) => d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture);

    private static string Local(DateTime utc) =>
        IsraelTime.ToLocal(utc).ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);

    private static string E(string s) => WebUtility.HtmlEncode(s);
}
