using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <inheritdoc cref="IRegulationStore"/>
public sealed class RegulationStore(SwimmDbContext db, IRegulationFetchService fetch, IRegulationAnalyzer analyzer)
    : IRegulationStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task<RegulationFetchDto?> GetAsync(int orgCompId, CancellationToken ct = default)
    {
        var info = await db.CompetitionMeetInfos.AsNoTracking().FirstOrDefaultAsync(m => m.OrgCompId == orgCompId, ct);
        return info is null ? null : ToDto(info);
    }

    public async Task<RegulationFetchDto?> GetOrFetchAsync(int orgCompId, int? logligId, CancellationToken ct = default)
    {
        if (await GetAsync(orgCompId, ct) is { } stored) return stored;
        return logligId is int id ? await FetchAsync(orgCompId, id, ct) : null;
    }

    public async Task<RegulationFetchDto> FetchAsync(int orgCompId, int logligId, CancellationToken ct = default)
    {
        var fetched = await fetch.FetchAsync(logligId, ct);
        if (!fetched.Found || fetched.Analysis is null) return fetched;
        return await SaveAsync(orgCompId, fetched.Analysis, RegulationSources.Loglig, fetched.Url, null, ct);
    }

    public async Task<RegulationFetchDto> UploadAsync(int orgCompId, byte[] pdf, string fileName, CancellationToken ct = default)
    {
        using var stream = new MemoryStream(pdf);
        var analysis = analyzer.Analyze(stream, fileName);
        if (analysis.Error is not null)
            return new RegulationFetchDto(false, null, null, analysis.Error);
        return await SaveAsync(orgCompId, analysis, RegulationSources.Pdf, null, fileName, ct);
    }

    internal static RegulationFetchDto? ToDto(CompetitionMeetInfo info)
    {
        if (info.RegulationAnalysisJson is not { Length: > 0 } json) return null;
        RegulationAnalysisDto? a;
        try { a = JsonSerializer.Deserialize<RegulationAnalysisDto>(json, Json); }
        catch (JsonException) { return null; }
        return a is null ? null
            : new RegulationFetchDto(true, info.RegulationUrl, a, Source: info.RegulationSource, CheckedAt: info.RegulationCheckedAt);
    }

    /// <summary>
    /// Пишет разбор в справку о старте (та же строка, что у start-list: флаг «чемпионат», ссылка, время
    /// проверки — start-list неделю не перечитает) и сбрасывает проверку results-auto у строк этого compID.
    /// </summary>
    private async Task<RegulationFetchDto> SaveAsync(
        int orgCompId, RegulationAnalysisDto analysis, string source, string? url, string? fileName, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var info = await db.CompetitionMeetInfos.FirstOrDefaultAsync(m => m.OrgCompId == orgCompId, ct);
        if (info is null)
        {
            info = new CompetitionMeetInfo { OrgCompId = orgCompId };
            db.CompetitionMeetInfos.Add(info);
        }
        info.RegulationAnalysisJson = JsonSerializer.Serialize(analysis, Json);
        info.RegulationSource = source;
        info.RegulationFileName = fileName is { Length: > 260 } ? fileName[..260] : fileName;
        if (url is { Length: > 0 }) info.RegulationUrl = url;
        info.IsChampionship = analysis.IsChampionship;
        info.RegulationCheckedAt = now;
        info.UpdatedAt = now;

        // results-auto ждёт по строке «без регламента» сутки — теперь он есть, пусть следующий тик посмотрит.
        foreach (var row in await db.DiscoveredCompetitions.Where(d => d.OrgCompId == orgCompId).ToListAsync(ct))
            row.AutoPullCheckedAt = null;

        await db.SaveChangesAsync(ct);
        return new RegulationFetchDto(true, info.RegulationUrl, analysis, Source: source, CheckedAt: now);
    }
}
