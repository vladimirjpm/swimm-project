using System.Globalization;
using System.Net;
using System.Text;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;

namespace Swimm.API.Inbox;

/// <summary>
/// HTML-таблица «что качать» для <c>GET /api/inbox/status</c> (docs/plans/azure-inbox-plan.md §7-бис).
/// Страница для одного человека, открывается прямо в браузере — без скриптов и внешних файлов,
/// стиль встроен. Подписи по-русски, как в плане (это не витрина сайта); названия — как в базе, на иврите.
///
/// ⚠ Ключ лежит в адресе страницы. Поэтому <c>referrer</c> выключен и мета-тегом, и
/// <c>rel="noreferrer"</c> у каждой ссылки: переход на loglig не должен унести адрес с ключом.
/// </summary>
public static class InboxStatusHtml
{
    public static string Render(InboxStatusDto status)
    {
        var sb = new StringBuilder(16 * 1024);
        sb.Append("""
            <!DOCTYPE html>
            <html lang="ru"><head><meta charset="utf-8">
            <meta name="viewport" content="width=device-width, initial-scale=1">
            <meta name="referrer" content="no-referrer">
            <meta name="robots" content="noindex, nofollow">
            <title>Что качать — ISR</title>
            <style>
            body{font:15px/1.4 system-ui,-apple-system,Segoe UI,Roboto,Arial,sans-serif;margin:16px;color:#1a1a1a;background:#fafafa}
            h1{font-size:20px;margin:0 0 4px}
            h2{font-size:17px;margin:28px 0 4px}
            .sub{color:#666;margin:0 0 14px}
            table{border-collapse:collapse;background:#fff;width:100%;max-width:1200px}
            th,td{border:1px solid #ddd;padding:6px 8px;vertical-align:top;text-align:left}
            th{background:#f0f0f0;font-weight:600}
            tr.need td{background:#fff8e1}
            tr.past td{color:#777}
            .name{font-weight:600}
            .muted{color:#777;font-size:13px}
            .folder{font-family:ui-monospace,Consolas,monospace;font-size:12px;color:#888}
            .ok{color:#2e7d32}
            .warn{color:#b26a00}
            .bad{color:#c62828;font-weight:700}
            a{color:#1565c0}
            td.links{font-size:13px;white-space:nowrap}
            td.links a{display:inline-block;margin:0 6px 2px 0}
            td.files{font-size:13px;white-space:nowrap}
            td.files code{font-family:ui-monospace,Consolas,monospace}
            </style></head><body>
            """);

        sb.Append("<h1>Что качать — ISR</h1>");
        sb.Append("<p class=\"sub\">")
          .Append(Day(status.From)).Append(" – ").Append(Day(status.To))
          .Append(" · сегодня ").Append(Day(status.Today))
          .Append(" · обновлено ").Append(Local(status.GeneratedAt))
          .Append(" · ссылка личная, не пересылай</p>");

        Tasks(sb, status);

        if (status.Competitions.Count == 0)
        {
            sb.Append("<p>В эти дни качать нечего.</p>");
            Cards(sb, status);
            sb.Append("</body></html>");
            return sb.ToString();
        }

        sb.Append("<h2>Соревнования</h2>");
        sb.Append("<table><thead><tr><th>Даты</th><th>Соревнование</th><th>loglig</th>")
          .Append("<th>Старт-лист</th><th>Регламент</th><th>Протокол</th><th>Чего не хватает</th><th>Файлы и статусы</th><th>Ссылки</th></tr></thead><tbody>");

        foreach (var c in status.Competitions)
        {
            var cls = c.Needs.Count > 0 ? "need" : c.DateEnd < status.Today ? "past" : "";
            sb.Append("<tr").Append(cls.Length > 0 ? $" class=\"{cls}\"" : "").Append('>');

            sb.Append("<td>").Append(Dates(c)).Append("</td>");

            sb.Append("<td><div class=\"name\" dir=\"auto\">").Append(E(c.Name)).Append("</div>");
            if (!string.IsNullOrWhiteSpace(c.Venue))
                sb.Append("<div class=\"muted\" dir=\"auto\">").Append(E(c.Venue)).Append("</div>");
            sb.Append("<div class=\"muted\">compID ").Append(c.OrgCompId)
              .Append(" · ").Append(Link(c.IsrUrl, "isr.org.il")).Append("</div>");
            sb.Append("<div class=\"folder\">Папка: <span dir=\"ltr\">").Append(E(c.Folder)).Append("</span></div></td>");

            sb.Append("<td>").Append(c.LogligUrl is null ? "<span class=\"muted\">ещё нет</span>" : Link(c.LogligUrl, c.LogligId!.Value.ToString(CultureInfo.InvariantCulture))).Append("</td>");
            sb.Append("<td>").Append(StartList(c)).Append("</td>");
            sb.Append("<td>").Append(Regulation(c)).Append("</td>");
            sb.Append("<td>").Append(Protocol(c)).Append("</td>");
            sb.Append("<td>").Append(Needs(c)).Append("</td>");
            sb.Append("<td class=\"files\">").Append(Files(c)).Append("</td>");
            sb.Append("<td class=\"links\">").Append(Links(c)).Append("</td>");
            sb.Append("</tr>");
        }

        sb.Append("</tbody></table>");
        Cards(sb, status);
        sb.Append("<p class=\"muted\">То же в JSON — добавь к адресу <code>&amp;format=json</code>.</p>");
        sb.Append("</body></html>");
        return sb.ToString();
    }

