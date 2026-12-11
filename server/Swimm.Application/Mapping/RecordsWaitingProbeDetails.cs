using System.Text.Json;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Итог пробы ожидающих ↔ JSON в <c>Sys_JobRunLog.Details</c> прогона records-check. Обёртка
/// <c>{"waitingProbe": …}</c> — чтобы строку нельзя было спутать с подробностями другой задачи.
/// </summary>
public static class RecordsWaitingProbeDetails
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private sealed record Envelope(RecordsWaitingProbeResult? WaitingProbe);

    /// <summary>null — пробы не было, подробностей у прогона нет.</summary>
    public static string? Serialize(RecordsWaitingProbeResult? result) =>
        result is null ? null : JsonSerializer.Serialize(new Envelope(result), Json);

    /// <summary>null — подробностей нет, они чужие или не разбираются.</summary>
    public static RecordsWaitingProbeResult? Parse(string? details)
    {
        if (string.IsNullOrWhiteSpace(details)) return null;
        try
        {
            var probe = JsonSerializer.Deserialize<Envelope>(details, Json)?.WaitingProbe;
            return probe is { Updated: not null, FailedCountries: not null } ? probe : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
