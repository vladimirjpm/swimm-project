namespace Swimm.Application.Mapping;

/// <summary>
/// Сколько обязательных запросов к <c>loglig.com:2053</c> стоит один заход results-auto на строку «Входящих»
/// (docs/plans/loglig-week-budget-plan.md §2, проверка шага 1в по коду, 10.12.2026). Заход — <c>BulkPullService.PullOneAsync</c>:
/// <list type="number">
/// <item>Превью, проба клубного зачёта (<c>LogligClient.GetCompetitionStandingAsync</c>): программа
/// <c>AthleticsDisciplines</c> — с неё берётся seasonId (с чужим сезоном таблица пустая) и номера заплывов для шкалы —
/// и <c>LoadClubStandingSwimmingPoints</c>. Зачёт есть — ещё до 24 страниц заплывов ради шкалы: вид
/// <c>results-page</c>, необязательный, сюда не входит.</item>
/// <item>Превью, флаги (<c>DiscoveryPreviewService.SuggestFlagsAsync</c>): регламент из хранилища
/// (<c>IRegulationStore.GetOrFetchAsync</c>, с 11.12.2026); не сохранён — программа (на ней ссылка
/// <c>ShowLeagueDoc/{docId}</c>) и сам регламент, найденный сохраняется.</item>
/// <item>Классификатор (<c>IRegulationStore.GetOrFetchAsync</c>): регламент не сохранён — ещё программа и регламент.</item>
/// </list>
/// Было 4 (регламент сохранён) или 6; с шага 1д (10.12.2026) страница программы и регламент запрашиваются один раз на
/// заход (<c>LogligClient.ProgrammePage</c>, память на 5 минут) — итого 3: программа, регламент, зачёт; регламент сохранён — 2
/// (решение Влада 11.12.2026: сохранённый заново не качать). Страницы
/// заплывов ради шкалы на уровне 1 фон не читает (<see cref="Loglig2053BudgetRules.ScalePagesOff"/>). Программа нужна не Full-режиму, а чтобы найти id регламента и сезон зачёта, —
/// поэтому остаётся. Чемпионаты и многодневки (<see cref="ResultsAutoRules.PreGate"/>) в сеть не ходят: 0.
/// </summary>
public static class ResultsAutoRowCost
{
    /// <summary>Раскладка одного захода по видам; <paramref name="regulationStored"/> — регламент уже лежит в базе.</summary>
    public static LogligMandatory For(bool regulationStored) => new(Programme: 1, Regulation: regulationStored ? 0 : 1, Standings: 1);

    /// <summary>Запросов за заход: «от» — регламент сохранён, «до» — нет.</summary>
    public static CostRange Range => new(For(true).Total, For(false).Total);
}

/// <summary>Обязательные запросы к :2053 по видам <see cref="Loglig2053Kinds"/> (SL, регламент, зачёт, программа, проба).</summary>
public readonly record struct LogligMandatory(int Sl = 0, int Regulation = 0, int Standings = 0, int Programme = 0, int Probe = 0)
{
    public int Total => Sl + Regulation + Standings + Programme + Probe;

    public static LogligMandatory operator +(LogligMandatory a, LogligMandatory b) =>
        new(a.Sl + b.Sl, a.Regulation + b.Regulation, a.Standings + b.Standings, a.Programme + b.Programme, a.Probe + b.Probe);
}
