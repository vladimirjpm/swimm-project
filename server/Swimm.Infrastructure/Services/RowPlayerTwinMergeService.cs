using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// <see cref="IRowPlayerTwinMergeService"/>: находит карточки без loglig-id, у строк которых игрок loglig уже
/// привязан к другой карточке, судит правилом <see cref="RowPlayerTwinRule"/>, затем пара за парой — пробный
/// прогон штатной склейки и запись только без конфликтов. Аудит на каждую склейку. Сбой не должен ронять шаг
/// игроков — вызывающий держит try/catch.
/// </summary>
public sealed class RowPlayerTwinMergeService(
    SwimmDbContext db, ISwimmerMergeService merge, IAdminAuditService audit, ISettingsService settings,
    ILogger<RowPlayerTwinMergeService> logger) : IRowPlayerTwinMergeService
{
    private sealed record Card(int Id, string Name, RowPlayerTwinCard Twin);

    public async Task<RowPlayerTwinMergeReport> MergeAsync(
        IReadOnlyCollection<int>? playerIds, bool apply, CancellationToken ct = default)
    {
        if (apply && !settings.GetValue(RowPlayerTwinRule.SettingKey, true)) return RowPlayerTwinMergeReport.Empty;
        var players = playerIds?.Distinct().ToList();
        if (players is { Count: 0 }) return RowPlayerTwinMergeReport.Empty;

        // Кандидаты в дубли: карточки без loglig-id, чьи строки несут игрока, уже привязанного к другой карточке.
        var personal = db.Results.AsNoTracking().Where(r => r.RelayId == null && r.LogligPlayerId != null);
        if (players is not null) personal = personal.Where(r => players.Contains(r.LogligPlayerId!.Value));
        var candidateIds = await personal
            .Where(r => r.Swimmer.LogligId == null
                        && db.Swimmers.Any(h => h.LogligId == r.LogligPlayerId && h.Id != r.SwimmerId))
            .Select(r => r.SwimmerId).Distinct().ToListAsync(ct);
        if (candidateIds.Count == 0) return RowPlayerTwinMergeReport.Empty;

        var duplicates = await LoadCardsAsync(candidateIds, ct);
        var playerOf = duplicates.Values.Where(c => c.Twin.RowPlayerIds.Count == 1)
            .ToDictionary(c => c.Id, c => c.Twin.RowPlayerIds.First());
        var wanted = playerOf.Values.Distinct().ToList();
        var holderIds = await db.Swimmers.AsNoTracking().Where(s => s.LogligId != null && wanted.Contains(s.LogligId.Value))
            .Select(s => s.Id).ToListAsync(ct);
        var holders = (await LoadCardsAsync(holderIds, ct)).Values.ToDictionary(c => c.Twin.LogligId!.Value);
        var names = await db.LogligPlayers.AsNoTracking().Where(p => wanted.Contains(p.LogligId))
            .Select(p => new { p.LogligId, p.FullName }).ToDictionaryAsync(p => p.LogligId, p => p.FullName ?? "", ct);

        var pairs = new List<(Card Dup, Card Keep, int Player)>();
        var skipped = new List<string>();
        foreach (var dup in duplicates.Values.OrderBy(c => c.Id))
        {
            if (!playerOf.TryGetValue(dup.Id, out var player))
            {
                skipped.Add($"#{dup.Id} {dup.Name}: у строк игроки {string.Join(", ", dup.Twin.RowPlayerIds.Order())} — решает человек");
                continue;
            }
            if (!holders.TryGetValue(player, out var keep)) continue; // держатель тем временем исчез
            var verdict = RowPlayerTwinRule.Decide(dup.Twin, keep.Twin,
                LogligClient.NameTokens(names.GetValueOrDefault(player) ?? ""));
            if (verdict.Merge) pairs.Add((dup, keep, player));
            else skipped.Add($"#{keep.Id} {keep.Name} ← #{dup.Id} {dup.Name} (игрок {player}): {verdict.Reason}");
        }

        var merged = new List<string>();
        foreach (var (dup, keep, player) in pairs)
        {
            var line = $"#{keep.Id} {keep.Name} ← #{dup.Id} {dup.Name} (игрок {player})";
            // По паре за вызов: склейка не принимает карточку в двух парах, а два дубля одного держателя — норма.
            var dry = (await merge.MergeAsync([new SwimmerMergePair(keep.Id, dup.Id)], dryRun: true, ct)).Pairs[0];
            if (dry.Status != "dry-run" || dry.Conflicts.Count > 0)
            {
                skipped.Add($"{line}: {string.Join("; ", dry.Conflicts.DefaultIfEmpty(dry.Status))}");
                continue;
            }
            if (!apply)
            {
                merged.Add(line);
                continue;
            }

            var done = (await merge.MergeAsync([new SwimmerMergePair(keep.Id, dup.Id)], dryRun: false, ct)).Pairs[0];
            if (done.Status != "merged")
            {
                skipped.Add($"{line}: {done.Status} {string.Join("; ", done.Conflicts)}");
                continue;
            }
            merged.Add(line);
            await audit.LogAsync(RowPlayerTwinRule.AuditAction, "Swimmer", keep.Id.ToString(),
                $"Склеен дубль по игроку loglig: {line} — у строк дубля тот же игрок, что loglig-id карточки",
                new { CanonicalId = keep.Id, DuplicateId = dup.Id, LogligPlayerId = player, done.Actions },
                CancellationToken.None);
        }

        if (apply && merged.Count > 0)
            logger.LogInformation("Склейка дублей по игроку loglig: {Merged}", string.Join(", ", merged));
        return new(merged, skipped);
    }

    /// <summary>Карточки с токенами имени (иврит + английский) и игроками их личных строк.</summary>
    private async Task<Dictionary<int, Card>> LoadCardsAsync(List<int> ids, CancellationToken ct)
    {
        var cards = new Dictionary<int, Card>();
        foreach (var chunk in ids.Chunk(1000))
        {
            var swimmers = await db.Swimmers.AsNoTracking().Where(s => chunk.Contains(s.Id))
                .Select(s => new { s.Id, s.FirstName, s.LastName, s.FirstNameEn, s.LastNameEn, s.BirthYear, s.Gender, s.LogligId, s.LogligIdStatus })
                .ToListAsync(ct);
            var rowPlayers = (await db.Results.AsNoTracking()
                    .Where(r => chunk.Contains(r.SwimmerId) && r.RelayId == null && r.LogligPlayerId != null)
                    .Select(r => new { r.SwimmerId, Player = r.LogligPlayerId!.Value }).Distinct().ToListAsync(ct))
                .GroupBy(x => x.SwimmerId).ToDictionary(g => g.Key, g => (IReadOnlyCollection<int>)g.Select(x => x.Player).ToList());
            foreach (var s in swimmers)
            {
                var he = $"{s.FirstName} {s.LastName}".Trim();
                var en = $"{s.FirstNameEn} {s.LastNameEn}".Trim();
                var tokens = LogligClient.NameTokens(he).Concat(LogligClient.NameTokens(en)).Distinct().ToList();
                cards[s.Id] = new Card(s.Id, he.Length > 0 ? he : en.Length > 0 ? en : "(без имени)",
                    new RowPlayerTwinCard(s.Id, s.LogligId, s.LogligIdStatus, tokens, s.BirthYear, s.Gender,
                        rowPlayers.GetValueOrDefault(s.Id) ?? []));
            }
        }
        return cards;
    }
}
