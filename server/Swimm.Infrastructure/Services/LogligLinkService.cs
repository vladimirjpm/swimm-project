using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Оркестрация привязки Loglig ID к пловцу (docs/loglig-id-plan.md, шаг 5): автопоиск кандидатов
/// + сверка (ICandidateSearchProvider/ILogligClient/ILogligMatchService) либо ручная привязка
/// админом. Правила см. в задании (docs/tasks/loglig-admin-ui-sonnet.md, «Решения»).
/// </summary>
public class LogligLinkService(
    SwimmDbContext db,
    ICandidateSearchProvider searchProvider,
    ILogligClient logligClient,
    ILogligMatchService matchService,
    ILogger<LogligLinkService> logger,
    IAdminAuditService? audit = null,
    ISettingsService? settings = null) : ILogligLinkService
{
    public async Task<IReadOnlyList<LogligSwimmerRow>> ListAsync(string? query, string? status, int take, CancellationToken ct)
    {
        var q = db.Swimmers.AsNoTracking().AsQueryable();

        if (!string.IsNullOrWhiteSpace(query))
        {
            var needle = query.Trim();
            q = q.Where(s => s.LastName.Contains(needle) || s.FirstName.Contains(needle)
                || s.LastNameEn.Contains(needle) || s.FirstNameEn.Contains(needle));
        }

        q = status switch
        {
            "linked" => q.Where(s => s.LogligId != null),
            "unlinked" => q.Where(s => s.LogligId == null),
            "suggested" => q.Where(s => s.LogligIdStatus == "Suggested"),
            "rejected" => q.Where(s => s.LogligIdStatus == "Rejected"),
            _ => q
        };

        return await q
            .OrderBy(s => s.LastName).ThenBy(s => s.FirstName)
            .Take(take)
            .Select(s => new LogligSwimmerRow(
                s.Id, s.LastName, s.FirstName, s.BirthYear,
                s.Club != null ? s.Club.Name : null,
                s.LogligId, s.LogligIdStatus, s.LogligIdSource, s.LogligIdVerifiedAt))
            .ToListAsync(ct);
    }

    public async Task<LogligLinkResult> FindAndLinkAsync(int swimmerId, CancellationToken ct)
    {
        var swimmer = await db.Swimmers.FindAsync([swimmerId], ct);
        if (swimmer is null)
            return new LogligLinkResult(false, "Пловец не найден", searchProvider.IsConfigured, []);
        if (swimmer.LogligIdStatus == "Verified")
            return new LogligLinkResult(false, "Пловец уже привязан — сначала отвяжите", searchProvider.IsConfigured, []);

        if (!searchProvider.IsConfigured)
            return new LogligLinkResult(false, null, false, []);
        // Кандидатов сверяем по карточкам loglig.com:2053; закрыт — платный поиск Serper впустую (09.12.2026).
        if (settings is not null && !Swimm.Application.Mapping.OutboundPaceRules.Loglig2053Allowed(settings))
            return new LogligLinkResult(false, $"Поиск не запускался: {Swimm.Application.Mapping.OutboundPaceRules.Loglig2053SkippedText(settings)}", true, []);

        var candidateIds = await searchProvider.FindCandidatesAsync(swimmer.LastName, swimmer.FirstName, ct);
        if (candidateIds.Count == 0)
            return new LogligLinkResult(false, null, true, []);

        var localResults = await LoadLocalResultsAsync(swimmerId, ct);
        var clubName = await GetClubNameAsync(swimmer.ClubId, ct);

        var candidates = new List<LogligCandidateInfo>();
        foreach (var logligId in candidateIds)
        {
            var card = await logligClient.GetPlayerCardAsync(logligId, ct: ct);
            if (card is null) continue;

            var report = matchService.Match(card, swimmer.BirthYear, clubName, localResults);
            candidates.Add(new LogligCandidateInfo(
                logligId, card.FullName, card.BirthYear, card.ClubName,
                report.Decision, report.BirthYearMatch, report.ClubNameMatch, report.MatchedResultCount));
        }

        var autoVerify = candidates.Where(c => c.Decision == LogligMatchDecision.AutoVerify).ToList();
        if (autoVerify.Count != 1)
            return new LogligLinkResult(false, null, true, candidates);

        var chosen = autoVerify[0];
        var (linked, error) = await TryLinkAsync(swimmer, chosen.LogligId, "auto", ct);
        return new LogligLinkResult(linked, error, true, linked ? [] : candidates);
    }

    public async Task<LogligLinkResult> SetManualAsync(int swimmerId, int logligId, CancellationToken ct)
    {
        var swimmer = await db.Swimmers.FindAsync([swimmerId], ct);
        if (swimmer is null)
            return new LogligLinkResult(false, "Пловец не найден", searchProvider.IsConfigured, []);
        if (swimmer.LogligIdStatus == "Verified")
            return new LogligLinkResult(false, "Пловец уже привязан — сначала отвяжите", searchProvider.IsConfigured, []);

        var card = await logligClient.GetPlayerCardAsync(logligId, ct: ct);
        if (card is null)
            return new LogligLinkResult(false, $"Карточка loglig #{logligId} недоступна", searchProvider.IsConfigured, []);

        // Сверку возвращаем как информацию — на решение админа она не влияет.
        var localResults = await LoadLocalResultsAsync(swimmerId, ct);
        var clubName = await GetClubNameAsync(swimmer.ClubId, ct);
        var report = matchService.Match(card, swimmer.BirthYear, clubName, localResults);
        var info = new LogligCandidateInfo(
            logligId, card.FullName, card.BirthYear, card.ClubName,
            report.Decision, report.BirthYearMatch, report.ClubNameMatch, report.MatchedResultCount);

        var (linked, error) = await TryLinkAsync(swimmer, logligId, "admin", ct);
        return new LogligLinkResult(linked, error, searchProvider.IsConfigured, linked ? [] : [info]);
    }

    public async Task<bool> UnlinkAsync(int swimmerId, CancellationToken ct)
    {
        var swimmer = await db.Swimmers.FindAsync([swimmerId], ct);
        if (swimmer is null || swimmer.LogligId is null) return false;

        swimmer.LogligId = null;
        swimmer.LogligIdStatus = null;
        swimmer.LogligIdSource = null;
        swimmer.LogligIdSuggestedByUserId = null;
        swimmer.LogligIdSuggestedAt = null;
        swimmer.LogligIdVerifiedAt = null;
        await db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<LogligBatchReport> RunBatchAsync(int take, CancellationToken ct)
    {
        if (take <= 0 || !searchProvider.IsConfigured)
            return new LogligBatchReport(0, 0, 0, 0);
        if (settings is not null && !Swimm.Application.Mapping.OutboundPaceRules.Loglig2053Allowed(settings))
            return new LogligBatchReport(0, 0, 0, 0, Swimm.Application.Mapping.OutboundPaceRules.Loglig2053SkippedText(settings));

        // Кандидаты на прогон: без какого-либо loglig-статуса (Suggested/Rejected не трогаем —
        // ими занимается краудсорс-цикл), с ивритским именем (loglig ищется по ивриту;
        // латиница/хэши только жгли бы квоту) и хотя бы одним личным результатом; сначала — с
        // наибольшим числом результатов (там сверке есть за что зацепиться).
        // Regex.IsMatch Npgsql транслирует в SQL-оператор ~, InMemory-провайдер тестов
        // исполняет в памяти.
        var targets = await db.Swimmers.AsNoTracking()
            .Where(s => s.LogligIdStatus == null && s.LogligId == null)
            .Where(s => Regex.IsMatch(s.LastName, "[א-ת]") || Regex.IsMatch(s.FirstName, "[א-ת]"))
            .Select(s => new
            {
                s.Id,
                ResultCount = db.Results.Count(r => r.SwimmerId == s.Id && r.RelayId == null),
            })
            .Where(x => x.ResultCount > 0)
            .OrderByDescending(x => x.ResultCount)
            .Take(take)
            .ToListAsync(ct);

        int linked = 0, withCandidates = 0, nothingFound = 0;
        foreach (var target in targets)
        {
            ct.ThrowIfCancellationRequested();
            var result = await FindAndLinkAsync(target.Id, ct);
            if (result.Linked) linked++;
            else if (result.Candidates.Count > 0) withCandidates++;
            else nothingFound++;
        }

        logger.LogInformation(
            "Loglig batch: обработано {Processed}, привязано {Linked}, с кандидатами {WithCandidates}, впустую {NothingFound}",
            targets.Count, linked, withCandidates, nothingFound);
        return new LogligBatchReport(targets.Count, linked, withCandidates, nothingFound);
    }

    public async Task<LogligRowPlayerLinkReport> LinkFromRowPlayersAsync(
        IReadOnlyCollection<int>? swimmerIds, bool apply, CancellationToken ct)
    {
        var scope = db.Swimmers.AsNoTracking().Where(s => s.LogligId == null);
        if (swimmerIds is not null)
        {
            var ids = swimmerIds.Distinct().ToList();
            scope = scope.Where(s => ids.Contains(s.Id));
        }

        var swimmers = await scope
            .Where(s => db.Results.Any(r => r.SwimmerId == s.Id && r.RelayId == null && r.LogligPlayerId != null))
            // Старшая карточка первой: две карточки одного игрока — id получает старшая, младшая уходит в
            // «уже у карточки» и затем в склейку по игроку (Р137), где остаётся привязанная.
            .OrderBy(s => s.Id)
            .Select(s => new { s.Id, s.FirstName, s.LastName, s.BirthYear })
            .ToListAsync(ct);
        if (swimmers.Count == 0) return new(0, 0, 0, 0, 0, 0, [], []);

        var found = swimmers.Select(s => s.Id).ToList();
        var players = new Dictionary<int, List<int>>();
        foreach (var chunk in found.Chunk(1000))
        {
            var pairs = await db.Results.AsNoTracking()
                .Where(r => chunk.Contains(r.SwimmerId) && r.RelayId == null && r.LogligPlayerId != null)
                .Select(r => new { r.SwimmerId, Player = r.LogligPlayerId!.Value })
                .Distinct()
                .ToListAsync(ct);
            foreach (var p in pairs)
                (players.TryGetValue(p.SwimmerId, out var l) ? l : players[p.SwimmerId] = []).Add(p.Player);
        }

        var playerIds = players.Values.Where(l => l.Count == 1).Select(l => l[0]).Distinct().ToList();
        var names = new Dictionary<int, RowPlayerLinkPlayer>();
        foreach (var chunk in playerIds.Chunk(1000))
            foreach (var p in await db.LogligPlayers.AsNoTracking().Where(p => chunk.Contains(p.LogligId))
                         .Select(p => new { p.LogligId, p.FullName, p.BirthYear }).ToListAsync(ct))
                names[p.LogligId] = new(LogligClient.NameTokens(p.FullName ?? ""), p.BirthYear);

        int linked = 0, two = 0, mismatch = 0, unknown = 0, taken = 0;
        var linkedIds = new List<int>();
        var notes = new List<string>();
        foreach (var s in swimmers)
        {
            ct.ThrowIfCancellationRequested();
            var subject = new RowPlayerLinkSwimmer(s.Id, null, LogligClient.NameTokens($"{s.FirstName} {s.LastName}"),
                s.BirthYear, players.TryGetValue(s.Id, out var l) ? l : []);
            var (verdict, logligId) = LogligRowPlayerLinkRule.Decide(subject, id => names.GetValueOrDefault(id));
            var who = $"#{s.Id} {s.FirstName} {s.LastName} ({s.BirthYear})";
            switch (verdict)
            {
                case RowPlayerLinkVerdict.TwoPlayers:
                    two++;
                    notes.Add($"{who}: у строк игроки {string.Join(", ", subject.RowPlayerIds.Order())} — дубль игрока на loglig или слитая карточка");
                    continue;
                case RowPlayerLinkVerdict.PlayerUnknown:
                    unknown++;
                    continue;
                case RowPlayerLinkVerdict.YearMismatch or RowPlayerLinkVerdict.NameMismatch:
                    mismatch++;
                    var p = names.GetValueOrDefault(subject.RowPlayerIds.First());
                    notes.Add($"{who} → игрок {subject.RowPlayerIds.First()}: {(verdict == RowPlayerLinkVerdict.YearMismatch ? "год" : "имя")} не сошлись" +
                              (p is null ? "" : $" (на loglig: {string.Join(' ', p.NameTokens)}, {p.BirthYear?.ToString() ?? "год не напечатан"})"));
                    continue;
                case not RowPlayerLinkVerdict.Link:
                    continue;
            }

            var id = logligId!.Value;
            var holder = await db.Swimmers.AsNoTracking()
                .Where(x => x.LogligId == id && x.Id != s.Id)
                .Select(x => new { x.Id, x.FirstName, x.LastName, x.LogligIdStatus })
                .FirstOrDefaultAsync(ct);
            if (holder is not null && holder.LogligIdStatus != "Rejected")
            {
                taken++;
                notes.Add($"{who} → игрок {id}: уже у карточки #{holder.Id} {holder.FirstName} {holder.LastName} — похоже на дубль пловца");
                continue;
            }

            if (!apply)
            {
                linked++;
                linkedIds.Add(s.Id);
                continue;
            }

            var swimmer = await db.Swimmers.FirstAsync(x => x.Id == s.Id, ct);
            // Между выборкой и записью карточку мог привязать человек — его решение не перебиваем.
            if (swimmer.LogligId is not null) continue;
            var (ok, error) = await TryLinkAsync(swimmer, id, LogligRowPlayerLinkRule.Source, ct);
            if (!ok)
            {
                taken++;
                notes.Add($"{who} → игрок {id}: {error}");
                continue;
            }

            linked++;
            linkedIds.Add(s.Id);
            if (audit is not null)
                await audit.LogAsync(LogligRowPlayerLinkRule.AuditAction, "Swimmer", s.Id.ToString(),
                    $"loglig-id {id} привязан по игроку у строк протокола: имя и год совпали",
                    new { SwimmerId = s.Id, LogligId = id, Source = LogligRowPlayerLinkRule.Source }, ct);
        }

        return new(swimmers.Count, linked, two, mismatch, unknown, taken, linkedIds, notes);
    }

    /// <summary>Сохраняет привязку с проверкой занятости LogligId (AnyAsync + перехват гонки на SaveChanges).</summary>
    private async Task<(bool Linked, string? Error)> TryLinkAsync(
        Swimm.Domain.Entities.Swimmer swimmer, int logligId, string source, CancellationToken ct)
    {
        var holder = await db.Swimmers
            .Where(s => s.LogligId == logligId && s.Id != swimmer.Id)
            .FirstOrDefaultAsync(ct);
        if (holder is not null)
        {
            // Rejected-держатель — ошибочное отклонённое предложение (шаг 6), уникальный индекс
            // один на колонку: освобождаем слот, легитимная привязка важнее анти-спам-метки.
            if (holder.LogligIdStatus != "Rejected")
                return (false, $"loglig ID {logligId} уже привязан к пловцу {holder.LastName} {holder.FirstName} #{holder.Id}");

            holder.LogligId = null;
            holder.LogligIdStatus = null;
            holder.LogligIdSource = null;
            holder.LogligIdSuggestedByUserId = null;
            holder.LogligIdSuggestedAt = null;
            holder.LogligIdVerifiedAt = null;
        }

        swimmer.LogligId = logligId;
        swimmer.LogligIdStatus = "Verified";
        swimmer.LogligIdSource = source;
        swimmer.LogligIdVerifiedAt = DateTime.UtcNow;

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException)
        {
            // Гонка: кто-то занял этот logligId между проверкой и сохранением.
            var raceHolder = await db.Swimmers.AsNoTracking()
                .Where(s => s.LogligId == logligId && s.Id != swimmer.Id)
                .Select(s => new { s.Id, Name = s.LastName + " " + s.FirstName })
                .FirstOrDefaultAsync(ct);
            swimmer.LogligId = null;
            swimmer.LogligIdStatus = null;
            swimmer.LogligIdSource = null;
            swimmer.LogligIdVerifiedAt = null;
            db.Entry(swimmer).State = EntityState.Unchanged;
            return (false, raceHolder is not null
                ? $"loglig ID {logligId} уже привязан к пловцу {raceHolder.Name} #{raceHolder.Id}"
                : "Не удалось сохранить привязку (конфликт)");
        }

        logger.LogWarning(
            "Admin loglig link: swimmer #{SwimmerId} ← loglig #{LogligId}, source={Source}",
            swimmer.Id, logligId, source);
        return (true, null);
    }

    private async Task<string?> GetClubNameAsync(int? clubId, CancellationToken ct)
    {
        if (clubId is null) return null;
        return await db.Clubs.AsNoTracking().Where(c => c.Id == clubId).Select(c => c.Name).FirstOrDefaultAsync(ct);
    }

    /// <summary>Наши результаты пловца для сверки: без эстафет (RelayId != null), join Style.</summary>
    private async Task<IReadOnlyList<LocalResultKey>> LoadLocalResultsAsync(int swimmerId, CancellationToken ct)
        => await db.Results.AsNoTracking()
            .Where(r => r.SwimmerId == swimmerId && r.RelayId == null)
            .Select(r => new LocalResultKey(r.CompetitionDate, r.Distance, r.Style.Name, r.TimeMillisecond))
            .ToListAsync(ct);
}
