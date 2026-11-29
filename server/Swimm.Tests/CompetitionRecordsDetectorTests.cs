using Swimm.Application.Mapping;
using Xunit;
using Record = Swimm.Domain.Entities.Record;
using Swimm.Domain.Entities;

namespace Swimm.Tests;

/// <summary>Тесты чистого детектора «новых рекордов» соревнования (образец — PointRulesClubsScoringTests).</summary>
public class CompetitionRecordsDetectorTests
{
    private static Record Rec(string category, string ageKey, string time,
        string style = "backstroke", string distance = "50m", string gender = "male", string pool = "50m") => new()
    {
        RegionType = "country", RegionCode = "ISR",
        Category = category, AgeKey = ageKey,
        Gender = gender, PoolType = pool, Style = style, Distance = distance,
        Time = time, HolderName = "Holder"
    };

    private static RecordCandidateRow Row(int timeMs, int? birthYear = 2016, string time = "00:40.00",
        string style = "backstroke", string distance = "50", string gender = "male", string pool = "50m",
        bool isMasters = false, long resultId = 1, string ageGroup = "") => new(
        resultId, 100, "First", "Last", "Club", style, distance, gender, pool,
        birthYear, new DateTime(2026, 7, 15, 0, 0, 0, DateTimeKind.Utc), timeMs, time, 1, isMasters,
        ageGroup);

    [Fact]
    public void BeatsAgeRecord_ByComputedAge()
    {
        // 2026 - 2016 = возраст 10; рекорд Age 10 = 45.00, заплыв 40.00 — побит.
        var result = CompetitionRecordsDetector.Detect(
            [Rec("age", "10", "45.00")], [Row(40_000)]);

        var dto = Assert.Single(result);
        Assert.Equal("Age 10 record", dto.Kind);
        Assert.Equal(1, dto.ResultId);
    }

    /// <summary>
    /// И-55 (comp 1772, 200 вольным девушки 14-15, заплыв 1): сбой хронометража, строки
    /// помечены. Решение Влада 25.10.2026 (Р76): рекорд, который заявляет помеченная строка,
    /// показываем с её причиной, но чистый рекорд той же клетки он не вытесняет.
    /// </summary>
    [Fact]
    public void FlaggedRow_RecordShownWithReason_CleanRecordKept()
    {
        var age14 = Rec("age", "14", "02:01.35", style: "freestyle", distance: "200m", gender: "female", pool: "25m");
        var flagged = Row(114_380, birthYear: 2012, time: "01:54.38", style: "freestyle", distance: "200",
            gender: "female", pool: "25m", resultId: 6133775) with { SuspectReason = "manual" };
        var clean = Row(119_000, birthYear: 2012, time: "01:59.00", style: "freestyle", distance: "200",
            gender: "female", pool: "25m", resultId: 7);

        var result = CompetitionRecordsDetector.Detect([age14], [flagged, clean]);

        // Чистый 01:59.00 — рекорд как был (раньше помеченный быстрее его бы «съел»).
        Assert.Contains(result, r => r.ResultId == 7 && r.SuspectReason is null);
        // Помеченный — тоже в списке, с причиной: витрина рисует чип и не считает его.
        var shown = Assert.Single(result, r => r.ResultId == 6133775);
        Assert.Equal("manual", shown.SuspectReason);
        Assert.Equal("Age 14 record", shown.Kind);
    }

    [Fact]
    public void FlaggedRow_SlowerThanCleanRecordOfSameCell_NotShown()
    {
        var rec = Rec("age", "10", "45.00");
        var clean = Row(40_000, resultId: 1);
        var flagged = Row(42_000, resultId: 2) with { SuspectReason = "manual" };

        var result = CompetitionRecordsDetector.Detect([rec], [clean, flagged]);

        Assert.Equal(1, Assert.Single(result).ResultId);
    }

