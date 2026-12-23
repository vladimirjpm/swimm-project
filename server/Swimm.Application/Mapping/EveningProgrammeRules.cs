using System.Globalization;
using System.Text.RegularExpressions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Программа вечера, пока финалов нет в стартовом листе (Влад, 23.12.2026): какие заплывы будут, без пловцов.
///
/// Без ручного ввода она выводится из утра: у каждой дисциплины с предварительными вечером финал, в том же
/// порядке, женщины и мужчины отдельно (16923, 23.12: все 10 финалов совпали). Времени, номеров и эстафет так
/// не узнать: они только в программе loglig, а её мы не храним. Их вписывают в настройку
/// <see cref="SettingKey"/>; день, который в ней есть, берётся из неё целиком.
/// Чистые функции, без I/O.
/// </summary>
public static class EveningProgrammeRules
{
    /// <summary>
    /// Дни через «|», заплывы через «;»: <c>16923/2026-12-24: 813 - 50 breaststroke female; 814 17:07 50 breaststroke male</c>.
    /// Время — по Израилю, «-» — не знаем.
    /// </summary>
    public const string SettingKey = "StartListEveningProgramme";

    private static readonly Regex HeadRx = new(@"^(\d{1,9})/(\d{4}-\d{2}-\d{2})\s*:(.*)$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex EventRx = new(
        @"^(\d{1,3})\s+(-|\d{1,2}:\d{2})\s+(\d{2,4}|\d[xX]\d{2,3})\s+([a-z_]+)\s+(female|male|mixed)$", RegexOptions.Compiled);

    private static readonly IReadOnlySet<string> Styles = new HashSet<string>
        { "freestyle", "backstroke", "breaststroke", "butterfly", "individual_medley" };

    public static bool IsValid(string? value) => Parse(value) is not null;

    /// <summary>Заплывы дня из настройки; null — дня в ней нет (или она испорчена).</summary>
    public static IReadOnlyList<StartListEveningEventDto>? FromSetting(string? value, int orgCompId, DateOnly day) =>
        Parse(value)?.GetValueOrDefault((orgCompId, day));

    /// <summary>
    /// Финалы по утренним заплывам дня. Пол берём из всех заплывов дисциплины, а не только из предварительных:
    /// у 100 брассом 26.12 женских предварительных нет, а финал есть — туда попадают и возрастные группы.
    /// </summary>
    public static IReadOnlyList<StartListEveningEventDto> FromMorning(
        IEnumerable<(string Distance, string Style, string Gender, string? Round, int? Number)> morning)
    {
        var rows = morning.ToList();
        return rows
            .GroupBy(e => (e.Distance, e.Style))
            .Where(g => g.Any(e => e.Round == Swimm.Domain.ResultRounds.Prelim))
            .OrderBy(g => g.Min(e => e.Number ?? int.MaxValue))
            .SelectMany(g => new[] { "female", "male" }
                .Where(gender => g.Any(e => e.Gender == gender))
                .Select(gender => new StartListEveningEventDto(null, g.Key.Distance, g.Key.Style, gender, null)))
            .ToList();
    }

    private static Dictionary<(int, DateOnly), IReadOnlyList<StartListEveningEventDto>>? Parse(string? value)
    {
        var days = new Dictionary<(int, DateOnly), IReadOnlyList<StartListEveningEventDto>>();
        foreach (var part in (value ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (HeadRx.Match(part) is not { Success: true } head
                || !DateOnly.TryParseExact(head.Groups[2].Value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day))
                return null;

            var events = new List<StartListEveningEventDto>();
            foreach (var item in head.Groups[3].Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (EventRx.Match(item) is not { Success: true } m || !Styles.Contains(m.Groups[4].Value)) return null;
                DateTime? at = null;
                if (m.Groups[2].Value != "-")
                {
                    if (!TimeOnly.TryParseExact(m.Groups[2].Value, "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t))
                        return null;
                    at = IsraelTime.ToUtc(day.ToDateTime(t));
                }
                events.Add(new StartListEveningEventDto(int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                    m.Groups[3].Value.ToUpperInvariant(), m.Groups[4].Value, m.Groups[5].Value, at));
            }
            if (events.Count == 0) return null;
            days[(int.Parse(head.Groups[1].Value, CultureInfo.InvariantCulture), day)] =
                events.OrderBy(e => e.EventNumber).ToList();
        }
        return days;
    }
}
