using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Письма results-auto Владу (П6). Тексты — <see cref="ResultsAutoMail"/> (чистые), здесь только
/// адресаты, данные и отправка. Адресаты: <see cref="ResultsAutoMailRules.RecipientsKey"/> в
/// Admin/Settings; пусто — все активные пользователи с ролью Admin (на проде это Влад).
/// Сбой отправки не бросает: письмо — уведомление, а не часть импорта.
/// </summary>
public sealed class ResultsAutoMailer(
    SwimmDbContext db,
    IEmailSender email,
    ISettingsService settings,
    IResultsAutoWaitingQuery waiting,
    IConfiguration configuration,
    ILogger<ResultsAutoMailer> logger) : IResultsAutoMailer
{
    /// <summary>Сайт для ссылок в письме, если <c>PublicSite:BaseUrl</c> не задан (на проде — так).</summary>
    public const string DefaultSiteBase = "https://swimhub.co.il";

    private string SiteBase =>
        (string.IsNullOrWhiteSpace(configuration["PublicSite:BaseUrl"]) ? DefaultSiteBase : configuration["PublicSite:BaseUrl"]!)
        .TrimEnd('/');

    public async Task<bool> SendImportAlertAsync(ResultsAutoRowOutcome row, CancellationToken ct = default)
    {
        var (subject, html) = ResultsAutoMail.Alert(row, SiteBase);
        return await SendAsync(subject, html, ct) > 0;
    }

    public async Task<ResultsAutoDigestReport> SendDigestAsync(DateTime sinceUtc, DateTime nowUtc, CancellationToken ct = default)
    {
        var autoVerdicts = new[] { ResultsAutoVerdicts.Imported, ResultsAutoVerdicts.ImportMismatch, ResultsAutoVerdicts.ImportFailed };
        var auto = await db.DiscoveredCompetitions.AsNoTracking()
            .Where(d => d.AutoPullVerdict != null && autoVerdicts.Contains(d.AutoPullVerdict)
                        && d.AutoPullCheckedAt >= sinceUtc)
            .OrderBy(d => d.AutoPullCheckedAt)
            .Select(d => new ResultsAutoMailRow(
                d.Id, d.OrgCompId, d.Name, d.DateEnd, d.AutoPullVerdict!, d.AutoPullBlockedReason, d.AutoPullCheckedAt,
                db.Competitions.Where(c => c.OrgCompId == d.OrgCompId).OrderBy(c => c.Id).Select(c => (int?)c.Id).FirstOrDefault(),
                d.AutoPullPoolType))
            .ToListAsync(ct);

        // «Импорт не удался» уже в своём разделе — во «ждут тебя» второй раз не повторяем.
        var failedIds = auto.Where(a => a.Verdict == ResultsAutoVerdicts.ImportFailed).Select(a => a.DiscoveredId).ToHashSet();
        var waitingRows = (await waiting.ListAsync(nowUtc, ct))
            .Where(w => !(w.Verdict == ResultsAutoVerdicts.ImportFailed && failedIds.Contains(w.Id)))
            .ToList();

        var imported = auto.Count(a => a.Verdict != ResultsAutoVerdicts.ImportFailed);
        var problems = auto.Count(a => a.Verdict != ResultsAutoVerdicts.Imported);
        var mail = ResultsAutoMail.Digest(auto, waitingRows, sinceUtc, nowUtc, SiteBase);
        if (mail is not { } m)
            return new ResultsAutoDigestReport(false, 0, 0, 0, 0, "нечего сообщать: ничего не затянуто, никто не ждёт");

        var sent = await SendAsync(m.Subject, m.Html, ct);
        return sent > 0
            ? new ResultsAutoDigestReport(true, sent, imported, problems, waitingRows.Count)
            : new ResultsAutoDigestReport(false, 0, imported, problems, waitingRows.Count,
                "адресатов нет или отправка не удалась (см. лог и блок «Почта» в /Admin/Settings)", Failed: true);
    }

    /// <summary>Отправить всем адресатам; вернуть, скольким ушло.</summary>
    private async Task<int> SendAsync(string subject, string html, CancellationToken ct)
    {
        var to = await RecipientsAsync(ct);
        if (to.Count == 0)
        {
            logger.LogWarning("results-auto: письмо «{Subject}» некому отправить — нет {Key} и активных администраторов",
                subject, ResultsAutoMailRules.RecipientsKey);
            return 0;
        }

        var sent = 0;
        foreach (var address in to)
        {
            try
            {
                await email.SendAsync(address, subject, html, ct);
                sent++;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "results-auto: письмо «{Subject}» не ушло", subject);
            }
        }
        return sent;
    }

    private async Task<IReadOnlyList<string>> RecipientsAsync(CancellationToken ct)
    {
        var configured = ResultsAutoMailRules.ParseRecipients(settings.Get(ResultsAutoMailRules.RecipientsKey)?.Value);
        if (configured.Count > 0) return configured;

        return await db.AppUserRoles.AsNoTracking()
            .Where(ur => ur.Role.Name == "Admin" && ur.User.IsActive && ur.User.Email != "")
            .Select(ur => ur.User.Email)
            .Distinct()
            .OrderBy(e => e)
            .ToListAsync(ct);
    }
}