    /// <summary>
    /// Реальный случай, на котором ось всплыла: מיה גרינברג, 2015 г.р., 50 брассом 39.02 на
    /// старте 31/10/2025. По календарю (ось федерации) ей 10, по сезону 2025/26 — 11, и
    /// сверка попадает в РАЗНЫЕ ступени справочника. Осень — единственное место, где оси
    /// расходятся, поэтому тесты держат именно эту дату.
    /// </summary>
    private static RecordCandidateRow AutumnMaya() =>
        Row(39_020, birthYear: 2015, time: "00:39.02", style: "breaststroke",
            gender: "female", pool: "25m") with { CompetitionDate = new DateTime(2025, 10, 31) };

    private static Record[] MayaSteps() =>
    [
        Rec("age", "10", "39.85", style: "breaststroke", gender: "female", pool: "25m"),
        Rec("age", "11", "37.38", style: "breaststroke", gender: "female", pool: "25m")
    ];

    [Fact]
    public void AutumnSwim_CalendarAxis_HitsFederationStep()
    {
        // Ось по умолчанию — календарная, как ведёт справочник федерация: ступень Age 10,
        // 39.02 быстрее 39.85 → рекорд.
        var dto = Assert.Single(CompetitionRecordsDetector.Detect(MayaSteps(), [AutumnMaya()]));
        Assert.Equal("Age 10 record", dto.Kind);
    }

    [Fact]
    public void AutumnSwim_SeasonAxis_HitsOurStep()
    {
        // Сезонная ось (наш возраст в сезоне): ступень Age 11, её рекорд 37.38 быстрее —
        // рекорда нет. Ступень Age 10 при этом НЕ проверяется вовсе, она уже чужая.
        Assert.Empty(CompetitionRecordsDetector.Detect(
            MayaSteps(), [AutumnMaya()], RecordAgeAxis.Season));

        var slowerEleven = new[] { Rec("age", "11", "39.50", style: "breaststroke", gender: "female", pool: "25m") };
        var dto = Assert.Single(CompetitionRecordsDetector.Detect(
            slowerEleven, [AutumnMaya()], RecordAgeAxis.Season));
        Assert.Equal("Age 11 record", dto.Kind);
    }

    [Fact]
    public void SummerSwim_BothAxes_Agree()
    {
        // С января по август год окончания сезона совпадает с календарным, поэтому ось
        // ничего не меняет — и настройку в это время можно крутить безнаказанно.
        var records = new[] { Rec("age", "10", "45.00") };

        Assert.Single(CompetitionRecordsDetector.Detect(records, [Row(40_000)], RecordAgeAxis.Calendar));
        Assert.Single(CompetitionRecordsDetector.Detect(records, [Row(40_000)], RecordAgeAxis.Season));
    }

    [Theory]
    [InlineData("calendar", RecordAgeAxis.Calendar)]
    [InlineData("season", RecordAgeAxis.Season)]
    [InlineData("Season", RecordAgeAxis.Season)]
    [InlineData(" season ", RecordAgeAxis.Season)]
    [InlineData("", RecordAgeAxis.Calendar)]
    [InlineData("сезонная", RecordAgeAxis.Calendar)]
    [InlineData(null, RecordAgeAxis.Calendar)]
    public void AxisSetting_ParsesValue_UnknownFallsBackToCalendar(string? raw, RecordAgeAxis expected)
        => Assert.Equal(expected, RecordAgeAxisSetting.Parse(raw));

    [Fact]
    public void AxisSetting_ReadsFromSettingsService_DefaultsToCalendar()
    {
        Assert.Equal(RecordAgeAxis.Calendar, RecordAgeAxisSetting.From(new SettingsStub()));
        Assert.Equal(RecordAgeAxis.Season, RecordAgeAxisSetting.From(
            new SettingsStub(new() { ["RecordAgeAxis"] = "season" })));

        // Настройки нет вовсе (изолированный вызов) — тоже ось федерации.
        Assert.Equal(RecordAgeAxis.Calendar, RecordAgeAxisSetting.From(null));
    }

    private sealed class SettingsStub : Swimm.Application.Abstractions.ISettingsService
    {
        private readonly Dictionary<string, string> _values;
        public SettingsStub(Dictionary<string, string>? values = null) => _values = values ?? new();
        public IReadOnlyList<Swimm.Application.Dtos.AdminSetting> GetAll() => [];
        public Swimm.Application.Dtos.AdminSetting? Get(string key) => null;
        public T GetValue<T>(string key, T fallback) =>
            _values.TryGetValue(key, out var raw) ? (T)Convert.ChangeType(raw, typeof(T)) : fallback;
        public bool Update(string key, string newValue) { _values[key] = newValue; return true; }
    }

