using Swimm.Parsing.Parsers.SplashMeetManager;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Колонка команд, напечатанная сплошным абзацем (PDF правили руками): слова перетекают в соседнюю строку.
/// Образец — Mad Wave Москва 2026, с. 58 и 121; названия здесь выдуманы.
/// </summary>
public class SplashFlowedColumnsTests
{
    private const string A = "СШ \"Альфа\" г.Тестоград";
    private const string B = "МАП отд. \"Бета\" г.Тестоград";
    private const string C = "СШОР \"Гамма Дельта\" г.Пробный";
    private const string D = "СШ г.Дальний";

    private static readonly HashSet<string> Known = [A, B, C, D];

    // ── слова ────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void WordsAreReturned_ThroughSeveralLinesInARow()
    {
        var restored = SplashWordFlow.Restore(
            ["СШ \"Альфа\" г.Тестоград МАП", "отд. \"Бета\" г.Тестоград СШОР \"Гамма", "Дельта\" г.Пробный СШ", "г.Дальний"], Known);

        Assert.Equal([A, B, C, D], restored);
    }

    [Fact]
    public void IntactLines_StayAsPrinted()
    {
        string[] printed = [A, "Клуб, которого нет больше нигде", D, D, B];
        Assert.Equal(printed, SplashWordFlow.Restore(printed, Known));
    }

    [Fact]
    public void WordIsNotMoved_WhenOnlyOneOfTwoLinesBecomesKnown()
    {
        // «СШ "Альфа" г.Тестоград» узнали бы, но «МАП Неизвестный» — нет: гадать не берёмся.
        string[] printed = [A + " МАП", "Неизвестный г.Дальний"];
        Assert.Equal(printed, SplashWordFlow.Restore(printed, Known));
    }

    [Fact]
    public void KnownLine_DoesNotGiveItsWordsAway()
    {
        // Оба прочтения из известных названий — остаётся напечатанное.
        HashSet<string> known = ["СШ Луч", "СШ Луч МАП", "Волна", "МАП Волна"];
        Assert.Equal(["СШ Луч МАП", "Волна"], SplashWordFlow.Restore(["СШ Луч МАП", "Волна"], known));
    }

    // ── страница целиком: от букв до ячеек ───────────────────────────────────────────────────

    private const double TeamX = 278, TimeX = 484;

    private static IEnumerable<SplashGlyph> Print(double x, double y, string text) =>
        text.Select((ch, i) => new SplashGlyph(x + i * 4, x + (i + 1) * 4, y, ch.ToString(), false, 9));

    /// <summary>Обычная страница: Splash печатает строку за строкой.</summary>
    private static List<SplashGlyph> RowByRow(params string[] teams) =>
        teams.SelectMany((team, i) => Print(31, 700 - i * 11, $"{i + 1}.")
            .Concat(Print(TeamX, 700 - i * 11, team))
            .Concat(Print(TimeX, 700 - i * 11, "31.8" + i))).ToList();

    /// <summary>Правленая страница: сначала всё без команд, потом команды одним абзацем со своим шагом строк.</summary>
    private static List<SplashGlyph> TeamsAsBlock(params string[] teams) =>
        teams.SelectMany((_, i) => Print(31, 700 - i * 11, $"{i + 1}.").Concat(Print(TimeX, 700 - i * 11, "31.8" + i)))
            .Concat(teams.SelectMany((team, i) => Print(TeamX, 700 - i * 11.2, team))).ToList();

    private static List<string> Teams(SplashPage page) =>
        page.Lines.Select(l => l.Cells.Single(c => c.X == TeamX).Text).ToList();

    [Fact]
    public void FlowedColumn_IsRepairedFromNamesPrintedElsewhereInTheFile()
    {
        var pages = SplashPageReader.Build([
            RowByRow(A, B, C, D),
            TeamsAsBlock("СШ \"Альфа\" г.Тестоград МАП", "отд. \"Бета\" г.Тестоград", D),
        ]);

        Assert.Equal([A, B, D], Teams(pages[1]));
        Assert.Equal(["1.", "2.", "3."], pages[1].Lines.Select(l => l.Cells[0].Text));
        Assert.All(pages, p => Assert.Empty(p.Notes));
    }

    [Fact]
    public void NameSeenOnlyInFlowedColumn_IsKeptAndReported()
    {
        var pages = SplashPageReader.Build([RowByRow(A, B, D), TeamsAsBlock(A, "Клуб Один г.Дальний", D)]);

        Assert.Equal([A, "Клуб Один г.Дальний", D], Teams(pages[1]));
        var note = Assert.Single(pages[1].Notes);
        Assert.Equal((2, "Клуб Один г.Дальний"), (note.Page, note.Text));
    }

    [Fact]
    public void OrdinaryTable_IsNeverTouched()
    {
        // Те же слова, но напечатаны построчно: это название, а не перетёкший абзац.
        string[] teams = [A + " МАП", "отд. \"Бета\" г.Тестоград", D];
        var pages = SplashPageReader.Build([RowByRow(A, B, D), RowByRow(teams)]);

        Assert.Equal(teams, Teams(pages[1]));
        Assert.Empty(pages[1].Notes);
    }
}
