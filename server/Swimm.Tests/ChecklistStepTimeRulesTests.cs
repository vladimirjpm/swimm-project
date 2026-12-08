using Swimm.Application.Mapping;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Подписи «⏱ …» у шагов чек-листа /Admin/Competitions (просьба Влада 06.12.2026): время шагов,
/// которые ходят на loglig, — число запросов × общая пауза, поэтому меняется вместе с настройкой.
/// </summary>
public class ChecklistStepTimeRulesTests
{
    [Theory]
    [InlineData(2, "≈ 70 с – 4 мин")]
    [InlineData(5, "≈ 35 с")]
    // 08.12.2026: страницы заплывов после импорта не читаются (игроки по строкам — ночью на проде).
    [InlineData(9, "≈ 30 с – 3 мин · чемпионат ≈ 12 мин")]
    public void LogligSteps_AtDefaultPause(int step, string expected) =>
        Assert.Equal(expected, ChecklistStepTimeRules.For(step, OutboundPaceRules.DefaultGapMs));

    [Fact]
    public void LongerPause_MakesLogligStepsLonger()
    {
        Assert.Equal("≈ 60 с", ChecklistStepTimeRules.For(5, 10_000));
        Assert.Equal("≈ 50 с – 5 мин · чемпионат ≈ 20 мин", ChecklistStepTimeRules.For(9, 10_000));
    }

    [Fact]
    public void ZeroPause_StillTakesRequestTime() =>
        Assert.Equal("≈ 5 с", ChecklistStepTimeRules.For(5, 0));

    [Fact]
    public void EveryStepHasLabel_AndItsNoteExists()
    {
        var notes = Path.Combine(RepoRoot(), "docs", "admin-notes");
        for (var no = 1; no <= 9; no++)
        {
            Assert.False(string.IsNullOrWhiteSpace(ChecklistStepTimeRules.For(no, 6000)));
            // Значок «ⓘ» появляется только при файле справки — без него «почему» у шага пропадёт молча.
            Assert.True(File.Exists(Path.Combine(notes, ChecklistStepTimeRules.NoteKey(no) + ".md")),
                $"нет справки docs/admin-notes/{ChecklistStepTimeRules.NoteKey(no)}.md");
        }
    }

    private static string RepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (Directory.Exists(Path.Combine(dir.FullName, "docs", "admin-notes"))) return dir.FullName;
        throw new InvalidOperationException("Не нашёл docs/admin-notes выше каталога тестов.");
    }
}
