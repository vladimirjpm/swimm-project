using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services.LogligNight;

/// <summary>
/// Шаг <c>club-new</c>: новые кандидаты смены клуба (без вердикта) — сверка с карточкой loglig (Р98), старые первыми,
/// не больше остатка. Очередь шагу не нужна: кандидаты без вердикта и есть очередь.
/// </summary>
public sealed class LogligNightClubNewStep(ISwimmerClubLogligCheckService check) : ILogligNightStep
{
    public string Row => Loglig2053Rows.ClubNew;

    public async Task<LogligNightStepReport> RunAsync(int room, CancellationToken ct)
    {
        var r = await check.CheckPendingAsync(SwimmerClubCheckScope.Unchecked, ct, room);
        var label = LogligNightRules.Label(Row);
        if (r.Checked == 0) return new(Row, 0, $"{label}: кандидатов нет");
        var text = $"{label} {r.Requests} из {r.Requests + r.OverLimit}" +
                   (r.Applied > 0 ? $", применено {r.Applied}" : "") +
                   (r.FromCache > 0 ? $", из кэша {r.FromCache}" : "");
        return new(Row, r.Requests, text, r.Stopped is not null);
    }
}
