using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Inbox;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// API «что качать» (docs/plans/azure-inbox-plan.md §7-бис, И3-бис). Всё через
/// <see cref="SwimmDbContext"/>: ключи и «Входящие» — Sys_-таблицы, swimm_ro их не видит.
///
/// Первая версия — на данных, что уже есть в базе: «Входящие» (даты, loglig-id, отмена),
/// заявки и журнал заборов старт-листа, сохранённый разбор регламента, затянутые дни с результатами. Журнал папки
/// (<c>Sys_InboxFiles</c>, И1) появится позже — тогда сюда добавится «что пришло в папку».
/// </summary>
public sealed class InboxService : IInboxService
{
    private readonly SwimmDbContext _db;

    private readonly IInboxBlobStore? _store;
    private readonly ILogger<InboxService>? _log;

    private readonly ISettingsService? _settings;
    private readonly IInboxCardService? _cards;

    public InboxService(SwimmDbContext db, IInboxBlobStore? store = null, ILogger<InboxService>? log = null,
        ISettingsService? settings = null, IInboxCardService? cards = null)
    {
        _settings = settings;
        _cards = cards;
        _db = db;
        _store = store;
        _log = log;
    }

    public async Task<int?> AuthenticateAsync(string? rawKey, DateTime nowUtc, CancellationToken ct = default)
    {
        var normalized = InboxKeyRules.Normalize(rawKey);
        if (normalized is null) return null;
        var hash = InboxKeyRules.Hash(normalized);

        // Действующих ключей единицы — сверяем каждый за константное время, а не ищем по
        // индексу: так время ответа не зависит от того, насколько ключ «похож».
        var active = await _db.InboxKeys.AsNoTracking()
            .Where(k => k.RevokedAt == null && k.ExpiresAt > nowUtc)
            .Select(k => new { k.Id, k.KeyHash })
            .ToListAsync(ct);

        int? matched = null;
        foreach (var k in active)
            if (InboxKeyRules.HashEquals(hash, k.KeyHash)) matched = k.Id;
        if (matched is null) return null;

        var key = await _db.InboxKeys.FirstAsync(k => k.Id == matched.Value, ct);
        key.LastUsedAt = nowUtc;
        await _db.SaveChangesAsync(ct);
        return matched;
    }