    /// <summary>
    /// Первая таблица: задания «делать сейчас» в порядке выполнения (<c>InboxTaskRules</c>) — то же, что
    /// <c>tasks</c> в JSON. После каждого программа шлёт отчёт с id задания.
    /// </summary>
    private static void Tasks(StringBuilder sb, InboxStatusDto status)
    {
        sb.Append("<h2>Задания сейчас</h2>");
        if (status.Tasks.Count == 0)
        {
            sb.Append("<p class=\"sub\">Сейчас заданий нет.</p>");
            return;
        }
        sb.Append("<p class=\"sub\">Сверху вниз. После каждого — отчёт <code>POST /api/inbox/report</code> с id задания: <code>found</code> или <code>not_found</code>. Страницы loglig (программа, результаты дисциплины) сохраняй как есть (HTML): по ним сайт узнаёт id пловцов.</p>");
        sb.Append("<table><thead><tr><th>№</th><th>Что сделать</th><th>Для чего</th><th>Откуда</th><th>Что вернуть</th><th>id задания</th></tr></thead><tbody>");
        foreach (var t in status.Tasks)
        {
            sb.Append("<tr class=\"need\"><td>").Append(t.Priority.ToString(CultureInfo.InvariantCulture)).Append("</td>");
            sb.Append("<td dir=\"auto\">").Append(E(t.What));
            if (t.Check is { } check)
                sb.Append("<div class=\"muted\">").Append(Check(check)).Append("</div>");
            sb.Append("</td><td><div class=\"name\" dir=\"auto\">").Append(E(t.Title)).Append("</div></td>");
            sb.Append("<td>").Append(t.Url is null ? "<span class=\"muted\">—</span>" : Link(t.Url, "открыть")).Append("</td>");
            // Карточка пловца: файл не нужен — клуб и пол приходят прямо в отчёте (файл в папке — запасной путь).
            sb.Append("<td class=\"folder\">").Append(
                t.Kind == InboxTaskRules.Kinds.Card ? "в отчёте: <code>club</code> и <code>gender</code>"
                : t.Kind == InboxTaskRules.Kinds.LogligId ? "в отчёте: <code>logligId</code>"
                : t.Filename is null ? "—"
                : "файл: <span dir=\"ltr\">" + E(t.Folder) + E(t.Filename) + "</span>").Append("</td>");
            sb.Append("<td><code>").Append(E(t.Id)).Append("</code></td></tr>");
        }
        sb.Append("</tbody></table>");
    }

    /// <summary>Вторая таблица: карточки пловцов loglig (<c>InboxCardRules</c>). Пусто — таблицы нет.</summary>
    private static void Cards(StringBuilder sb, InboxStatusDto status)
    {
        if (status.Cards.Count == 0) return;
        sb.Append("<h2>Карточки пловцов</h2>");
        sb.Append("<p class=\"sub\">Открой карточку и пришли в отчёте клуб и пол: <code>{\"id\":\"card…\",\"result\":\"found\",\"club\":\"…\",\"gender\":\"…\"}</code>. ")
          .Append("Запасной способ — сохранить страницу (HTML) в папку <span dir=\"ltr\">")
          .Append(E(status.Cards[0].Folder)).Append("</span> под именем из колонки «Файл (запасной)».</p>");
        sb.Append("<table><thead><tr><th>Пловец</th><th>Что выяснить</th><th>Карточка</th><th>Файл (запасной)</th><th>Статус</th></tr></thead><tbody>");
        foreach (var c in status.Cards)
        {
            var again = c.Status == InboxDownloadRules.Statuses.Redownload;
            sb.Append(c.Status == InboxDownloadRules.Statuses.Waiting ? "<tr>" : "<tr class=\"need\">")
              .Append("<td><div class=\"name\" dir=\"auto\">").Append(E(c.Name)).Append("</div>");
            if (c.BirthYear is int year)
                sb.Append("<div class=\"muted\">").Append(year.ToString(CultureInfo.InvariantCulture)).Append("</div>");
            sb.Append("</td><td dir=\"auto\">").Append(E(c.Question)).Append("</td>");
            sb.Append("<td>").Append(Link(c.Url, c.LogligId.ToString(CultureInfo.InvariantCulture))).Append("</td>");
            sb.Append("<td><span dir=\"ltr\">").Append(E(c.Filename)).Append("</span></td>");
            var waiting = c.Status == InboxDownloadRules.Statuses.Waiting;
            sb.Append("<td>").Append(again ? "<span class=\"bad\">файл не подошёл — нужен заново</span>"
                : waiting ? "<span class=\"muted\">ждём</span>" : "<span class=\"bad\">нужна</span>");
            if (c.Check is { } check)
                sb.Append("<div class=\"muted\">").Append(Check(check)).Append("</div>");
            sb.Append("</td></tr>");
        }
        sb.Append("</tbody></table>");
    }

