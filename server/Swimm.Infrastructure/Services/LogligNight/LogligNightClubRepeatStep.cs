using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services.LogligNight;

/// <summary>
/// Шаг <c>club-repeat</c> (этап 3, спецификация §6) — последний шаг ночи: уже сверённые кандидаты смены клуба, которых не
/// сверяли неделю, старейшая сверка первой, не больше остатка. Новых (без вердикта) берёт шаг <c>club-new</c>.
/// </summary>
public sealed class LogligNightClubRepeatStep(ISwimmerClubLogligCheckService check) : ILogligNightStep
{
    public string Row => Loglig2053Rows.ClubRepeat;

    public async Task<LogligNightStepReport> RunAsync(int room, CancellationToken ct)
    {
        var r = await check.CheckPendingAsync(SwimmerClubCheckScope.Repeat, ct, room);
        var label = LogligNightRules.Label(Row);
        if (r.Checked == 0) return new(Row, 0, $"{label}: пора сверять некого");
        var text = $"{label} {r.Requests} из {r.Requests + r.OverLimit}" +
                   (r.Applied > 0 ? $", применено {r.Applied}" : "") +
                   (r.FromCache > 0 ? $", из кэша {r.FromCache}" : "");
        return new(Row, r.Requests, text, r.Stopped is not null);
    }
}
