using Swimm.Domain.Entities;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Юнит-тесты чистого расчёта клубных очков (сезонный зачёт 8.5, <see cref="PointRulesClubsScoring"/>).
/// Ключевой кейс — тай-брейк правил на одну дату: scope-специфичное (masters/non-masters)
/// важнее общего "all". Это был реальный баг на смоуке 8.5 (masters давал очки по "all").
/// </summary>
public class PointRulesClubsScoringTests
{
    private static PointRuleClubs Rule(
        string scope, string effectiveFrom, int defaultPoints, int? maxPlace, params (int place, int pts)[] scale) =>
        new()
        {
            Scope = scope,
            EffectiveFrom = DateOnly.Parse(effectiveFrom),
            DefaultPoints = defaultPoints,
            MaxScoringPlace = maxPlace,
            Entries = scale.Select(s => new PointRuleClubsEntry { Place = s.place, Points = s.pts }).ToList(),
        };

    private static readonly DateOnly SomeDate = new(2026, 3, 1);

    [Theory]
    [InlineData(1, 30)]
    [InlineData(2, 20)]
    [InlineData(3, 10)]
    public void PointsFor_PlaceOnScale_ReturnsScalePoints(int place, int expected)
    {
        var rules = new[] { Rule("all", "2025-09-01", defaultPoints: 1, maxPlace: 8, (1, 30), (2, 20), (3, 10)) };
        Assert.Equal(expected, PointRulesClubsScoring.PointsFor(rules, place, timeFail: false, isMasters: false, SomeDate, countryId: null));
    }

    [Fact]
    public void PointsFor_PlaceBeyondMaxScoringPlace_ReturnsDefaultPoints()
    {
        var rules = new[] { Rule("all", "2025-09-01", defaultPoints: 1, maxPlace: 8, (1, 30)) };
        Assert.Equal(1, PointRulesClubsScoring.PointsFor(rules, position: 20, timeFail: false, isMasters: false, SomeDate, countryId: null));
    }

    [Fact]
    public void PointsFor_PlaceWithoutEntryAndNoMax_ReturnsDefaultPoints()
    {
        var rules = new[] { Rule("all", "2025-09-01", defaultPoints: 5, maxPlace: null, (1, 30)) };
        Assert.Equal(5, PointRulesClubsScoring.PointsFor(rules, position: 7, timeFail: false, isMasters: false, SomeDate, countryId: null));
    }