    private static string StartList(InboxCompetitionStatusDto c) => c.StartListState switch
    {
        InboxStatusRules.StartListStates.Have =>
            $"<span class=\"ok\">✓ {c.StartListEntries} заявок</span>"
            + (c.StartListPulledAt is DateTime at ? $"<div class=\"muted\">забор {Local(at)}</div>" : ""),
        InboxStatusRules.StartListStates.Needed => "<span class=\"bad\">нужен</span>"
            + (c.StartListPullStatus is { } s ? $"<div class=\"muted\">последний забор: {E(PullStatus(s))}</div>" : ""),
        _ => "<span class=\"muted\">—</span>",
    };

    private static string Regulation(InboxCompetitionStatusDto c)
    {
        switch (c.RegulationState)
        {
            case InboxStatusRules.RegulationStates.Have:
                var source = c.RegulationSource switch
                {
                    RegulationSources.Pdf => "из PDF",
                    RegulationSources.Loglig => "с loglig",
                    null => null,
                    var s => E(s),
                };
                var at = c.RegulationCheckedAt is DateTime t ? Local(t) : null;
                var note = string.Join(" ", new[] { source, at }.Where(x => x is not null));
                return "<span class=\"ok\">✓ есть</span>"
                    + (note.Length > 0 ? $"<div class=\"muted\">{note}</div>" : "");
            case InboxStatusRules.RegulationStates.Needed:
                return "<span class=\"bad\">нужен</span><div class=\"muted\">PDF <span dir=\"rtl\">תקנון</span></div>";
            default:
                return "<span class=\"muted\">—</span>";
        }
    }

    private static string Protocol(InboxCompetitionStatusDto c)
    {
        var text = c.ProtocolState switch
        {
            InboxStatusRules.ProtocolStates.Have => "<span class=\"ok\">✓ затянут</span>",
            InboxStatusRules.ProtocolStates.Partial => "<span class=\"warn\">⚠ неполный — нужен полный</span>",
            InboxStatusRules.ProtocolStates.Needed => "<span class=\"bad\">нужен</span>",
            InboxStatusRules.ProtocolStates.Today => "<span class=\"warn\">идёт сейчас — когда выложат</span>",
            InboxStatusRules.ProtocolStates.AfterStart => "<span class=\"muted\">ждём после старта</span>",
            InboxStatusRules.ProtocolStates.Cancelled => "<span class=\"muted\">пропало с isr.org.il — отменено?</span>",
            _ => "",
        };
        if (c.EmptySource && c.ProtocolState != InboxStatusRules.ProtocolStates.Have)
            text += "<div class=\"muted\">PDF на isr.org.il пустой</div>";
        return text;
    }

    private static string Needs(InboxCompetitionStatusDto c)
    {
        if (c.Needs.Count == 0)
            return c.Cancelled ? "<span class=\"muted\">—</span>"
                : c.ProtocolState == InboxStatusRules.ProtocolStates.Have ? "<span class=\"ok\">всё есть</span>"
                : "<span class=\"muted\">пока ничего</span>";
        return "<b>" + string.Join(", ", c.Needs.Select(n => n switch
        {
            InboxStatusRules.NeedStartList => "старт-лист",
            InboxStatusRules.NeedRegulation => "регламент",
            InboxStatusRules.NeedProtocol => c.ProtocolState == InboxStatusRules.ProtocolStates.Partial ? "полный протокол" : "протокол",
            _ => E(n),
        })) + "</b>";
    }

