namespace Swimm.Domain;

/// <summary>
/// Правило медали — ОДНО на продукт, серверный двойник клиентского
/// <c>HelperResults.isMedalPlace</c> (client/src/utils/helpers/helper-results.ts).
///
/// Медаль у строки, когда:
/// <list type="bullet">
/// <item>соревнование вообще вручает награды (<c>Competition.IsAward</c>) — на лиге мест 1–3
/// сколько угодно, а наград нет;</item>
/// <item>время зачтено (не DQ / NS / DNF);</item>
/// <item>место не из предварительного или дополнительного заплыва (Р34, <see cref="HeatTypes.GivesOfficialPlace"/>);</item>
/// <item>место не из общей секции «כללי» (<see cref="ResultRounds.FinalOpen"/>, Р43);</item>
/// <item>место 1–3.</item>
/// </list>
/// Пометка <c>SuspectReason</c> медаль НЕ снимает (Р76, docs/data-integrity.md): что
/// напечатано в протоколе, видно и считается везде.
///
/// Счётчик медалей сводки пловца и список <c>/swims?medals=true</c> обязаны давать одно число —
/// поэтому правило живёт здесь, а не копией в каждом месте.
/// ⚠ В EF-запросах вызывать нельзя (не переводится в SQL): сначала выборка, потом фильтр.
/// </summary>
public static class MedalRule
{
    public static bool IsMedal(bool competitionIsAward, bool timeFail, string? heatType, string? round, int? place) =>
        competitionIsAward
        && !timeFail
        && HeatTypes.GivesOfficialPlace(heatType)
        && round != ResultRounds.FinalOpen
        && place is >= 1 and <= 3;
}
