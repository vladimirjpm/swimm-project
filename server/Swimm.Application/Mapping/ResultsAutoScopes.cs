namespace Swimm.Application.Mapping;

/// <summary>
/// Что results-auto забирает со строки «Входящих» (решение Влада 09.12.2026: «забирать только главный один
/// или все, включая промежуточные»). Настройка <see cref="SettingKey"/>, переключатель — в панели задачи на
/// /Admin/Jobs, бейдж — в её строке. Пара к <see cref="StartListModes"/>.
/// </summary>
public static class ResultsAutoScopes
{
    public const string SettingKey = "ResultsAutoScope";

    /// <summary>«Just PDF»: только протокол (PDF loglig.com) и импорт; шаги после импорта на :2053 не идут.</summary>
    public const string Protocol = "protocol";

    /// <summary>
    /// «Full»: протокол и за ним шаги после импорта — клубный зачёт, промежуточные, игроки loglig, пол с
    /// карточек (всё на :2053; каждый — ещё и под своим тумблером и выключателем :2053).
    /// </summary>
    public const string Full = "full";

    public const string Default = Full;

    public static string Parse(string? value) =>
        value?.Trim().ToLowerInvariant() == Protocol ? Protocol : Full;

    public static string Label(string scope) => scope == Protocol ? "Just PDF" : "Full";

    /// <summary>Коротко для переключателя в панели задачи.</summary>
    public static string Hint(string scope) => scope == Protocol
        ? "Только протокол: 2 запроса за PDF на старт. Клубный зачёт, промежуточные, игроки и пол — потом вручную шагами 5–9."
        : "Протокол и за ним клубный зачёт, промежуточные, игроки loglig, пол — десятки запросов к :2053 на старт.";

    /// <summary>Заметка итога, когда шаги после импорта пропущены режимом.</summary>
    public const string SkippedText = "пропущено — режим Just PDF (ResultsAutoScope = protocol)";

    /// <summary>Переключатель для панели задачи на /Admin/Jobs.</summary>
    public static Dtos.JobModeSwitch Switch(string? stored)
    {
        var scope = Parse(stored);
        return new(SettingKey, scope, Label(scope), stored is null,
            [new(Protocol, Label(Protocol), Hint(Protocol)), new(Full, Label(Full), Hint(Full))]);
    }
}