    /// <summary>
    /// Колонка «Файлы и статусы» (19.12.2026): то же, что поле <c>files</c> в JSON, — по строке на файл:
    /// ссылка откуда качать (имя — под каким положить в папку) и статус теми же словами, что в JSON.
    /// </summary>
    private static string Files(InboxCompetitionStatusDto c)
    {
        if (c.Files.Count == 0)
            return "<span class=\"muted\">—</span>";
        var sb = new StringBuilder();
        foreach (var (key, f) in c.Files)
        {
            var cls = f.Status switch
            {
                InboxDownloadRules.Statuses.Downloaded => "ok",
                InboxDownloadRules.Statuses.ToDownload or InboxDownloadRules.Statuses.Redownload => "bad",
                _ => "muted",
            };
            sb.Append("<div>").Append(E(key)).Append(" · ")
              .Append(f.Url is null ? E(f.Filename) : Link(f.Url, f.Filename))
              .Append(" · <code class=\"").Append(cls).Append("\">").Append(E(f.Status)).Append("</code>");
            if (!string.IsNullOrEmpty(f.StatusDetails))
                sb.Append(" <span class=\"muted\">").Append(E(f.StatusDetails)).Append("</span>");
            sb.Append("</div>");
            if (f.Rejected is { } rejected)
                sb.Append("<div class=\"bad\">файл в папке не подошёл: ").Append(E(rejected)).Append("</div>");
            if (f.Check is { } check)
                sb.Append("<div class=\"muted\">").Append(Check(check)).Append("</div>");
        }
        return sb.ToString();
    }

    /// <summary>Строка попыток друга: «попыток сегодня 1 из 2 · последняя 19.12 11:17 · следующая 19.12 17:17».</summary>
    private static string Check(InboxCheckDto c)
    {
        var parts = new List<string>
        {
            c.ChecksPerDay > 0
                ? FormattableString.Invariant($"попыток сегодня {c.AttemptsToday} из {c.ChecksPerDay}")
                : "попыток пока не нужно",
        };
        if (c.LastCheckedAt is { } last) parts.Add("последняя " + Local(last.UtcDateTime));
        if (c.NextCheckAt is { } next) parts.Add("следующая " + Local(next.UtcDateTime));
        return string.Join(" · ", parts);
    }

    /// <summary>
    /// Колонка «Ссылки» (17.12.2026): первой строкой — затянуто ли (и ссылка на нашу страницу), дальше регламент,
    /// SL по дням и PDF результатов — открыть и сразу увидеть, есть ли файл на loglig.
    /// </summary>
    private static string Links(InboxCompetitionStatusDto c)
    {
        var site = c.Links.FirstOrDefault(l => l.Kind == InboxLinkRules.Site);
        var sb = new StringBuilder();
        sb.Append(site is not null
            ? $"<div><span class=\"ok\">✓ затянуто</span> · {Link(site.Url, site.Text)}</div>"
            : "<div class=\"muted\">не затянуто</div>");

        var regulation = c.Links.FirstOrDefault(l => l.Kind is InboxLinkRules.Regulation or InboxLinkRules.RegulationPage);
        if (regulation is not null)
            sb.Append("<div>").Append(Link(regulation.Url, regulation.Text)).Append("</div>");

        var sheets = c.Links.Where(l => l.Kind == InboxLinkRules.StartList).ToList();
        if (sheets.Count > 0)
            sb.Append("<div>").Append(string.Join("", sheets.Select(l => Link(l.Url, l.Text)))).Append("</div>");

        var pdf = c.Links.FirstOrDefault(l => l.Kind == InboxLinkRules.ResultsPdf);
        if (pdf is not null)
            sb.Append("<div>").Append(Link(pdf.Url, pdf.Text)).Append("</div>");
        return sb.ToString();
    }

    private static string PullStatus(string s) => s switch
    {
        "empty" => "пусто (посева ещё нет)",
        "error" => "сбой",
        "partial" => "частично",
        "ok" => "ок",
        _ => s,
    };

    private static string Dates(InboxCompetitionStatusDto c) =>
        c.DateStart == c.DateEnd ? Day(c.DateStart) : $"{Day(c.DateStart)} – {Day(c.DateEnd)}";

    private static readonly string[] WeekDays = ["вс", "пн", "вт", "ср", "чт", "пт", "сб"];

    private static string Day(DateOnly d) =>
        $"{WeekDays[(int)d.DayOfWeek]} {d.ToString("dd.MM", CultureInfo.InvariantCulture)}";

    private static string Local(DateTime utc) =>
        IsraelTime.ToLocal(utc).ToString("dd.MM HH:mm", CultureInfo.InvariantCulture);

    private static string Link(string url, string text) =>
        $"<a href=\"{E(url)}\" target=\"_blank\" rel=\"noreferrer noopener\">{E(text)}</a>";

    private static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
}