    public async Task<InboxStatusDto> GetStatusAsync(DateOnly today, DateTime nowUtc, CancellationToken ct = default)
    {
        var (from, to) = InboxStatusRules.Window(today);
        // Даты «Входящих» — timestamptz с UTC-полночью (см. CompetitionCalendarRepository).
        var fromUtc = DateTime.SpecifyKind(from.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);
        var toUtc = DateTime.SpecifyKind(to.ToDateTime(TimeOnly.MinValue), DateTimeKind.Utc);

        var blobs = await ListFolderAsync(ct);
        var links = await ReadLinksAsync(blobs, fromUtc, toUtc, today, ct);

        var discovered = await _db.DiscoveredCompetitions.AsNoTracking()
            .Where(d => d.Discipline == Disciplines.Swimming
                        && d.Status != DiscoveredCompetitionStatus.Ignored
                        && d.DateEnd >= fromUtc && d.DateStart <= toUtc)
            .Select(d => new
            {
                d.OrgCompId, d.Name, d.Venue, d.DateStart, d.DateEnd, d.LogligId, d.Status,
                Missing = d.MissingSince != null, Empty = d.EmptySourceAt != null,
                d.LogligRegistered, d.LogligParticipants,
            })
            .ToListAsync(ct);
        var cards = _cards is null ? [] : await _cards.GetCardsAsync(blobs, today, nowUtc, ct);
        if (discovered.Count == 0) return InboxStatusRules.BuildAll([], today, nowUtc) with { Cards = cards };

        var ids = discovered.Select(d => d.OrgCompId).ToList();

        var entries = await _db.CompetitionEntries.AsNoTracking()
            .Where(e => ids.Contains(e.OrgCompId))
            .GroupBy(e => e.OrgCompId)
            .Select(g => new { OrgCompId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.OrgCompId, x => x.Count, ct);

        var pulls = (await _db.StartListPulls.AsNoTracking()
                .Where(p => ids.Contains(p.OrgCompId))
                .Select(p => new { p.OrgCompId, p.PulledAt, p.Status })
                .ToListAsync(ct))
            .GroupBy(p => p.OrgCompId)
            .ToDictionary(g => g.Key, g => g.MaxBy(p => p.PulledAt)!);

        // Затянутые дни: штамп compID у дня или у многодневного события; результаты есть хоть у одного.
        var days = await _db.Competitions.AsNoTracking()
            .Where(c => (c.OrgCompId != null && ids.Contains(c.OrgCompId.Value))
                        || (c.Event != null && c.Event.OrgCompId != null && ids.Contains(c.Event.OrgCompId.Value)))
            .Select(c => new
            {
                c.Id,
                c.OrgCompId,
                EventOrgCompId = c.Event != null ? c.Event.OrgCompId : null,
                HasResults = _db.Results.Any(r => r.CompetitionId == c.Id),
                Partial = c.PartialResultsEn != null && c.PartialResultsAcceptedAt == null,
            })
            .ToListAsync(ct);

        var pulled = new HashSet<int>();
        var partial = new HashSet<int>();
        // Наш первый день с результатами — ссылка «на swimhub» (колонка «Ссылки»).
        var siteDay = new Dictionary<int, int>();
        foreach (var d in days.Where(d => d.HasResults).OrderBy(d => d.Id))
        {
            foreach (var id in new[] { d.OrgCompId, d.EventOrgCompId })
            {
                if (id is not int x) continue;
                pulled.Add(x);
                if (d.Partial) partial.Add(x);
                siteDay.TryAdd(x, d.Id);
            }
        }

        // Сохранённый разбор регламента (Р139): без него results-auto строку не затягивает.
        var regulations = await _db.CompetitionMeetInfos.AsNoTracking()
            .Where(m => ids.Contains(m.OrgCompId) && m.RegulationAnalysisJson != null)
            .Select(m => new { m.OrgCompId, m.RegulationSource, m.RegulationCheckedAt })
            .ToDictionaryAsync(m => m.OrgCompId, ct);

        // Ссылка на регламент loglig, если забор её находил (разбора при этом может и не быть).
        var regulationUrls = await _db.CompetitionMeetInfos.AsNoTracking()
            .Where(m => ids.Contains(m.OrgCompId) && m.RegulationUrl != null)
            .Select(m => new { m.OrgCompId, m.RegulationUrl })
            .ToDictionaryAsync(m => m.OrgCompId, m => m.RegulationUrl, ct);

        var folders = FolderFiles(blobs);
        var sweep = _settings is null ? Swimm.Application.Mapping.StartListSweepOptions.Default
            : Swimm.Application.Mapping.StartListSweepOptions.From(_settings);
        var window = sweep.L1WindowDays;

        var facts = discovered.Select(d =>
        {
            pulls.TryGetValue(d.OrgCompId, out var pull);
            regulations.TryGetValue(d.OrgCompId, out var regulation);
            return new InboxStatusFacts
            {
                OrgCompId = d.OrgCompId,
                Name = d.Name,
                Venue = d.Venue,
                Start = DateOnly.FromDateTime(d.DateStart),
                End = DateOnly.FromDateTime(d.DateEnd),
                LogligId = d.LogligId,
                Cancelled = d.Missing,
                Entries = entries.GetValueOrDefault(d.OrgCompId),
                LastPullAt = pull?.PulledAt,
                LastPullStatus = pull?.Status,
                LogligRegistered = d.LogligRegistered,
                LogligParticipants = d.LogligParticipants,
                // «Импортировано» во «Входящих» — тоже затянут (день мог уйти под другим штампом).
                ProtocolPulled = pulled.Contains(d.OrgCompId) || d.Status == DiscoveredCompetitionStatus.Imported,
                ProtocolPartial = partial.Contains(d.OrgCompId),
                EmptySource = d.Empty,
                RegulationSaved = regulation is not null,
                RegulationSource = regulation?.RegulationSource,
                RegulationCheckedAt = regulation?.RegulationCheckedAt,
                RegulationUrl = regulationUrls.GetValueOrDefault(d.OrgCompId),
                SiteCompetitionId = siteDay.TryGetValue(d.OrgCompId, out var siteId) ? siteId : null,
                DownloadWindowDays = window,
                Sweep = sweep,
                StartListAttempts = links.TryGetValue(d.OrgCompId, out var linksJson)
                    ? InboxLinksFileRules.Attempts(linksJson, InboxDownloadRules.StartListAll) : null,
                FolderFiles = folders is null ? null
                    : folders.TryGetValue(d.OrgCompId, out var inFolder) ? inFolder : EmptyFolder,
            };
        });

        return InboxStatusRules.BuildAll(facts, today, nowUtc) with { Cards = cards };
    }

    private static readonly HashSet<string> EmptyFolder = [];

    /// <summary>
    /// Что лежит в папках соревнований прямо сейчас: compID из имени папки → ключи файлов. Читаем само
    /// хранилище, а не журнал <c>Sys_InboxFiles</c>: журнал отстаёт на шаг обхода, а другу статус нужен
    /// сразу после загрузки. null — хранилище не настроено или не ответило (статусы тогда по базе).
    /// </summary>
    private static Dictionary<int, HashSet<string>>? FolderFiles(IReadOnlyList<InboxBlob>? blobs)
    {
        if (blobs is null) return null;
        var result = new Dictionary<int, HashSet<string>>();
        foreach (var blob in blobs)
        {
            if (blob.Size <= 0) continue;
            if (InboxPathRules.Parse(blob.Path) is not { OrgCompId: int compId } info) continue;
            if (InboxDownloadRules.KeyOf(info.FileName) is not { } key) continue;
            if (!result.TryGetValue(compId, out var set)) result[compId] = set = [];
            set.Add(key);
        }
        return result;
    }

    /// <summary>Список файлов папки; null — хранилище не настроено или не ответило.</summary>
    private async Task<IReadOnlyList<InboxBlob>?> ListFolderAsync(CancellationToken ct)
    {
        if (_store is not { IsConfigured: true }) return null;
        try
        {
            return await _store.ListAsync(InboxPathRules.ScanPrefix, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.LogWarning(ex, "«Что качать»: папку Azure прочитать не удалось — статусы файлов по базе");
            return null;
        }
    }

    /// <summary>
    /// <c>links.json</c> папок соревнований: compID → содержимое. Заодно сверяет loglig-id (Влад, 19.12.2026):
    /// в базе его нет, а в файле есть — записываем во «Входящие»; в базе есть — отдаём свой; в файле другой —
    /// обновляем, но только у предстоящего и ещё не затянутого соревнования (на прошедшем id уже отработал).
    /// Читаем файлы соревнований окна статуса и тех, у кого id пуст. Сбой чтения запрос не роняет.
    /// </summary>
    private async Task<Dictionary<int, string>> ReadLinksAsync(
        IReadOnlyList<InboxBlob>? blobs, DateTime fromUtc, DateTime toUtc, DateOnly today, CancellationToken ct)
    {
        var result = new Dictionary<int, string>();
        if (blobs is null || _store is null) return result;
        var files = new Dictionary<int, InboxBlob>();
        foreach (var blob in blobs)
        {
            if (blob.Size is <= 0 or > InboxLinksFileRules.MaxSizeBytes) continue;
            if (InboxPathRules.LinksFileCompId(blob.Path) is not int compId) continue;
            files[compId] = blob;
        }
        if (files.Count == 0) return result;

        try
        {
            var ids = files.Keys.ToList();
            var rows = await _db.DiscoveredCompetitions
                .Where(d => ids.Contains(d.OrgCompId)
                            && (d.LogligId == null || (d.DateEnd >= fromUtc && d.DateStart <= toUtc)))
                .ToListAsync(ct);
            var written = 0;
            foreach (var row in rows)
            {
                var blob = files[row.OrgCompId];
                var json = await Inbox.InboxLinksReader.ReadAsync(_store, blob, ct);
                result[row.OrgCompId] = json;

                if (InboxLinksFileRules.LogligId(json) is not int logligId || logligId == row.LogligId) continue;
                if (row.LogligId is int old)
                {
                    var upcoming = DateOnly.FromDateTime(row.DateEnd) >= today
                                   && row.Status != DiscoveredCompetitionStatus.Imported;
                    if (!upcoming) continue;
                    _log?.LogWarning("«Что качать»: loglig-id compID {OrgCompId} сменился {Old} → {LogligId} по {Path}",
                        row.OrgCompId, old, logligId, blob.Path);
                }
                else
                {
                    _log?.LogInformation("«Что качать»: loglig-id {LogligId} для compID {OrgCompId} взят из {Path}",
                        logligId, row.OrgCompId, blob.Path);
                }
                row.LogligId = logligId;
                if (row.LastError == DiscoveryErrors.NoLogligIframe) row.LastError = null;
                written++;
            }
            if (written > 0) await _db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log?.LogWarning(ex, "«Что качать»: links.json прочитать не удалось — loglig-id и попытки не учтены");
        }
        return result;
    }

    public async Task<InboxKeyCreatedDto> CreateKeyAsync(string name, DateTime expiresAt, CancellationToken ct = default)
    {
        var key = InboxKeyRules.Generate();
        var row = new InboxKey
        {
            Name = name.Trim(),
            KeyHash = InboxKeyRules.Hash(InboxKeyRules.Normalize(key)!),
            CreatedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.SpecifyKind(expiresAt, DateTimeKind.Utc),
        };
        _db.InboxKeys.Add(row);
        await _db.SaveChangesAsync(ct);
        return new InboxKeyCreatedDto(row.Id, row.Name, key, row.ExpiresAt);
    }

    public async Task<bool> RevokeKeyAsync(int id, DateTime nowUtc, CancellationToken ct = default)
    {
        var row = await _db.InboxKeys.FirstOrDefaultAsync(k => k.Id == id, ct);
        if (row is null || row.RevokedAt is not null) return false;
        row.RevokedAt = nowUtc;
        await _db.SaveChangesAsync(ct);
        return true;
    }

    public async Task<IReadOnlyList<InboxKeyInfoDto>> ListKeysAsync(CancellationToken ct = default) =>
        await _db.InboxKeys.AsNoTracking()
            .OrderBy(k => k.Id)
            .Select(k => new InboxKeyInfoDto(k.Id, k.Name, k.CreatedAt, k.ExpiresAt, k.RevokedAt, k.LastUsedAt))
            .ToListAsync(ct);
}
