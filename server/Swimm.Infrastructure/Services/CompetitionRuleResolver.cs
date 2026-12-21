using Swimm.Domain.Entities;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Выбор правила начисления очков под соревнование — один на оба вида правил
/// (клубные и пловца), чтобы привязка не разъехалась между клубным зачётом и High Point.
///
/// Порядок (docs/points-rules-per-competition-plan.md §4):
///   1) у соревнования проставлен FK → берём это правило, дата и scope не проверяются;
///   2) иначе — подбор по дате, scope и СТРАНЕ, исключая ManualOnly-правила;
///   3) иначе — null (0 очков / legacy-расчёт).
///
/// Шаг 2 после бэкфилла практически недостижим (у всех соревнований FK проставлен,
/// при импорте выбор обязателен) — он оставлен страховкой, чтобы забытая привязка не
/// обнуляла клубный зачёт молча.
///
/// Страна (решение Влада 21.12.2026): на шаге 2 правило годится соревнованию, если у правила
/// страны нет или она та же, что у соревнования. Шкалы у стран разные — израильское правило
/// не должно доставаться русскому старту только потому, что подошло по дате. Страна соревнования
/// сюда приходит уже «действующая»: не задана в базе — значит своя (<see cref="HomeCountry"/>),
/// как во всей витрине (Р142 п. 7). Явная привязка (шаг 1) страну не проверяет: её ставит человек.
/// </summary>
public static class CompetitionRuleResolver
{
    public static TRule? Resolve<TRule>(
        IReadOnlyCollection<TRule> rules, int? pinnedRuleId, bool isMasters, DateOnly date, int? countryId)
        where TRule : class, IPointRule
    {
        if (pinnedRuleId is int id)
        {
            var pinned = rules.FirstOrDefault(r => r.Id == id);
            if (pinned is not null)
                return pinned;
            // FK указывает на отсутствующее правило (правило удалили в обход RESTRICT) —
            // не молчим, а падаем на подбор: пустой зачёт хуже приблизительного.
        }

        return SelectByDate(rules, isMasters, date, countryId);
    }

    /// <summary>Действующее на дату правило нужной области (masters/non-masters), fallback на "all".
    /// ManualOnly-правила исключены: они существуют только для явной привязки. Правило чужой страны
    /// не берётся; правило без страны годится всем.</summary>
    /// <param name="countryId">Действующая страна соревнования (<see cref="HomeCountry.Effective"/>).</param>
    public static TRule? SelectByDate<TRule>(
        IReadOnlyCollection<TRule> rules, bool isMasters, DateOnly date, int? countryId)
        where TRule : class, IPointRule
    {
        var scope = isMasters ? "masters" : "non-masters";
        return rules
            .Where(x => !x.ManualOnly)
            .Where(x => x.CountryId is null || x.CountryId == countryId)
            .Where(x => (x.Scope == scope || x.Scope == "all") && x.EffectiveFrom <= date)
            .OrderByDescending(x => x.EffectiveFrom)
            .ThenByDescending(x => x.Scope == "all" ? 0 : 1)
            .FirstOrDefault();
    }
}
