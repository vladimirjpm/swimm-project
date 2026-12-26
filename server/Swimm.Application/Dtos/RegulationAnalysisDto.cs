namespace Swimm.Application.Dtos;

/// <summary>
/// Одна находка в регламенте: почему мы предлагаем поставить (или снять) галочку.
/// </summary>
/// <param name="Flag">Что нашли: <c>medals</c> | <c>clubStanding</c> | <c>championship</c>.</param>
/// <param name="Matched">Слово регламента, по которому опознали (иврит).</param>
/// <param name="Quote">
/// Строка регламента целиком — чтобы админ прочитал сам и не верил нам на слово. Иврит в
/// PDF извлекается задом наперёд, поэтому строка уже развёрнута в читаемый вид.
/// </param>
public sealed record RegulationFindingDto(string Flag, string Matched, string Quote);

/// <summary>
/// Итог разбора регламента. Флаги — ПРЕДЛОЖЕНИЕ для галочек в панели затягивания, а не
/// решение: последнее слово за админом, поэтому рядом всегда идут цитаты.
/// </summary>
/// <param name="HasMedals">Регламент упоминает медали (מדליות) → чекбокс «Awards».</param>
/// <param name="HasClubStanding">
/// Регламент описывает клубный зачёт (דירוג מועדונים / ניקוד אגודות) → снять галочку
/// «Клубный зачёт не ведётся».
/// </param>
/// <param name="IsChampionship">Регламент чемпионата Израиля (אליפות ישראל) → 🏆.</param>
/// <param name="Findings">Находки с цитатами — по одной на каждое сработавшее слово.</param>
/// <param name="Error">Файл не удалось прочитать; остальные поля тогда пустые.</param>
/// <param name="PoolType">
/// Длина бассейна из регламента («בריכה … 50 מטר, 10 מסלולים») — <c>25m</c>/<c>50m</c>; null —
/// регламент её не называет или называет обе. Протокол loglig бассейна не пишет вовсе (И-30).
/// </param>
public sealed record RegulationAnalysisDto(
    bool HasMedals,
    bool HasClubStanding,
    bool IsChampionship,
    IReadOnlyList<RegulationFindingDto> Findings,
    string? Error = null,
    string? PoolType = null)
{
    /// <summary>Значение <see cref="RegulationFindingDto.Flag"/> находки «два клубных зачёта».</summary>
    public const string ClubDivisionsFlag = "clubDivisions";

    /// <summary>
    /// Регламент ведёт ДВА клубных зачёта — юниоров и взрослых («ניקוד יוענק לנוער במשחי הבוקר
    /// ולבוגרים במשחי הערב»). Такому старту нужно клубное правило со схемой <c>youth-adult</c>:
    /// от неё на сайте чипы «All · Youth · Adults» (И-88). Правило ставит админ.
    /// </summary>
    public bool HasClubDivisions => Findings.Any(f => f.Flag == ClubDivisionsFlag);
}

/// <summary>
/// Итог САМОСТОЯТЕЛЬНОГО забора регламента с loglig (в отличие от разбора файла, который
/// приложил админ).
/// </summary>
/// <param name="Found">Регламент найден и прочитан; иначе <paramref name="Analysis"/> пуст.</param>
/// <param name="Url">Адрес PDF на loglig — основание, которое видит админ и хранит аудит.</param>
/// <param name="Analysis">Находки анализатора; null — регламента нет или он не прочитался.</param>
/// <param name="Error">
/// Почему не получилось: «ссылки на регламент нет» — обычное дело (её ставят не всем), это
/// НЕ сбой, который стоит повторять.
/// </param>
/// <param name="Skipped">loglig.com:2053 закрыт выключателем — в loglig не ходили (09.12.2026); не «регламента нет».</param>
public sealed record RegulationFetchDto(
    bool Found,
    string? Url,
    RegulationAnalysisDto? Analysis,
    string? Error = null,
    bool Skipped = false,
    string? Source = null,
    DateTime? CheckedAt = null);

/// <summary>Откуда сохранённый разбор регламента (<c>CompetitionMeetInfo.RegulationSource</c>).</summary>
public static class RegulationSources
{
    public const string Loglig = "loglig";
    public const string Pdf = "pdf";

    /// <summary>«медали ✓ · зачёт ✗ · не чемпионат · 50m» — подпись шага «§ Регламент».</summary>
    public static string Summary(RegulationAnalysisDto a) =>
        $"медали {(a.HasMedals ? "✓" : "✗")} · зачёт {(a.HasClubStanding ? "✓" : "✗")} · " +
        (a.IsChampionship ? "чемпионат" : "не чемпионат") + (a.PoolType is { } p ? $" · {p}" : "")
        + (a.HasClubDivisions ? " · ⚠ два зачёта (правило youth-adult)" : "");

    /// <summary>«из PDF «takanon.pdf» 09.12 · медали ✓ · …» / «с loglig 09.12 · …».</summary>
    public static string Caption(RegulationAnalysisDto a, string? source, string? fileName, DateTime? at) =>
        (source == Pdf ? $"из PDF{(fileName is { Length: > 0 } ? $" «{fileName}»" : "")}" : "с loglig")
        + (at is DateTime t ? $" {t:dd.MM}" : "") + " · " + Summary(a);
}
