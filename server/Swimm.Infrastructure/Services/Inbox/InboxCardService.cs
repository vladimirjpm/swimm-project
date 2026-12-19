using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.Inbox;

/// <summary>
/// Секция <c>cards</c> «что качать» (Влад, 19.12.2026). Кандидаты смены клуба без ответа loglig (вердикта нет или
/// «карточка не открылась») с подтверждённым loglig-id — по ним просим карточку. Карточку, уже лежащую в папке,
/// разбираем тем же парсером, что читает её с loglig, и отдаём штатной сверке клуба
/// (<see cref="ISwimmerClubLogligCheckService.ApplyCardAsync"/>): дальше всё как при ответе самого loglig.
///
/// Файл друга — не loglig: перед сверкой проверяем, что карточка того же человека (имя и год рождения).
/// </summary>
public sealed class InboxCardService(
    SwimmDbContext db,
    ILogligClient loglig,
    ISwimmerClubLogligCheckService clubCheck,
    IInboxBlobStore store,
    ILogger<InboxCardService> log) : IInboxCardService
{
    /// <summary>Версии файлов (путь → ETag), которые прочитаны и не подошли: второй раз не читаем.</summary>
    private static readonly ConcurrentDictionary<string, string> Rejected = new();

    private sealed record Row(int SwimmerId, int LogligId, string Name, int BirthYear, int? FromClubId, int ToClubId, DateOnly LastSwimDate);

    public async Task<IReadOnlyList<InboxCardDto>> GetCardsAsync(IReadOnlyList<InboxBlob>? blobs, DateOnly today, DateTime nowUtc, CancellationToken ct = default)
    {
        var rows = await LoadAsync(ct);
        if (rows.Count == 0) return [];

        var files = new Dictionary<int, InboxBlob>();
        foreach (var blob in blobs ?? [])
            if (blob.Size is > 0 and <= InboxCardRules.MaxSizeBytes && InboxCardRules.LogligIdOf(blob.Path) is int id)
                files[id] = blob;

        // Разбор лежащих в папке: ответ получен — кандидат уходит из списка (вердикт уже не «ждём карточку»).
        var answered = new HashSet<int>();
        var parsed = 0;
        foreach (var row in rows)
        {
            if (parsed >= InboxCardRules.MaxParsePerRequest) break;
            if (!files.TryGetValue(row.LogligId, out var blob)) continue;
            if (Rejected.TryGetValue(blob.Path, out var etag) && etag == blob.ETag) continue;
            parsed++;
            if (await TryApplyAsync(row, blob, ct)) answered.Add(row.SwimmerId);
            else Rejected[blob.Path] = blob.ETag;
        }

        var clubIds = rows.SelectMany(r => new[] { r.FromClubId, r.ToClubId }).OfType<int>().Distinct().ToList();
        var clubs = await db.Clubs.AsNoTracking().Where(c => clubIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);

        var attempts = await AttemptsAsync(blobs, ct);
        // Журнал отчётов друга главнее счётчиков из links.json (прежний способ).
        var journalFrom = nowUtc.AddDays(-2);
        var journal = (await db.InboxAttempts.AsNoTracking()
                .Where(a => a.AttemptedAt >= journalFrom && a.TaskId.StartsWith("card"))
                .Select(a => new { a.TaskId, a.AttemptedAt })
                .ToListAsync(ct))
            .ToLookup(a => a.TaskId, a => a.AttemptedAt);

        return rows.Where(r => !answered.Contains(r.SwimmerId))
            .Take(InboxCardRules.MaxCards)
            .Select(r =>
            {
                // Попытки друга (ISR/_cards/links.json): карточку одного пловца просим не чаще раза в день.
                var check = InboxAttemptRules.Build(InboxAttemptRules.CardChecksPerDay, InboxTaskRules.Attempts(journal[InboxTaskRules.CardId(r.LogligId)]) ?? attempts.GetValueOrDefault(r.LogligId), today);
                // Файл лежит, но не подошёл (не карточка, чужая, без клуба) — нужен заново.
                var status = files.ContainsKey(r.LogligId) ? InboxDownloadRules.Statuses.Redownload
                    : InboxAttemptRules.Due(check, nowUtc) ? InboxDownloadRules.Statuses.ToDownload
                    : InboxDownloadRules.Statuses.Waiting;
                return new InboxCardDto(
                r.LogligId, r.Name, r.BirthYear > 0 ? r.BirthYear : null, InboxCardRules.ReasonClub,
                InboxCardRules.ClubQuestion(r.FromClubId is int f ? clubs.GetValueOrDefault(f) : null,
                    clubs.GetValueOrDefault(r.ToClubId) ?? "?"),
                loglig.BuildPublicProfileUrl(r.LogligId),
                InboxCardRules.FileName(r.LogligId),
                InboxStatusRules.Container + "/" + InboxCardRules.Folder,
                status, check);
            })
            .ToList();
    }

    public async Task<string?> ApplyReportAsync(int logligId, string club, string? gender, CancellationToken ct = default)
    {
        var row = (await LoadAsync(ct)).FirstOrDefault(r => r.LogligId == logligId);
        if (row is null) return null;
        // Имени и года друг не присылает: карточку он открыл по нашей ссылке с loglig-id, сверять не с чем.
        var code = gender?.Trim().ToLowerInvariant() switch
        {
            "נקבה" or "f" or "female" => "F",
            "זכר" or "m" or "male" => "M",
            _ => null,
        };
        var verdict = await clubCheck.ApplyCardAsync(row.SwimmerId, new LogligPlayerCard("", null, code, club.Trim(), []), ct);
        log.LogInformation("«Что качать»: отчёт по карточке {LogligId} (клуб «{Club}») → вердикт {Verdict}",
            logligId, club, verdict?.Verdict ?? "кандидата уже нет");
        return verdict?.Verdict;
    }

    /// <summary>Счётчики попыток по карточкам из <c>ISR/_cards/links.json</c>; файла нет или не читается — пусто.</summary>
    private async Task<IReadOnlyDictionary<int, InboxAttempts>> AttemptsAsync(IReadOnlyList<InboxBlob>? blobs, CancellationToken ct)
    {
        var path = InboxCardRules.Folder + InboxPathRules.LinksFile;
        var blob = blobs?.FirstOrDefault(b => string.Equals(b.Path, path, StringComparison.OrdinalIgnoreCase));
        if (blob is null || blob.Size is <= 0 or > InboxCardRules.MaxSizeBytes) return new Dictionary<int, InboxAttempts>();
        try
        {
            return InboxLinksFileRules.CardAttempts(await InboxLinksReader.ReadAsync(store, blob, ct));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "«Что качать»: {Path} прочитать не удалось — попытки по карточкам не учтены", path);
            return new Dictionary<int, InboxAttempts>();
        }
    }

    /// <summary>Кандидаты, которым нужен ответ loglig, свежий заплыв первым; только с подтверждённым loglig-id.</summary>
    private async Task<List<Row>> LoadAsync(CancellationToken ct)
    {
        var candidates = await db.SwimmerClubCandidates.AsNoTracking()
            .Where(c => c.Verdict == null || c.Verdict == SwimmerClubLogligVerdicts.Unavailable)
            .OrderByDescending(c => c.LastSwimDate).ThenBy(c => c.SwimmerId)
            .Select(c => new { c.SwimmerId, c.FromClubId, c.ToClubId, c.LastSwimDate })
            .ToListAsync(ct);
        if (candidates.Count == 0) return [];

        var ids = candidates.Select(c => c.SwimmerId).ToList();
        var swimmers = await SwimmerClubRefreshService.VerifiedLogligIds(db.Swimmers.AsNoTracking())
            .Where(s => ids.Contains(s.Id))
            .Select(s => new { s.Id, LogligId = s.LogligId!.Value, s.FirstName, s.LastName, s.FirstNameEn, s.LastNameEn, s.BirthYear })
            .ToDictionaryAsync(s => s.Id, ct);

        var rows = new List<Row>();
        foreach (var c in candidates)
        {
            if (!swimmers.TryGetValue(c.SwimmerId, out var s)) continue;
            // Имя — ивритское, английское только фоллбеком (правило витрины).
            var name = $"{s.FirstName} {s.LastName}".Trim();
            if (name.Length == 0) name = $"{s.FirstNameEn} {s.LastNameEn}".Trim();
            rows.Add(new Row(c.SwimmerId, s.LogligId, name, s.BirthYear, c.FromClubId, c.ToClubId, c.LastSwimDate));
        }
        return rows;
    }

    /// <summary>true — карточка разобрана, человек тот же, сверка дала ответ (кандидат больше не ждёт карточку).</summary>
    private async Task<bool> TryApplyAsync(Row row, InboxBlob blob, CancellationToken ct)
    {
        try
        {
            string html;
            await using (var stream = await store.OpenReadAsync(blob.Path, ct))
            using (var reader = new StreamReader(stream))
                html = await reader.ReadToEndAsync(ct);

            var card = LogligClient.ParseCard(html);
            if (card is null)
            {
                log.LogWarning("«Что качать»: {Path} — не карточка loglig", blob.Path);
                return false;
            }
            if (!SamePerson(row, card))
            {
                log.LogWarning("«Что качать»: {Path} — карточка другого человека ({Card}, {Year}), ждали {Name}, {BirthYear}",
                    blob.Path, card.FullName, card.BirthYear, row.Name, row.BirthYear);
                return false;
            }

            var verdict = await clubCheck.ApplyCardAsync(row.SwimmerId, card, ct);
            log.LogInformation("«Что качать»: карточка {Path} → вердикт {Verdict}", blob.Path, verdict?.Verdict ?? "кандидата уже нет");
            return verdict is null || verdict.Verdict != SwimmerClubLogligVerdicts.Unavailable;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "«Что качать»: карточку {Path} разобрать не удалось", blob.Path);
            return false;
        }
    }

    /// <summary>Тот же человек: год рождения не расходится и в имени есть общее слово.</summary>
    private static bool SamePerson(Row row, LogligPlayerCard card)
    {
        if (row.BirthYear > 0 && card.BirthYear is int year && year != row.BirthYear) return false;
        var ours = LogligClient.NameTokens(row.Name);
        return LogligClient.NameTokens(card.FullName).Any(ours.Contains);
    }
}
