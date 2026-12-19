using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Сверка кандидатов на смену клуба с карточкой loglig.com (Р98, §6 docs/plans/swimmer-club-change-plan.md).
/// Вердикт — чистое <see cref="SwimmerClubLogligRule"/>; здесь сеть, кэш и запись.
///
/// • Сеть последовательно, не чаще <see cref="DefaultRequestGap"/> между запросами (~1 в секунду):
///   loglig — сайт федерации, долбить его параллельно незачем; ~330 кандидатов ≈ 6 минут.
/// • Кэш ответа на сутки — в самом кандидате (<c>LogligClubName</c>, <c>CheckedAt</c>): суточный
///   прогон и повторный импорт в те же сутки в loglig не ходят, только пересчитывают вердикт.
///   Кроме того, каждый удачный ответ пишется в общее место <c>Sys_SwimmerLogligClubs</c> (Р112),
///   и оттуда же берётся как кэш: кнопка «Проверить в loglig» на /Admin/Clubs и эта сверка не
///   открывают одну карточку дважды за сутки. Dry-run общее место только читает.
/// • Подтверждённая смена (<c>confirmed</c>) → <c>Swimmers.ClubId</c> + журнал (источник
///   <c>loglig</c>), кандидат удаляется. Перед записью карточка перечитывается: закреплённую
///   (<c>ClubLocked</c>) или поправленную за это время не трогаем.
/// • Остальные вердикты кандидата не трогают — он ждёт со своей причиной (дашборд).
///
/// Запись карточки — обычным SaveChanges по отслеживаемой сущности: перехватчик кэша сам сбросит
/// <c>row:Swimmers:{id}</c> и оба клуба, как и при прежней прямой смене (Ф1).
/// </summary>
public sealed class SwimmerClubLogligCheckService(
    SwimmDbContext db,
    ILogligClient loglig,
    ILogger<SwimmerClubLogligCheckService> logger,
    TimeSpan? requestGap = null,
    ISettingsService? settings = null) : ISwimmerClubLogligCheckService
{
    /// <summary>Пауза между запросами к loglig (решение §6.2: ~1 запрос в секунду).</summary>
    public static readonly TimeSpan DefaultRequestGap = TimeSpan.FromSeconds(1);

    private readonly TimeSpan _gap = requestGap ?? DefaultRequestGap;
    private DateTime? _lastRequestAt;

    private sealed record Item(int SwimmerId, int? FromClubId, int ToClubId, DateOnly LastSwimDate, SwimmerClubCandidate? Stored);

    public async Task<SwimmerClubCheckReport> CheckPendingAsync(
        SwimmerClubCheckScope scope, CancellationToken ct = default, int? maxRequests = null)
    {
        var query = db.SwimmerClubCandidates.AsQueryable();
        if (scope == SwimmerClubCheckScope.Unchecked) query = query.Where(c => c.Verdict == null);
        // Этап 3: повторная сверка — уже сверённые старше SwimmerClubRepeatRules.RecheckAfterDays, старейшая сверка первой.
        var cutoff = SwimmerClubRepeatRules.Cutoff(DateTime.UtcNow);
        if (scope == SwimmerClubCheckScope.Repeat)
            query = query.Where(c => c.Verdict != null && c.CheckedAt != null && c.CheckedAt <= cutoff);
        // Ночь (этап 2б, решение 2б-6): при 2 карточках в сутки старые кандидаты первыми — иначе не дождутся никогда.
        var ordered = scope == SwimmerClubCheckScope.Repeat
            // По UpdatedAt, а не CheckedAt: карточка, которая не открылась, CheckedAt не двигает, а UpdatedAt — да;
            // иначе один и тот же кандидат каждую ночь занимал бы лимит первым.
            ? query.OrderBy(c => c.UpdatedAt).ThenBy(c => c.CheckedAt).ThenBy(c => c.SwimmerId)
            : maxRequests is null
            ? query.OrderByDescending(c => c.LastSwimDate).ThenBy(c => c.SwimmerId)
            : query.OrderBy(c => c.CreatedAt).ThenBy(c => c.SwimmerId);
        var candidates = await ordered.ToListAsync(ct);
        var items = candidates.Select(c => new Item(c.SwimmerId, c.FromClubId, c.ToClubId, c.LastSwimDate, c)).ToList();
        return await RunAsync(items, apply: true, ignoreCache: false, progress: null, ct, maxRequests);
    }

    public async Task<SwimmerClubVerdictDto?> CheckSwimmerAsync(int swimmerId, CancellationToken ct = default)
    {
        var c = await db.SwimmerClubCandidates.FirstOrDefaultAsync(x => x.SwimmerId == swimmerId, ct);
        if (c is null) return null;
        var report = await RunAsync([new Item(c.SwimmerId, c.FromClubId, c.ToClubId, c.LastSwimDate, c)],
            apply: true, ignoreCache: true, progress: null, ct);
        return report.Verdicts.Single();
    }

    public async Task<SwimmerClubVerdictDto?> ApplyCardAsync(int swimmerId, LogligPlayerCard card, CancellationToken ct = default)
    {
        var c = await db.SwimmerClubCandidates.FirstOrDefaultAsync(x => x.SwimmerId == swimmerId, ct);
        if (c is null) return null;
        var report = await RunAsync([new Item(c.SwimmerId, c.FromClubId, c.ToClubId, c.LastSwimDate, c)],
            apply: true, ignoreCache: true, progress: null, ct,
            supplied: new Dictionary<int, LogligPlayerCard> { [swimmerId] = card });
        return report.Verdicts.Single();
    }

    public async Task<SwimmerClubCheckReport> PreviewAsync(
        IReadOnlyList<SwimmerClubChangePlan> plans, Action<int, int>? progress = null, CancellationToken ct = default)
    {
        var ids = plans.Select(p => p.SwimmerId).ToArray();
        // Уже записанные кандидаты — только как кэш ответа loglig; AsNoTracking: dry-run ничего не пишет.
        var stored = await db.SwimmerClubCandidates.AsNoTracking()
            .Where(c => ids.Contains(c.SwimmerId)).ToDictionaryAsync(c => c.SwimmerId, ct);
        var items = plans
            .Select(p => new Item(p.SwimmerId, p.FromClubId, p.ToClubId, p.LastSwimDate, stored.GetValueOrDefault(p.SwimmerId)))
            .ToList();
        return await RunAsync(items, apply: false, ignoreCache: false, progress, ct);
    }

    private async Task<SwimmerClubCheckReport> RunAsync(
        List<Item> items, bool apply, bool ignoreCache, Action<int, int>? progress, CancellationToken ct,
        int? maxRequests = null, IReadOnlyDictionary<int, LogligPlayerCard>? supplied = null)
    {
        if (items.Count == 0)
            return new SwimmerClubCheckReport(0, 0, 0, 0, new Dictionary<string, int>(), []);

        var matcher = await LoadMatcherAsync(db, ct);
        var ids = items.Select(i => i.SwimmerId).ToArray();
        var logligIds = await SwimmerClubRefreshService.VerifiedLogligIds(db.Swimmers.AsNoTracking())
            .Where(s => ids.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.LogligId, ct);
        // Общий ответ loglig по пловцу (Р112): его могла записать и кнопка «Проверить в loglig»
        // на /Admin/Clubs — тогда в сеть второй раз за сутки не идём.
        var shared = await SwimmerLogligClubStore.LoadAsync(db, ids, ct);

        // Выключатель :2053 (09.12.2026): закрыт — карточки не открываем и вердикты без свежего кэша не
        // трогаем. Раньше отказ до сети становился unavailable и затирал old/archive у всех кандидатов.
        var allowed = settings is null || OutboundPaceRules.Loglig2053Allowed(settings);
        var notAsked = 0;
        // Ночь: сверх лимита и после отказа :2053 кандидат не трогается — без вердикта до следующей ночи.
        var overLimit = 0;
        string? stopped = null;

        var verdicts = new List<SwimmerClubVerdictDto>(items.Count);
        int requests = 0, fromCache = 0, applied = 0, done = 0;
        foreach (var item in items)
        {
            ct.ThrowIfCancellationRequested();
            var logligId = logligIds.GetValueOrDefault(item.SwimmerId);
            LogligClubAnswer? answer = null;
            var cached = false;
            DateTime? answeredAt = null; // когда loglig дал ответ, взятый из общего места (Р112)

            // Хвост склейки (карточка на надгробии нового клуба) — правило решит без loglig.
            var sameClub = item.FromClubId is int from && matcher.Live(from) is int f && f == matcher.Live(item.ToClubId);
            if (logligId is int lid && !sameClub)
            {
                var s = item.Stored;
                var common = shared.GetValueOrDefault(item.SwimmerId);
                if (supplied is not null && supplied.TryGetValue(item.SwimmerId, out var given))
                {
                    // Карточку уже принесли (папка «что качать») — в сеть не идём, ответ запоминаем как свой.
                    answer = new LogligClubAnswer(true, given.ClubName?.Trim());
                    if (apply)
                        await SwimmerLogligClubStore.UpsertAsync(db, item.SwimmerId, lid, Clip(answer.ClubName), DateTime.UtcNow, ct, given);
                }
                else if (!ignoreCache && s is not null
                    && SwimmerClubLogligRule.CacheValid(DateTime.UtcNow, s.CheckedAt, s.LogligId, lid, s.LogligClubName))
                {
                    answer = new LogligClubAnswer(true, s.LogligClubName);
                    cached = true;
                    fromCache++;
                }
                else if (!ignoreCache && common is not null
                    && SwimmerClubLogligRule.CacheValid(DateTime.UtcNow, common.CheckedAt, common.LogligId, lid, common.ClubName))
                {
                    // Ответ свежий, но записан не этим кандидатом — переносим в кандидата как новый
                    // (cached = false): дашборд читает клуб loglig из кандидата.
                    answer = new LogligClubAnswer(true, common.ClubName);
                    answeredAt = common.CheckedAt;
                    fromCache++;
                }
                else if (!allowed)
                {
                    notAsked++;
                    verdicts.Add(new SwimmerClubVerdictDto(item.SwimmerId,
                        item.Stored?.Verdict ?? SwimmerClubLogligVerdicts.Unavailable, logligId,
                        item.Stored?.LogligClubName, FromCache: false, Applied: false));
                    progress?.Invoke(++done, items.Count);
                    continue;
                }
                else
                {
                    if (Loglig2053Stop.Requested || (maxRequests is int max && requests >= max))
                    {
                        stopped ??= Loglig2053Stop.Reason;
                        overLimit++;
                        progress?.Invoke(++done, items.Count);
                        continue;
                    }
                    await ThrottleAsync(ct);
                    var card = await loglig.GetPlayerCardAsync(lid, ct: ct);
                    if (card is null && Loglig2053Stop.Requested)
                    {
                        // Не «карточка не открылась», а отказ потолка / 429: вердикт не трогаем.
                        stopped ??= Loglig2053Stop.Reason;
                        overLimit++;
                        progress?.Invoke(++done, items.Count);
                        continue;
                    }
                    requests++;
                    answer = card is null ? new LogligClubAnswer(false, null) : new LogligClubAnswer(true, card.ClubName?.Trim());
                    if (apply && card is not null)
                        await SwimmerLogligClubStore.UpsertAsync(db, item.SwimmerId, lid, Clip(answer.ClubName), DateTime.UtcNow, ct, card);
                }
            }

            var verdict = SwimmerClubLogligRule.Decide(logligId, answer, item.FromClubId, item.ToClubId, matcher);
            var changed = false;
            if (apply && item.Stored is { } stored)
            {
                stored.Verdict = verdict;
                stored.LogligId = logligId;
                if (answer is { Fetched: true } && !cached)
                {
                    stored.LogligClubName = Clip(answer.ClubName);
                    stored.CheckedAt = answeredAt ?? DateTime.UtcNow;
                }
                stored.UpdatedAt = DateTime.UtcNow;
                if (SwimmerClubLogligRule.Applies(verdict))
                    changed = await ApplyAsync(stored, ct);
                await db.SaveChangesAsync(ct);
                if (changed) applied++;
            }

            verdicts.Add(new SwimmerClubVerdictDto(item.SwimmerId, verdict, logligId,
                answer?.ClubName ?? item.Stored?.LogligClubName, cached, changed));
            progress?.Invoke(++done, items.Count);
        }

        var byVerdict = verdicts.GroupBy(v => v.Verdict).ToDictionary(g => g.Key, g => g.Count());
        if (requests > 0 || applied > 0)
            logger.LogInformation(
                "Клуб пловца ↔ loglig: сверено {Checked}, запросов {Requests}, из кэша {Cached}, применено {Applied}",
                verdicts.Count, requests, fromCache, applied);
        return new SwimmerClubCheckReport(verdicts.Count, requests, fromCache, applied, byVerdict, verdicts,
            notAsked > 0 ? (settings is null ? OutboundPaceRules.Loglig2053SkippedText() : OutboundPaceRules.Loglig2053SkippedText(settings)) : null, overLimit, stopped);
    }

    /// <summary>
    /// Записать подтверждённую смену. Карточку перечитываем: если её закрепили или клуб в ней уже
    /// не тот, с которого заводили кандидата, — ничего не меняем, кандидат снимается (следующий
    /// пересчёт заведёт его заново, если правило всё ещё даёт другой клуб).
    /// </summary>
    private async Task<bool> ApplyAsync(SwimmerClubCandidate candidate, CancellationToken ct)
    {
        var swimmer = await db.Swimmers.FirstOrDefaultAsync(s => s.Id == candidate.SwimmerId, ct);
        db.SwimmerClubCandidates.Remove(candidate);
        if (swimmer is null || swimmer.ClubLocked || swimmer.ClubId != candidate.FromClubId) return false;

        swimmer.ClubId = candidate.ToClubId;
        db.SwimmerClubChanges.Add(new SwimmerClubChange
        {
            SwimmerId = swimmer.Id, FromClubId = candidate.FromClubId, ToClubId = candidate.ToClubId,
            Source = SwimmerClubChangeSources.Loglig, LastSwimDate = candidate.LastSwimDate,
        });
        return true;
    }

    private async Task ThrottleAsync(CancellationToken ct)
    {
        if (_lastRequestAt is DateTime last)
        {
            var wait = _gap - (DateTime.UtcNow - last);
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
        }
        _lastRequestAt = DateTime.UtcNow;
    }

    /// <summary>Все клубы, прежние названия и надгробия — для сравнения названий loglig (общий с Р112).</summary>
    internal static async Task<ClubNameMatcher> LoadMatcherAsync(SwimmDbContext db, CancellationToken ct)
    {
        var clubs = await db.Clubs.AsNoTracking()
            .Select(c => new ClubAliasClub(c.Id, c.Name, c.NameEn, c.MergedIntoId, c.IsPseudo))
            .ToListAsync(ct);
        var names = await db.ClubNames.AsNoTracking()
            .Select(n => new ClubAliasName(n.Id, n.ClubId, n.Name, n.NameEn, n.Kind))
            .ToListAsync(ct);
        return new ClubNameMatcher(clubs, names);
    }

    private static string? Clip(string? s) => s is { Length: > 200 } ? s[..200] : s;
}