    [Fact]
    public void EqualTime_CountsAsRecord()
    {
        // Семантика клиента isRecordTime: время ≤ рекорда — рекорд.
        var result = CompetitionRecordsDetector.Detect(
            [Rec("age", "10", "40.00")], [Row(40_000)]);
        Assert.Single(result);
    }

    [Fact]
    public void SlowerTime_NoRecord()
    {
        var result = CompetitionRecordsDetector.Detect(
            [Rec("age", "10", "39.00")], [Row(40_000)]);
        Assert.Empty(result);
    }

    [Fact]
    public void AxisMismatch_PoolStyleDistanceGender_NoRecord()
    {
        var records = new[]
        {
            Rec("age", "10", "45.00", pool: "25m"),
            Rec("age", "10", "45.00", style: "freestyle"),
            Rec("age", "10", "45.00", distance: "100m"),
            Rec("age", "10", "45.00", gender: "female"),
        };
        Assert.Empty(CompetitionRecordsDetector.Detect(records, [Row(40_000)]));
    }

    [Fact]
    public void OpenKey_MatchedRegardlessOfAge()
    {
        // open (AgeKey="") проверяется независимо от возраста — там и живёт национальный рекорд.
        var records = new[] { Rec("open", "", "41.00") };
        var result = CompetitionRecordsDetector.Detect(records, [Row(40_000, birthYear: null)]);

        var dto = Assert.Single(result);
        Assert.Equal("Open record", dto.Kind);
    }

    [Fact]
    public void LegacyNationalKey_Ignored()
    {
        // Ось ("age","ISR") — набор legacy-RecordsSeeder, который импортом не обновлялся и
        // протух вместе с ошибками старого парсера: заплыв 41.93 на 50 спине «бил» там
        // национальный 53.60 (время стометровки, заехавшее в полтинник). Ось убрана —
        // такие записи, даже если сид их воскресит, больше не дают рекордов.
        var records = new[] { Rec("age", "ISR", "42.00") };
        Assert.Empty(CompetitionRecordsDetector.Detect(records, [Row(40_000, birthYear: null)]));
    }

    [Fact]
    public void Masters_UsesRangeAgeKey()
    {
        // 2026 - 1998 = 28 → диапазон 25-29; обычный age-ключ не проверяется.
        var records = new[] { Rec("masters", "25-29", "45.00"), Rec("age", "28", "45.00") };
        var result = CompetitionRecordsDetector.Detect(
            records, [Row(40_000, birthYear: 1998, isMasters: true)]);

        var dto = Assert.Single(result);
        Assert.Equal("Masters 25-29", dto.Kind);
    }

    [Fact]
    public void FastestSwimPerAxis_Wins()
    {
        // Два заплыва бьют один рекорд — карточка одна, у более быстрого.
        var rows = new[]
        {
            Row(40_000, resultId: 1),
            Row(39_000, resultId: 2, time: "00:39.00"),
        };
        var result = CompetitionRecordsDetector.Detect([Rec("age", "10", "45.00")], rows);

        var dto = Assert.Single(result);
        Assert.Equal(2, dto.ResultId);
        Assert.Equal("00:39.00", dto.Time);
    }