    [Fact]
    public void PointsFor_TimeFail_ReturnsZero()
    {
        var rules = new[] { Rule("all", "2025-09-01", 1, 8, (1, 30)) };
        Assert.Equal(0, PointRulesClubsScoring.PointsFor(rules, position: 1, timeFail: true, isMasters: false, SomeDate, countryId: null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0)]
    [InlineData(-1)]
    public void PointsFor_NoOrInvalidPlace_ReturnsZero(int? position)
    {
        var rules = new[] { Rule("all", "2025-09-01", 1, 8, (1, 30)) };
        Assert.Equal(0, PointRulesClubsScoring.PointsFor(rules, position, timeFail: false, isMasters: false, SomeDate, countryId: null));
    }

    [Fact]
    public void PointsFor_NoApplicableRule_ReturnsZero()
    {
        // Правило вступает в силу позже даты заплыва.
        var rules = new[] { Rule("all", "2027-01-01", 1, 8, (1, 30)) };
        Assert.Equal(0, PointRulesClubsScoring.PointsFor(rules, position: 1, timeFail: false, isMasters: false, SomeDate, countryId: null));
    }

    [Fact]
    public void PointsFor_SameDate_ScopeSpecificBeatsAll_ForMasters()
    {
        // Регрессия бага 8.5: на одну дату есть и "all", и "masters". Masters-заплыв должен
        // считаться по masters-правилу (12 за первое), а не по "all" (30).
        var rules = new[]
        {
            Rule("all",     "2025-09-01", 1, 8, (1, 30), (2, 26)),
            Rule("masters", "2025-09-01", 1, 8, (1, 12), (2, 11)),
        };

        Assert.Equal(12, PointRulesClubsScoring.PointsFor(rules, position: 1, timeFail: false, isMasters: true, SomeDate, countryId: null));
        // Non-masters заплыв на те же правила — по "all" (masters-правило ему не подходит).
        Assert.Equal(30, PointRulesClubsScoring.PointsFor(rules, position: 1, timeFail: false, isMasters: false, SomeDate, countryId: null));
    }

    [Fact]
    public void PointsFor_NonMastersScope_UsedForNonMastersSwim()
    {
        var rules = new[]
        {
            Rule("all",         "2025-09-01", 1, 8, (1, 30)),
            Rule("non-masters", "2025-09-01", 1, 8, (1, 40)),
        };
        Assert.Equal(40, PointRulesClubsScoring.PointsFor(rules, position: 1, timeFail: false, isMasters: false, SomeDate, countryId: null));
        // Masters-заплыв: non-masters-правило не подходит, остаётся "all".
        Assert.Equal(30, PointRulesClubsScoring.PointsFor(rules, position: 1, timeFail: false, isMasters: true, SomeDate, countryId: null));
    }

    [Fact]
    public void PointsFor_MultipleVersions_LatestEffectiveWins()
    {
        var rules = new[]
        {
            Rule("all", "2024-09-01", 1, 8, (1, 20)),
            Rule("all", "2025-09-01", 1, 8, (1, 30)),
        };
        // Заплыв в марте 2026 — действует версия 2025-09-01.
        Assert.Equal(30, PointRulesClubsScoring.PointsFor(rules, position: 1, timeFail: false, isMasters: false, new DateOnly(2026, 3, 1), countryId: null));
        // Заплыв в марте 2025 — ещё действует версия 2024-09-01.
        Assert.Equal(20, PointRulesClubsScoring.PointsFor(rules, position: 1, timeFail: false, isMasters: false, new DateOnly(2025, 3, 1), countryId: null));
    }

    // --- Новые сущности: правила очков пловца (Э0 — только конфигурация/сохранение, без расчёта) ---

    private static PointRuleSwimmers SwimmerRule(int defaultPoints, params (int place, int pts)[] scale) => new()
    {
        Version = "2026.01",
        EffectiveFrom = new DateOnly(2026, 1, 1),
        Scope = "all",
        PointsSource = "placement",
        DefaultPoints = defaultPoints,
        Entries = scale.Select(s => new PointRuleSwimmersEntry { Place = s.place, Points = s.pts }).ToList(),
    };

    [Fact]
    public void SwimmerRule_Entries_HoldScalePoints()
    {
        var rule = SwimmerRule(defaultPoints: 1, (1, 9), (2, 7), (3, 6));

        Assert.Equal(9, rule.Entries.First(e => e.Place == 1).Points);
        Assert.Equal(7, rule.Entries.First(e => e.Place == 2).Points);
        Assert.Equal(6, rule.Entries.First(e => e.Place == 3).Points);
    }

    [Fact]
    public void SwimmerRule_PlaceBeyondScale_HasNoEntry_DefaultPointsUsedByCaller()
    {
        // Расчётного сервиса для пловцов ещё нет (Э1+) — здесь проверяем только, что сущность
        // корректно моделирует «место вне шкалы»: entry отсутствует, значит вызывающий код
        // должен использовать DefaultPoints, как и для PointRuleClubs.
        var rule = SwimmerRule(defaultPoints: 1, (1, 9));

        var entry = rule.Entries.FirstOrDefault(e => e.Place == 20);
        Assert.Null(entry);
        Assert.Equal(1, rule.DefaultPoints);
    }

    // --- Э1: выбор правила под соревнование (CompetitionRuleResolver) ---

    /// <summary>Правила с Id — резолвер выбирает между ними по привязке/дате/scope.</summary>
    private static PointRuleClubs IdRule(
        int id, string scope, string effectiveFrom, bool manualOnly = false,
        int relayMultiplier = 2, params (int place, int pts)[] scale) => new()
    {
        Id = id,
        Version = $"v{id}",
        Scope = scope,
        EffectiveFrom = DateOnly.Parse(effectiveFrom),
        DefaultPoints = 0,
        MaxScoringPlace = 24,
        ManualOnly = manualOnly,
        RelayMultiplier = relayMultiplier,
        Entries = scale.Select(s => new PointRuleClubsEntry { Place = s.place, Points = s.pts }).ToList(),
    };

    [Fact]
    public void Resolve_PinnedRule_BeatsDateAndScope()
    {
        var rules = new[]
        {
            IdRule(1, "all",     "2025-01-01", scale: (1, 30)),
            IdRule(2, "masters", "2025-01-01", scale: (1, 12)),
        };

        // Masters-соревнование, но привязано правило 1 — привязка сильнее scope.
        var rule = CompetitionRuleResolver.Resolve(rules, pinnedRuleId: 1, isMasters: true, new DateOnly(2026, 3, 1), countryId: null);

        Assert.Equal(1, rule!.Id);
        Assert.Equal(30, PointRulesClubsScoring.PointsFor(rule, position: 1, timeFail: false));
    }

    [Fact]
    public void Resolve_NoPin_FallsBackToDateAndScope()
    {
        var rules = new[]
        {
            IdRule(1, "all",     "2025-01-01", scale: (1, 30)),
            IdRule(2, "masters", "2025-01-01", scale: (1, 12)),
        };

        Assert.Equal(2, CompetitionRuleResolver.Resolve(rules, null, isMasters: true,  new DateOnly(2026, 3, 1), countryId: null)!.Id);
        Assert.Equal(1, CompetitionRuleResolver.Resolve(rules, null, isMasters: false, new DateOnly(2026, 3, 1), countryId: null)!.Id);
    }

    [Fact]
    public void Resolve_ManualOnlyRule_NeverWinsAutoSelection()
    {
        // Реальный сценарий: правило для ручной привязки заведено со свежей датой и scope "all".
        // Без флага ManualOnly оно перехватило бы ВСЕ непривязанные соревнования, включая
        // masters (свежая дата бьёт scope) — именно так однажды поехали цифры.
        var rules = new[]
        {
            IdRule(1, "all",     "2025-01-01", scale: (1, 30)),
            IdRule(2, "masters", "2025-01-01", scale: (1, 12)),
            IdRule(3, "all",     "2026-01-01", manualOnly: true, scale: (1, 40)),
        };

        Assert.Equal(2, CompetitionRuleResolver.Resolve(rules, null, isMasters: true,  new DateOnly(2026, 3, 1), countryId: null)!.Id);
        Assert.Equal(1, CompetitionRuleResolver.Resolve(rules, null, isMasters: false, new DateOnly(2026, 3, 1), countryId: null)!.Id);
    }

    [Fact]
    public void Resolve_ManualOnlyRule_StillUsableWhenPinned()
    {
        var rules = new[] { IdRule(1, "all", "2025-01-01", scale: (1, 30)),
                            IdRule(3, "all", "2026-01-01", manualOnly: true, scale: (1, 40)) };

        var rule = CompetitionRuleResolver.Resolve(rules, pinnedRuleId: 3, isMasters: false, new DateOnly(2026, 3, 1), countryId: null);

        Assert.Equal(3, rule!.Id);
        Assert.Equal(40, PointRulesClubsScoring.PointsFor(rule, position: 1, timeFail: false));
    }

    [Fact]
    public void Resolve_PinToMissingRule_FallsBackInsteadOfNothing()
    {
        // FK указывает на правило, которого нет в загруженном наборе: приблизительный зачёт
        // лучше пустого.
        var rules = new[] { IdRule(1, "all", "2025-01-01", scale: (1, 30)) };

        Assert.Equal(1, CompetitionRuleResolver.Resolve(rules, pinnedRuleId: 99, isMasters: false, new DateOnly(2026, 3, 1), countryId: null)!.Id);
    }

    [Fact]
    public void RelayPointsFor_SwimmerPointsMethod_TakesPrintedSwimmerPoints()
    {
        // Способ задаёт правило страны: «swimmer-points» — клубу идут очки пловца из протокола,
        // место и эстафетный множитель не участвуют.
        var sum = IdRule(1, "all", "2025-01-01", relayMultiplier: 2, scale: (1, 30));
        sum.ScoringMethod = ClubScoringMethods.SwimmerPoints;
        Assert.Equal(60, PointRulesClubsScoring.RelayPointsFor(sum, 5, timeFail: false, isRelay: false, printedSwimmerPoints: 60m));
        Assert.Equal(60, PointRulesClubsScoring.RelayPointsFor(sum, 1, timeFail: false, isRelay: true, printedSwimmerPoints: 60m));
        Assert.Equal(0, PointRulesClubsScoring.RelayPointsFor(sum, 1, timeFail: true, isRelay: false, printedSwimmerPoints: 60m));
        Assert.Equal(0, PointRulesClubsScoring.RelayPointsFor(sum, 1, timeFail: false, isRelay: false, printedSwimmerPoints: null));

        // Обычное правило считает по месту, напечатанные очки не подмешиваются.
        var places = IdRule(2, "all", "2025-01-01", relayMultiplier: 2, scale: (1, 30));
        Assert.Equal(30, PointRulesClubsScoring.RelayPointsFor(places, 1, timeFail: false, isRelay: false, printedSwimmerPoints: 60m));

        // Правила нет — очков нет, даже если протокол их печатает.
        Assert.Equal(0, PointRulesClubsScoring.RelayPointsFor(null, 1, timeFail: false, isRelay: false, printedSwimmerPoints: 60m));
    }

    [Fact]
    public void RelayPointsFor_UsesRuleMultiplier_NotHardcodedTwo()
    {
        var doubled = IdRule(1, "all", "2025-01-01", relayMultiplier: 2, scale: (1, 30));
        var flat    = IdRule(2, "all", "2025-01-01", relayMultiplier: 1, scale: (1, 30));

        Assert.Equal(60, PointRulesClubsScoring.RelayPointsFor(doubled, 1, timeFail: false, isRelay: true));
        Assert.Equal(30, PointRulesClubsScoring.RelayPointsFor(doubled, 1, timeFail: false, isRelay: false));
        Assert.Equal(30, PointRulesClubsScoring.RelayPointsFor(flat,    1, timeFail: false, isRelay: true));
    }

    // ── Страна (решение Влада 21.12.2026): правило чужой страны по дате не берётся ──

    private static List<PointRuleClubs> CountryRules() =>
    [
        new() { Id = 1, Version = "isr", Scope = "all", EffectiveFrom = new DateOnly(2025, 1, 1), CountryId = 10 },
        new() { Id = 2, Version = "rus", Scope = "all", EffectiveFrom = new DateOnly(2026, 1, 1), CountryId = 20 },
    ];

    [Fact]
    public void Resolve_ByDate_TakesOnlyRuleOfCompetitionCountry()
    {
        var rules = CountryRules();
        var date = new DateOnly(2026, 3, 1);

        // Израильскому старту — израильское правило, хотя русское свежее по дате.
        Assert.Equal(1, CompetitionRuleResolver.Resolve(rules, null, isMasters: false, date, countryId: 10)!.Id);
        Assert.Equal(2, CompetitionRuleResolver.Resolve(rules, null, isMasters: false, date, countryId: 20)!.Id);
    }

    [Fact]
    public void Resolve_ByDate_CountryWithoutRules_GetsNoRule()
    {
        // Страна без своих правил (Россия до появления шкалы): израильская шкала ей не достаётся.
        var rules = CountryRules().Where(r => r.CountryId == 10).ToList();

        Assert.Null(CompetitionRuleResolver.Resolve(rules, null, isMasters: false, new DateOnly(2026, 3, 1), countryId: 20));
    }

    [Fact]
    public void Resolve_ByDate_RuleWithoutCountry_FitsAnyCountry()
    {
        List<PointRuleClubs> rules =
            [new() { Id = 7, Version = "any", Scope = "all", EffectiveFrom = new DateOnly(2025, 1, 1) }];

        Assert.Equal(7, CompetitionRuleResolver.Resolve(rules, null, isMasters: false, new DateOnly(2026, 3, 1), countryId: 20)!.Id);
        Assert.Equal(7, CompetitionRuleResolver.Resolve(rules, null, isMasters: false, new DateOnly(2026, 3, 1), countryId: null)!.Id);
    }

    [Fact]
    public void Resolve_PinnedRule_IgnoresCountry()
    {
        // Явная привязка — решение человека: страну не проверяем.
        var rules = CountryRules();

        Assert.Equal(1, CompetitionRuleResolver.Resolve(rules, pinnedRuleId: 1, isMasters: false, new DateOnly(2026, 3, 1), countryId: 20)!.Id);
    }

    [Fact]
    public void HomeCountry_Effective_UnsetCountryMeansHome()
    {
        Assert.Equal(10, HomeCountry.Effective(null, 10));
        Assert.Equal(20, HomeCountry.Effective(20, 10));
        Assert.Null(HomeCountry.Effective(null, null));
    }
}
