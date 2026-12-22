using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Тесты кандидатов на склейку клубов (ClubDedupService, docs/tasks/club-merge-plan.md,
/// фаза B): три эвристики, исключение синтетики и псевдоклубов.
/// </summary>
public class ClubDedupServiceTests
{
    private static SwimmDbContext CreateDb(string name) =>
        new(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase(name)
            .ConfigureWarnings(w => w.Ignore(InMemoryEventId.TransactionIgnoredWarning))
            .Options);

    private static Competition NewCompetition(string name = "Meet") =>
        new() { Name = name, Date = "01/06/2026", PoolType = "25m" };

    private static ResultRecord NewResult(Swimmer s, Club c, Competition comp, Style st, string distance = "50") =>
        new()
        {
            Swimmer = s, Competition = comp, Style = st, Distance = distance,
            Club = c, Gender = "male", CompetitionDate = new DateTime(2026, 6, 1)
        };

    // ── Эвристика 0: одинаковое имя у разных Id ──────────────────────────────

    [Fact]
    public async Task SameNameHeuristic_PairsIdenticalNames_Sure()
    {
        // Реальный случай (2026-08-01): 65 групп, 68 дублей, 7793 результата — следы
        // второго импорта, где тот же клуб завёлся заново уже с NameEn.
        // До этой эвристики они не находились вовсе: суффикс требует хвоста, а
        // левенштейн совпадающие имена явно пропускает.
        await using var db = CreateDb(nameof(SameNameHeuristic_PairsIdenticalNames_Sure));
        var big = new Club { Name = "הפועל דולפין נתניה" };
        var small = new Club { Name = "הפועל דולפין נתניה", NameEn = "Hapoel Dolphin Netanya" };
        var comp = NewCompetition();
        var style = new Style { Name = "Freestyle" };
        var s1 = new Swimmer { LastName = "A", FirstName = "A", BirthYear = 2010 };
        var s2 = new Swimmer { LastName = "B", FirstName = "B", BirthYear = 2010 };
        db.AddRange(big, small, comp, style, s1, s2);
        db.Results.AddRange(
            NewResult(s1, big, comp, style),
            NewResult(s2, big, comp, style, "100"),
            NewResult(s1, small, comp, style, "200"));
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        var cand = Assert.Single(report.Candidates);
        Assert.Equal("same-name", cand.Heuristic);
        Assert.True(cand.Sure);
        Assert.Equal(big.Id, cand.CanonicalId);      // канон — у кого больше результатов
        Assert.Equal(small.Id, cand.DuplicateId);
    }

    [Fact]
    public async Task SameNameHeuristic_ThreeIds_AllCollapseIntoOneCanonical()
    {
        // הפועל ירושלים живёт под ТРЕМЯ Id — все дубли должны уехать в один канон,
        // иначе merge упадёт на «цепочке склеек».
        await using var db = CreateDb(nameof(SameNameHeuristic_ThreeIds_AllCollapseIntoOneCanonical));
        var a = new Club { Name = "הפועל ירושלים" };
        var b = new Club { Name = "הפועל ירושלים" };
        var c = new Club { Name = "הפועל ירושלים" };
        var comp = NewCompetition();
        var style = new Style { Name = "Freestyle" };
        var sw = new Swimmer { LastName = "A", FirstName = "A", BirthYear = 2010 };
        db.AddRange(a, b, c, comp, style, sw);
        db.Results.AddRange(
            NewResult(sw, a, comp, style),
            NewResult(sw, a, comp, style, "100"),
            NewResult(sw, b, comp, style, "200"));
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        Assert.Equal(2, report.Candidates.Count);
        Assert.All(report.Candidates, x => Assert.Equal(a.Id, x.CanonicalId));
        Assert.Equal([b.Id, c.Id], report.Candidates.Select(x => x.DuplicateId).OrderBy(x => x));
    }

    [Fact]
    public async Task SameNameHeuristic_GereshVsApostrophe_Sure()
    {
        // Ф0 (swimmer-club-change-plan): гереш U+05F3 и апостроф — один и тот же клуб.
        // Точное сравнение имён и левенштейн (na == nb → continue) такую пару пропускали.
        await using var db = CreateDb(nameof(SameNameHeuristic_GereshVsApostrophe_Sure));
        var geresh = new Club { Name = "הפועל ג׳מים אילת" };
        var apostrophe = new Club { Name = "הפועל ג'מים אילת" };
        var comp = NewCompetition();
        var style = new Style { Name = "Freestyle" };
        var s = new Swimmer { LastName = "A", FirstName = "A", BirthYear = 2010 };
        db.AddRange(geresh, apostrophe, comp, style, s);
        db.Results.AddRange(
            NewResult(s, geresh, comp, style),
            NewResult(s, geresh, comp, style, "100"),
            NewResult(s, apostrophe, comp, style, "200"));
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        var cand = Assert.Single(report.Candidates);
        Assert.Equal("same-name", cand.Heuristic);
        Assert.True(cand.Sure);
        Assert.Equal(geresh.Id, cand.CanonicalId);   // больше результатов
        Assert.Equal(apostrophe.Id, cand.DuplicateId);
    }

    // ── Эвристика spelling: то же имя кириллицей, другое оформление (Р143) ──

    [Fact]
    public async Task SpellingHeuristic_CollapsesIntoOneCanonical_WithinCountryOnly()
    {
        await using var db = CreateDb(nameof(SpellingHeuristic_CollapsesIntoOneCanonical_WithinCountryOnly));
        var rus = new Country { CountryCode = "RUS", CountryName = "Russia" };
        var kaz = new Country { CountryCode = "KAZ", CountryName = "Kazakhstan" };
        db.AddRange(rus, kaz);
        await db.SaveChangesAsync();
        var a = new Club { Name = "СШ \"Олимп\" г. Тула", CountryId = rus.Id };
        var b = new Club { Name = "СШ \"Олимп\", г.Тула", CountryId = rus.Id };
        var c = new Club { Name = "СШ «Олимп» Тула", CountryId = rus.Id };
        var foreign = new Club { Name = "СШ \"Олимп\" Тула", CountryId = kaz.Id };
        var other = new Club { Name = "СШ \"Олимп\" г. Орёл", CountryId = rus.Id };
        var comp = NewCompetition();
        var style = new Style { Name = "Freestyle" };
        var s = new Swimmer { LastName = "A", FirstName = "A", BirthYear = 2010 };
        db.AddRange(a, b, c, foreign, other, comp, style, s);
        db.Results.Add(NewResult(s, b, comp, style));
        await db.SaveChangesAsync();

        var sure = (await new ClubDedupService(db).FindCandidatesAsync()).Candidates
            .Where(x => x.Heuristic == "spelling").ToList();

        Assert.All(sure, x => Assert.True(x.Sure));
        Assert.All(sure, x => Assert.Equal(b.Id, x.CanonicalId));
        Assert.Equal(new[] { a.Id, c.Id }, sure.Select(x => x.DuplicateId).Order());
    }

    [Fact] // Р145: резал ли протокол имена, по базе не видно — пару решает человек
    public async Task TruncatedName_IsOfferedAsDoubtful_FullNameIsCanonical()
    {
        await using var db = CreateDb(nameof(TruncatedName_IsOfferedAsDoubtful_FullNameIsCanonical));
        var full = new Club { Name = "СШОР \"Академия спорта\" Воскресенск" };
        var cut = new Club { Name = "СШОР \"Академия спорта\" Воскрес" };
        db.AddRange(cut, full);
        await db.SaveChangesAsync();

        var pair = Assert.Single((await new ClubDedupService(db).FindCandidatesAsync()).Candidates);
        Assert.Equal(("truncated", false, full.Id, cut.Id), (pair.Heuristic, pair.Sure, pair.CanonicalId, pair.DuplicateId));
    }

    // ── Эвристика name-en: латинское Name = NameEn ивритского клуба ──────────

    [Fact]
    public async Task NameEnHeuristic_LatinNameMatchesHebrewClubNameEn_Sure()
    {
        // Р108, реальный случай 18.11.2026: «Bnei Herzeliya» (1262) — дубль «בני הרצליה»
        // (439, NameEn = «Bnei Herzeliya»); same-name сравнивал Name с Name и пару не видел.
        // Канон — ивритская запись, даже если у латинского дубля результатов больше.
        await using var db = CreateDb(nameof(NameEnHeuristic_LatinNameMatchesHebrewClubNameEn_Sure));
        var hebrew = new Club { Name = "בני הרצליה", NameEn = "Bnei Herzeliya" };
        var latin = new Club { Name = "BNEI  herzeliya" };   // регистр и пробелы — через Normalize
        var comp = NewCompetition();
        var style = new Style { Name = "Freestyle" };
        var s = new Swimmer { LastName = "A", FirstName = "A", BirthYear = 2010 };
        db.AddRange(hebrew, latin, comp, style, s);
        db.Results.AddRange(
            NewResult(s, hebrew, comp, style),
            NewResult(s, latin, comp, style, "100"),
            NewResult(s, latin, comp, style, "200"));
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        var cand = Assert.Single(report.Candidates);
        Assert.Equal("name-en", cand.Heuristic);
        Assert.True(cand.Sure);
        Assert.Equal(hebrew.Id, cand.CanonicalId);
        Assert.Equal(latin.Id, cand.DuplicateId);
    }

    [Fact]
    public async Task NameEnHeuristic_AmbiguousNameEn_NotProposed()
    {
        // Тот же NameEn у двух ивритских клубов — неясно, к кому клеить латинский: не предлагаем.
        await using var db = CreateDb(nameof(NameEnHeuristic_AmbiguousNameEn_NotProposed));
        db.AddRange(
            new Club { Name = "מכבי חיפה", NameEn = "Maccabi Haifa" },
            new Club { Name = "מכבי חיפה שחייה", NameEn = "Maccabi Haifa" },
            new Club { Name = "Maccabi Haifa" },
            new Club { Name = "Hapoel Haifa" },                         // NameEn-соответствия нет
            new Club { Name = "Bnei Herzeliya", NameEn = "Bnei Herzeliya" }); // канон не ивритский
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        Assert.DoesNotContain(report.Candidates, c => c.Heuristic == "name-en");
    }

    // ── Эвристика word-order: те же слова в другом порядке ───────────────────

    [Theory]
    [InlineData("SWIM TLV", "TLV SWIM")]
    [InlineData("Swimming Eilat", "Eilat Swimming")]
    [InlineData("swim  tlv", "TLV Swim")]   // регистр и двойной пробел не мешают
    public async Task WordOrderHeuristic_PermutedWords_Unsure(string a, string b)
    {
        await using var db = CreateDb($"{nameof(WordOrderHeuristic_PermutedWords_Unsure)}_{a}_{b}");
        var big = new Club { Name = a };
        var small = new Club { Name = b };
        var comp = NewCompetition();
        var style = new Style { Name = "Freestyle" };
        var s = new Swimmer { LastName = "A", FirstName = "A", BirthYear = 2010 };
        db.AddRange(big, small, comp, style, s);
        db.Results.AddRange(
            NewResult(s, big, comp, style),
            NewResult(s, big, comp, style, "100"),
            NewResult(s, small, comp, style, "200"));
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        var cand = Assert.Single(report.Candidates);
        Assert.Equal("word-order", cand.Heuristic);
        Assert.False(cand.Sure);                     // порядок слов может нести смысл
        Assert.Equal(big.Id, cand.CanonicalId);
        Assert.Equal(small.Id, cand.DuplicateId);
    }

    [Fact]
    public async Task WordOrderHeuristic_SameNameTwinIsNotChained()
    {
        // «SWIM TLV» ×2 (same-name) + «TLV SWIM»: дубль same-name не должен стать
        // каноном word-order-пары, иначе получится цепочка склеек A→B→C.
        await using var db = CreateDb(nameof(WordOrderHeuristic_SameNameTwinIsNotChained));
        var a = new Club { Name = "SWIM TLV" };
        var b = new Club { Name = "SWIM TLV" };
        var c = new Club { Name = "TLV SWIM" };
        var comp = NewCompetition();
        var style = new Style { Name = "Freestyle" };
        var s = new Swimmer { LastName = "A", FirstName = "A", BirthYear = 2010 };
        db.AddRange(a, b, c, comp, style, s);
        db.Results.AddRange(
            NewResult(s, a, comp, style),
            NewResult(s, b, comp, style, "100"),
            NewResult(s, b, comp, style, "200"),
            NewResult(s, c, comp, style, "400"));
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        // b больше всех результатов — канон same-name; a — его дубль, c — дубль word-order.
        Assert.Equal(2, report.Candidates.Count);
        Assert.All(report.Candidates, x => Assert.Equal(b.Id, x.CanonicalId));
        Assert.DoesNotContain(report.Candidates, x => x.CanonicalId == a.Id || x.CanonicalId == c.Id);
    }

    [Fact]
    public async Task WordOrderAndSameName_DifferentClubs_NotMerged()
    {
        await using var db = CreateDb(nameof(WordOrderAndSameName_DifferentClubs_NotMerged));
        db.AddRange(
            new Club { Name = "SWIM TLV" },
            new Club { Name = "SWIM EILAT" },            // другой набор слов
            new Club { Name = "Swimming Eilat" },
            new Club { Name = "Hapoel Eilat" },
            new Club { Name = "הפועל ג׳מים אילת" },
            new Club { Name = "הפועל ג'ימס אילת" },      // другая буква — не гереш/апостроф
            new Club { Name = "Eilat" },                 // однословные не переставляются
            new Club { Name = "Hapoel Haifa Swim" });
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        Assert.DoesNotContain(report.Candidates, c => c.Heuristic is "same-name" or "word-order");
    }

    // ── Эвристика 1: мусорный суффикс ────────────────────────────────────────

    [Fact]
    public void StripGarbageTail_RemovesKnownTails()
    {
        Assert.Equal("הפועל דולפין נתניה", ClubDedupService.StripGarbageTail("הפועל דולפין נתניה DNS"));
        Assert.Equal("הפועל דולפין נתניה", ClubDedupService.StripGarbageTail("הפועל דולפין נתניה 4.4 SW /"));
        Assert.Equal("SWIM TLV", ClubDedupService.StripGarbageTail("SWIM TLV 8.3 SW /"));
        Assert.Equal("SWIM TLV", ClubDedupService.StripGarbageTail("SWIM TLV NS"));
        Assert.Equal("אקוותיקים", ClubDedupService.StripGarbageTail("אקוותיקים 10.2 SW / DNF"));
        // Без хвоста — без изменений (в т.ч. цифры не в хвосте).
        Assert.Equal("Maccabi 2000", ClubDedupService.StripGarbageTail("Maccabi 2000"));
    }

    [Fact]
    public async Task SuffixHeuristic_PairsGarbageWithCleanClub_Sure()
    {
        await using var db = CreateDb(nameof(SuffixHeuristic_PairsGarbageWithCleanClub_Sure));
        var clean = new Club { Name = "הפועל דולפין נתניה" };
        var garbage = new Club { Name = "הפועל דולפין נתניה DNS" };
        db.AddRange(clean, garbage);
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        var cand = Assert.Single(report.Candidates);
        Assert.Equal("suffix", cand.Heuristic);
        Assert.True(cand.Sure);
        Assert.Equal(clean.Id, cand.CanonicalId);   // канон — чистое название
        Assert.Equal(garbage.Id, cand.DuplicateId);
    }

    [Fact]
    public async Task SuffixHeuristic_NoCleanCounterpart_NoCandidate()
    {
        await using var db = CreateDb(nameof(SuffixHeuristic_NoCleanCounterpart_NoCandidate));
        db.Add(new Club { Name = "SWIM TLV 8.3 SW /" }); // «чистого» SWIM TLV нет
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        Assert.Empty(report.Candidates);
    }

    // ── Эвристика 2: пересечение пловцов (кросс-скрипт) ──────────────────────

    [Fact]
    public async Task SwimmerOverlap_CrossScriptPair_HebrewIsCanonical()
    {
        await using var db = CreateDb(nameof(SwimmerOverlap_CrossScriptPair_HebrewIsCanonical));
        var hebrew = new Club { Name = "הפועל דולפין נתניה" };
        var latin = new Club { Name = "Hapoel Dolphine Netanya" };
        var comp = NewCompetition();
        var style = new Style { Name = "Freestyle" };
        db.AddRange(hebrew, latin, comp, style);

        // Три общих пловца: приписаны к ивритскому клубу, но плавали за латинский
        // (EN-протокол Maccabiah). Латинский клуб меньше — 3 из 3 = 100% ≥ 30%.
        for (var i = 0; i < 3; i++)
        {
            var s = new Swimmer { LastName = $"Swimmer{i}", FirstName = "X", BirthYear = 2010, Club = hebrew };
            db.Add(s);
            db.Results.Add(NewResult(s, hebrew, comp, style, "50"));
            db.Results.Add(NewResult(s, latin, comp, style, "100"));
        }
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        var cand = Assert.Single(report.Candidates, c => c.Heuristic == "swimmers");
        Assert.False(cand.Sure);
        Assert.Equal(hebrew.Id, cand.CanonicalId);  // кросс-скрипт: канон — ивритская запись
        Assert.Equal(latin.Id, cand.DuplicateId);
        Assert.Equal(3, cand.SharedSwimmers);
    }

    [Fact]
    public async Task SwimmerOverlap_BelowThreshold_NoCandidate()
    {
        await using var db = CreateDb(nameof(SwimmerOverlap_BelowThreshold_NoCandidate));
        var a = new Club { Name = "Club Alpha" };
        var b = new Club { Name = "Club Beta" };
        var comp = NewCompetition();
        var style = new Style { Name = "Freestyle" };
        db.AddRange(a, b, comp, style);

        // По 10 пловцов в каждом, общих только 2 (< 3 минимум).
        for (var i = 0; i < 10; i++)
        {
            var sa = new Swimmer { LastName = $"A{i}", FirstName = "X", BirthYear = 2010, Club = a };
            var sb = new Swimmer { LastName = $"B{i}", FirstName = "X", BirthYear = 2010, Club = b };
            db.AddRange(sa, sb);
            if (i < 2) db.Results.Add(NewResult(sa, b, comp, style, $"{i}"));
        }
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        Assert.DoesNotContain(report.Candidates, c => c.Heuristic == "swimmers");
    }

    // ── Эвристика 3: Левенштейн ≤ 1 внутри одного скрипта ────────────────────

    [Fact]
    public async Task Levenshtein_TypoWithinSameScript_Candidate()
    {
        await using var db = CreateDb(nameof(Levenshtein_TypoWithinSameScript_Candidate));
        db.AddRange(
            new Club { Name = "Maccabi Haifa" },
            new Club { Name = "Macabi Haifa" },      // dist 1 — кандидат
            new Club { Name = "Hapoel Haifa" });     // dist > 1 — шум, не показываем
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        var cand = Assert.Single(report.Candidates);
        Assert.Equal("levenshtein", cand.Heuristic);
        Assert.False(cand.Sure);
    }

    [Fact]
    public async Task Levenshtein_CrossScript_NotCompared()
    {
        await using var db = CreateDb(nameof(Levenshtein_CrossScript_NotCompared));
        // Разные скрипты Левенштейном не сравниваются (их ловит пересечение пловцов).
        db.AddRange(new Club { Name = "מכבי" }, new Club { Name = "Mkbi" });
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        Assert.Empty(report.Candidates);
    }

    // ── Один клуб — дублем максимум в одной паре ─────────────────────────────

    [Fact]
    public async Task SameDuplicate_OfferedInOnePairOnly_HigherConfidenceWins()
    {
        await using var db = CreateDb(nameof(SameDuplicate_OfferedInOnePairOnly_HigherConfidenceWins));
        var hebrew = new Club { Name = "הפועל נתניה" };
        var latin = new Club { Name = "Hapoel Netanya" };
        var typo = new Club { Name = "Hapoel Netanyb" };
        var comp = NewCompetition();
        var style = new Style { Name = "Freestyle" };
        db.AddRange(hebrew, latin, typo, comp, style);

        // latin — дубль и по пересечению пловцов (с hebrew), и по Левенштейну (с typo,
        // у которого больше результатов). Должна остаться одна пара — swimmers.
        for (var i = 0; i < 3; i++)
        {
            var s = new Swimmer { LastName = $"S{i}", FirstName = "X", BirthYear = 2010, Club = hebrew };
            db.Add(s);
            db.Results.Add(NewResult(s, latin, comp, style, $"{50 + i}"));
        }
        var t = new Swimmer { LastName = "T", FirstName = "X", BirthYear = 2011, Club = typo };
        db.Add(t);
        foreach (var d in new[] { "50", "100", "200", "400" })
        {
            db.Results.Add(NewResult(t, typo, comp, style, d));
        }
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        var withLatinAsDup = report.Candidates.Where(c => c.DuplicateId == latin.Id).ToList();
        var cand = Assert.Single(withLatinAsDup);
        Assert.Equal("swimmers", cand.Heuristic);   // более уверенная эвристика победила
    }

    // ── Исключения: синтетика и псевдоклубы ──────────────────────────────────

    [Fact]
    public async Task SynthAndPseudoClubs_Excluded()
    {
        await using var db = CreateDb(nameof(SynthAndPseudoClubs_Excluded));
        db.AddRange(
            new Club { Name = "SYNTH Club 1" },
            new Club { Name = "SYNTH Club 2" },              // лев-дистанция 1, но синтетика
            new Club { Name = "Israel", IsPseudo = true },   // флаг ставит импорт по Countries
            new Club { Name = "Israek" });                   // dist 1 к псевдоклубу — не кандидат
        await db.SaveChangesAsync();

        var report = await new ClubDedupService(db).FindCandidatesAsync();

        Assert.Empty(report.Candidates);
        Assert.Equal(1, report.RealClubs);           // SYNTH% и псевдоклубы не считаются реальными
    }
}
