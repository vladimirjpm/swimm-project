namespace Swimm.Application.Mapping;

/// <summary>
/// Вид запроса к <c>loglig.com:2053</c> по пути адреса (docs/plans/loglig-week-budget-plan.md §2). Вид решает, считается
/// ли запрос обязательным: обязательный идёт до потолка дня, необязательный — только в остаток, который не нужен
/// заборам (<see cref="Loglig2053BudgetRules.Decide"/>). Вид же — колонка счётчика <c>Sys_Loglig2053Counts</c>.
/// </summary>
public static class Loglig2053Kinds
{
    /// <summary>Старт-лист: общий лист дня (<c>GenerateSwimmingAllStartList</c>) или лист заплыва (<c>StartList</c>).</summary>
    public const string StartList = "sl";

    /// <summary>Регламент соревнования (<c>ShowLeagueDoc</c>).</summary>
    public const string Regulation = "regulation";

    /// <summary>Клубный зачёт (<c>LoadClubStandingSwimmingPoints</c>).</summary>
    public const string Standings = "standings";

    /// <summary>Программа соревнования (<c>AthleticsDisciplines</c>).</summary>
    public const string Programme = "programme";

    /// <summary>
    /// Проба «есть ли на loglig промежуточные» — <c>ExportSwimmingDisciplineResults</c> внутри скоупа пробы
    /// (<c>Loglig2053Purpose.Begin(Loglig2053Rows.Probe)</c>, этап 2а); по адресу вид <see cref="Of"/> не возвращает.
    /// </summary>
    public const string Probe = "probe";

    /// <summary>Промежуточные (<c>ExportSwimmingDisciplineResults</c> вне пробы).</summary>
    public const string Splits = "splits";

    /// <summary>Страница результатов заплыва (<c>AthleticsDisciplineResults</c>, <c>…ByHeat</c>).</summary>
    public const string ResultsPage = "results-page";

    /// <summary>Карточка пловца (<c>Players/Details</c>).</summary>
    public const string Card = "card";

    /// <summary>Всё остальное на :2053.</summary>
    public const string Other = "other";

    /// <summary>Все виды — в порядке колонок будущей карточки дашборда.</summary>
    public static readonly IReadOnlyList<string> All =
        [StartList, Regulation, Standings, Programme, Probe, Splits, ResultsPage, Card, Other];

    private static readonly IReadOnlySet<string> Required =
        new HashSet<string>(StringComparer.Ordinal) { StartList, Regulation, Standings, Programme, Probe };

    /// <summary>Последний «действующий» сегмент пути → вид. Сравнение без регистра.</summary>
    private static readonly IReadOnlyDictionary<string, string> ByAction =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["GenerateSwimmingAllStartList"] = StartList,
            ["StartList"] = StartList,
            ["ShowLeagueDoc"] = Regulation,
            ["LoadClubStandingSwimmingPoints"] = Standings,
            ["AthleticsDisciplines"] = Programme,
            ["ExportSwimmingDisciplineResults"] = Splits,
            ["AthleticsDisciplineResults"] = ResultsPage,
            ["AthleticsDisciplineResultsByHeat"] = ResultsPage,
        };

    /// <summary>
    /// Вид запроса; null — адрес не <c>loglig.com:2053</c> (чужой хост, другой порт): такой запрос не считается и
    /// потолком не режется.
    /// </summary>
    public static string? Of(Uri? uri)
    {
        if (!OutboundPaceRules.IsLoglig2053(uri)) return null;

        var segments = uri!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i < segments.Length; i++)
        {
            if (segments[i].Equals("Players", StringComparison.OrdinalIgnoreCase)
                && i + 1 < segments.Length && segments[i + 1].Equals("Details", StringComparison.OrdinalIgnoreCase))
                return Card;
            if (ByAction.TryGetValue(segments[i], out var kind)) return kind;
        }
        return Other;
    }

    /// <summary>Обязательный вид: SL, регламент, зачёт, программа, проба — идёт до потолка, резерв на него не смотрит.</summary>
    public static bool IsRequired(string kind) => Required.Contains(kind);
}
