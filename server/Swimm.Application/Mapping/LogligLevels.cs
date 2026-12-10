using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Уровень обращений фоновых служб к <c>loglig.com:2053</c> (docs/plans/loglig-request-levels-plan.md, решения Влада
/// 10.12.2026). Одна настройка <see cref="SettingKey"/> на все службы (В11), переключатель — на /Admin/Jobs (В6).
/// <list type="bullet">
/// <item><b>1 — бережный</b> (умолчание, В4): start-list ходит слотами и только за SL дат федерации, results-auto —
/// в 20:00 и 22:00 без шагов после импорта; службы, которые ходят только на страницы заплывов и карточки пловцов
/// (loglig-rows-night, swimmer-club-check, loglig-verify, loglig-batch), не запускаются (В12).</item>
/// <item><b>2 — обычный</b>: всё как до 10.12.2026 (интервалы StartListSweepOptions и т. д.).</item>
/// </list>
/// Ручные кнопки и CLI уровень не смотрят — их держит <c>Loglig2053ManualEnabled</c> (В10).
/// </summary>
public static class LogligLevels
{
    public const string SettingKey = "LogligLevel";

    public const int Gentle = 1;
    public const int Standard = 2;
    public const int Default = Gentle;

    /// <summary>«2» — обычный; всё остальное (пусто, мусор, «3») — бережный.</summary>
    public static int Parse(string? value) => value?.Trim() == "2" ? Standard : Gentle;

    public static bool IsValid(string value) => value.Trim() is "1" or "2";

    public static int Current(ISettingsService settings) => Parse(settings.Get(SettingKey)?.Value);

    public static bool IsGentle(ISettingsService settings) => Current(settings) == Gentle;

    public static string Label(int level) => level == Standard ? "Уровень 2" : "Уровень 1";

    public static string Short(int level) => level == Standard ? "Ур. 2" : "Ур. 1";

    public static string Hint(int level) => level == Standard
        ? "Как до 10.12.2026: интервалы от прошлого забора, программа каждый раз, ночные и карточные службы работают."
        : "Минимум запросов к :2053: старт-листы слотами и только SL, результаты в 20:00 и 22:00; страницы заплывов и карточки пловцов не запрашиваются.";

    /// <summary>
    /// Итог прогона и причина в карточке службы, которую уровень 1 не запускает (В12): она ходит только на страницы
    /// заплывов и карточки пловцов.
    /// </summary>
    public const string SkippedByLevelText =
        "не запускается на уровне 1 (LogligLevel): служба ходит только на страницы заплывов и карточки пловцов :2053";

    /// <summary>Службы, которые на уровне 1 не запускаются (В12): ходят только на страницы заплывов и карточки пловцов.</summary>
    public static readonly IReadOnlySet<string> Level1SkippedJobs = new HashSet<string>
    {
        JobNames.LogligRowsNight, JobNames.SwimmerClubCheck, JobNames.LogligVerify, JobNames.LogligBatch,
    };

    /// <summary>Служба <paramref name="job"/> на текущем уровне не запускается (тумблер её не трогается).</summary>
    public static bool Skips(string job, ISettingsService settings) =>
        Level1SkippedJobs.Contains(job) && IsGentle(settings);

    /// <summary>Переключатель уровня для /Admin/Jobs (форма та же, что у режимов задач).</summary>
    public static JobModeSwitch Switch(string? stored)
    {
        var level = Parse(stored);
        return new(SettingKey, level.ToString(), Label(level), stored is null,
        [
            new(Gentle.ToString(), Label(Gentle), Hint(Gentle)),
            new(Standard.ToString(), Label(Standard), Hint(Standard)),
        ]);
    }
}
