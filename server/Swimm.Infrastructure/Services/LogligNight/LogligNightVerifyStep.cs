using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services.LogligNight;

/// <summary>Шаг <c>verify</c>: проверка предложенных loglig-id по карточке, старые предложения первыми, не больше остатка.</summary>
public sealed class LogligNightVerifyStep(ILogligSuggestionService suggestions) : ILogligNightStep
{
    public string Row => Loglig2053Rows.Verify;

    public async Task<LogligNightStepReport> RunAsync(int room, CancellationToken ct)
    {
        var r = await suggestions.VerifySuggestedAsync(ct, room);
        var label = LogligNightRules.Label(Row);
        if (r.Checked == 0 && r.NotReached == 0) return new(Row, 0, $"{label}: предложений нет");
        var text = $"{label} {r.Checked}: подтверждено {r.Verified}, отклонено {r.Rejected}" +
                   (r.Skipped > 0 ? $", отложено {r.Skipped}" : "") +
                   (r.NotReached > 0 ? $", ждут {r.NotReached}" : "");
        return new(Row, r.Checked, text, r.Stopped is not null);
    }
}