    [Theory]
    [InlineData("35.64", 35_640)]
    [InlineData("02:45.46", 165_460)]
    [InlineData("1:02:45.46", 3_765_460)]
    public void ParseTimeToMs_Formats(string time, int expectedMs)
        => Assert.Equal(expectedMs, CompetitionRecordsDetector.ParseTimeToMs(time));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("1:2:3:4")]
    public void ParseTimeToMs_Garbage_ReturnsNull(string? time)
        => Assert.Null(CompetitionRecordsDetector.ParseTimeToMs(time));

    // ── Э4б: эстафеты (records-relays-plan, 22.09.2026) ──────────────────────────────

    private static RecordCandidateRow Relay(int timeMs, string gender, params int[] birthYears) =>
        Row(timeMs, birthYear: 2012, time: "01:50.00", style: "freestyle", distance: "4X50",
            gender: gender, pool: "25m") with
        {
            IsRelay = true, MemberBirthYears = birthYears, TeamName = "Maccabi Haifa A",
        };

    /// <summary>
    /// Возрастная ступень эстафеты — по САМОМУ СТАРШЕМУ участнику (2026 − 2011 = 15), а не по
    /// владельцу строки (первая нога, 2012 → 14). Держатель в карточке — команда.
    /// </summary>
    [Fact]
    public void Relay_AgeStepByOldestMember_HolderIsTeam()
    {
        var records = new[]
        {
            Rec("age", "14", "01:40.00", style: "freestyle", distance: "4X50m", gender: "mixed", pool: "25m"),
            Rec("age", "15", "01:55.00", style: "freestyle", distance: "4X50m", gender: "mixed", pool: "25m"),
        };

        var hit = Assert.Single(CompetitionRecordsDetector.Detect(records, [Relay(110_000, "mixed", 2012, 2012, 2011, 2012)]));

        Assert.Equal("Age 15 record", hit.Kind);
        Assert.Equal("Maccabi Haifa A", hit.HolderName);
    }

    /// <summary>Смешанная сверяется со смешанным рекордом, не с мужским.</summary>
    [Fact]
    public void Relay_MixedMatchesMixedOnly()
    {
        var records = new[]
        {
            Rec("open", "", "01:55.00", style: "freestyle", distance: "4X50m", gender: "male", pool: "25m"),
        };
        Assert.Empty(CompetitionRecordsDetector.Detect(records, [Relay(110_000, "mixed", 2000, 2000, 2000, 2000)]));
    }

    /// <summary>«none» — пол неизвестен: никакой метки, даже если время быстрее всего.</summary>
    [Fact]
    public void Relay_UnknownGender_NoRecord()
    {
        var records = new[]
        {
            Rec("open", "", "01:55.00", style: "freestyle", distance: "4X50m", gender: "male", pool: "25m"),
            Rec("open", "", "01:55.00", style: "freestyle", distance: "4X50m", gender: "mixed", pool: "25m"),
        };
        Assert.Empty(CompetitionRecordsDetector.Detect(records, [Relay(100_000, "none", 2000, 2000, 2000, 2000)]));
    }

    /// <summary>Год рождения хоть одной ноги неизвестен — возрастную ступень не угадываем, только open.</summary>
    [Fact]
    public void Relay_IncompleteRoster_OpenOnly()
    {
        var records = new[]
        {
            Rec("age", "14", "01:55.00", style: "freestyle", distance: "4X50m", gender: "female", pool: "25m"),
            Rec("open", "", "01:45.00", style: "freestyle", distance: "4X50m", gender: "female", pool: "25m"),
        };
        Assert.Empty(CompetitionRecordsDetector.Detect(records, [Relay(110_000, "female", 2012, 2012, 0, 2012)]));

        var open = Assert.Single(CompetitionRecordsDetector.Detect(records, [Relay(104_000, "female", 2012, 2012, 0, 2012)]));
        Assert.Equal("Open record", open.Kind);
    }

    // ── Р130: лестница ступеней эстафеты (сверка 16862, 29.11.2026) ─────────────────────

    private static Record MixedMedley(string category, string ageKey, string time) =>
        Rec(category, ageKey, time, style: "individual_medley", distance: "4X100m", gender: "mixed", pool: "50m");

    private static RecordCandidateRow MedleyRelay(long resultId, int timeMs, params int[] birthYears) =>
        Row(timeMs, birthYear: birthYears.Min(), time: "04:00.00", style: "individual_medley", distance: "4X100",
            gender: "mixed", pool: "50m", resultId: resultId) with
        {
            IsRelay = true, MemberBirthYears = birthYears, TeamName = $"Team {resultId}",
        };

    /// <summary>
    /// Команда, где старшему 14 (2026 − 2012), — кандидат на ступени 14…18 и на открытый: рекорд
    /// возраста N — команда, где никому не больше N. Её 04:17.52 бьёт и национальный 4:43.23.
    /// </summary>
    [Fact]
    public void Relay_KnownRoster_CandidateForEveryStepUpTo18_AndOpen()
    {
        var records = new[]
        {
            MixedMedley("age", "18", "04:20.00"),
            MixedMedley("open", "", "04:43.23"),
        };
        // Ступень 18 — не её возраст, но 14-летние в ней законно соревнуются.
        var pairs = CompetitionRecordsDetector.DetectBest(records, [MedleyRelay(1, 257_520, 2012, 2012, 2013, 2012)]);
        Assert.Equal(2, pairs.Count);
        Assert.Contains(pairs, p => p.Rec.Category == "age" && p.Rec.AgeKey == "18");
        Assert.Contains(pairs, p => p.Rec.Category == "open");
    }

    /// <summary>
    /// 16862, эстафета 600: 14-летние 04:17.52 и 15-летние 04:22.0 — обе быстрее рекорда
    /// ступени 15, но ступень 15 у более быстрой команды 14-летних. У 15-летних — ничего.
    /// </summary>
    [Fact]
    public void Relay_FasterYoungerTeam_TakesOlderStep()
    {
        var records = new[]
        {
            MixedMedley("age", "14", "04:30.00"),
            MixedMedley("age", "15", "04:40.00"),
            MixedMedley("open", "", "04:43.23"),
        };
        var rows = new[]
        {
            MedleyRelay(1, 257_520, 2012, 2012, 2012, 2012),
            MedleyRelay(2, 262_000, 2011, 2012, 2012, 2011),
        };

        var marks = CompetitionRecordsDetector.RowMarks(records, rows);

        var top = Assert.Single(marks);
        Assert.Equal(1, top.Key);
        Assert.Equal("national", top.Value.Kind);
        Assert.Null(top.Value.Scope);
    }

    /// <summary>Детская команда, побившая открытый, — национальный рекорд, а не только ступень.</summary>
    [Fact]
    public void Relay_ChildTeam_BeatsOpen_National()
    {
        var records = new[] { MixedMedley("open", "", "04:43.23") };

        var hit = Assert.Single(CompetitionRecordsDetector.Detect(records, [MedleyRelay(1, 257_520, 2012, 2012, 2012, 2012)]));

        Assert.Equal("Open record", hit.Kind);
    }

    /// <summary>
    /// 16862: у справочника смешанной 4X100 комплекс ступени 12…18 равны открытому (4:43.23), и
    /// команда 14-летних бьёт их все. В New records — open и СВОЯ ступень (два рекорда, решение
    /// 28.10.2026), а не шесть строк «Age 14…18 record».
    /// </summary>
    [Fact]
    public void Detect_LadderCollapsedToOwnStep_OpenKept()
    {
        var records = new[]
        {
            MixedMedley("open", "", "04:43.23"),
            MixedMedley("age", "14", "04:50.00"),
            MixedMedley("age", "15", "04:50.00"),
            MixedMedley("age", "16", "04:50.00"),
            MixedMedley("age", "17", "04:50.00"),
            MixedMedley("age", "18", "04:50.00"),
        };

        var result = CompetitionRecordsDetector.Detect(records, [MedleyRelay(1, 257_520, 2012, 2012, 2012, 2012)]);

        Assert.Equal(["Age 14 record", "Open record"], result.Select(r => r.Kind).Order());
        // Бейдж строки — один, старший класс.
        var mark = Assert.Single(CompetitionRecordsDetector.RowMarks(records, [MedleyRelay(1, 257_520, 2012, 2012, 2012, 2012)]));
        Assert.Equal("national", mark.Value.Kind);
    }

    /// <summary>Превью импорта и карточка сводят лестницу одинаково: одна пара на класс.</summary>
    [Fact]
    public void OnePerClass_KeepsLowestStepPerClass()
    {
        var records = new[]
        {
            MixedMedley("open", "", "04:43.23"),
            MixedMedley("age", "15", "04:50.00"),
            MixedMedley("age", "16", "04:50.00"),
        };
        var pairs = CompetitionRecordsDetector.OnePerClass(
            CompetitionRecordsDetector.DetectBest(records, [MedleyRelay(1, 257_520, 2012, 2012, 2012, 2012)]));

        Assert.Equal(2, pairs.Count);
        Assert.Contains(pairs, p => p.Rec.Category == "age" && p.Rec.AgeKey == "15");
    }

    /// <summary>Неизвестный год рождения одной ноги — лестницы нет, только открытый (как было).</summary>
    [Fact]
    public void Relay_IncompleteRoster_NoLadder()
    {
        var records = new[] { MixedMedley("age", "18", "04:50.00") };
        Assert.Empty(CompetitionRecordsDetector.Detect(records, [MedleyRelay(1, 257_520, 2012, 0, 2012, 2012)]));
    }

    // ── Бейдж строки /api/results (RowMarks, вариант A, 29.11.2026) ─────────────────────

    [Fact]
    public void RowMarks_CategoryMapsToBadgeKind()
    {
        var age = CompetitionRecordsDetector.RowMarks([Rec("age", "10", "45.00")], [Row(40_000, resultId: 1)]);
        Assert.Equal(("age", "10"), (age[1].Kind, age[1].Scope));

        var masters = CompetitionRecordsDetector.RowMarks(
            [Rec("masters", "25-29", "45.00")], [Row(40_000, birthYear: 1998, isMasters: true, resultId: 2)]);
        Assert.Equal(("masters", "25-29"), (masters[2].Kind, masters[2].Scope));

        var open = CompetitionRecordsDetector.RowMarks([Rec("open", "", "45.00")], [Row(40_000, resultId: 3)]);
        Assert.Equal(("national", (string?)null), (open[3].Kind, open[3].Scope));
    }

    /// <summary>Два заплыва бьют один рекорд — бейдж только у быстрейшего; ничья — у первого, как у DetectBest.</summary>
    [Fact]
    public void RowMarks_OnlyFastestGetsBadge_TieGoesToFirst()
    {
        var rec = Rec("age", "10", "45.00");

        var marks = CompetitionRecordsDetector.RowMarks([rec], [Row(40_000, resultId: 1), Row(39_000, resultId: 2)]);
        Assert.Equal([2L], marks.Keys);

        var tie = CompetitionRecordsDetector.RowMarks([rec], [Row(39_000, resultId: 5), Row(39_000, resultId: 6)]);
        Assert.Equal([5L], tie.Keys);
    }

    /// <summary>
    /// Строке, обогнанной в старшем классе, остаётся младший: 13-летний не взял открытый
    /// (его взял старший), но свою ступень держит.
    /// </summary>
    [Fact]
    public void RowMarks_SeniorClassPerRow_YoungerKeepsOwnStep()
    {
        var records = new[] { Rec("open", "", "42.00"), Rec("age", "13", "45.00") };
        var adult = Row(39_000, birthYear: 2000, resultId: 1);
        var kid = Row(41_000, birthYear: 2013, resultId: 2);

        var marks = CompetitionRecordsDetector.RowMarks(records, [adult, kid]);

        Assert.Equal("national", marks[1].Kind);
        Assert.Equal(("age", "13"), (marks[2].Kind, marks[2].Scope));
    }

    /// <summary>
    /// Помеченная ошибка протокола бейджа не получает (Р76) и чистого не вытесняет: бейдж у
    /// чистой строки, хоть она и медленнее.
    /// </summary>
    [Fact]
    public void RowMarks_SuspectRow_NoBadge_CleanKeepsIt()
    {
        var rec = Rec("age", "10", "45.00");
        var suspect = Row(30_000, resultId: 1) with { SuspectReason = "manual" };
        var clean = Row(40_000, resultId: 2);

        var marks = CompetitionRecordsDetector.RowMarks([rec], [suspect, clean]);

        Assert.Equal([2L], marks.Keys);
    }

    /// <summary>Эстафета: ступень бейджа — по старшему участнику, не по владельцу строки.</summary>
    [Fact]
    public void RowMarks_Relay_StepByOldestMember()
    {
        var records = new[] { MixedMedley("age", "15", "04:40.00") };
        var team = MedleyRelay(1, 262_000, 2012, 2012, 2011, 2012);

        var marks = CompetitionRecordsDetector.RowMarks(records, [team]);

        Assert.Equal(("age", "15"), (marks[1].Kind, marks[1].Scope));
    }
}
