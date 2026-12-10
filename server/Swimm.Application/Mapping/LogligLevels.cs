using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>
/// Уровень обращений фоновых служб к <c>loglig.com:2053</c>. Одна настройка <see cref="SettingKey"/> на все службы (В11),
/// переключатель — на /Admin/Jobs (В6). С 10.12.2026 уровней три (docs/plans/loglig-week-budget-plan.md §1, §8), они
/// вложены: 2 = всё из 1 + своё, 3 = всё из 2 + своё.
/// <list type="bullet">
/// <item><b>Заборы одинаковы на всех уровнях</b> — правила прежнего уровня 1 (<see cref="GentlePulls"/>): start-list
/// слотами и только SL дат федерации, results-auto в свои слоты без шагов после импорта. Прежний уровень 2 «как до
/// 10.12» (интервалы, программа каждый раз, Full-режимы) уровнем больше не бывает; его ветки в коде недостижимы до
/// уборки (шаг Ч плана).</item>
/// <item>Уровни отличает дневной потолок <c>Loglig2053DayCapL1/L2/L3</c> (30 / 60 / 80) и то, на что идёт остаток дня:
/// уровень 2 — карточки на импорте, проба промежуточных, ночные карточки; уровень 3 — ещё сами промежуточные и
/// повторная сверка старых кандидатов смены клуба. На этапе 1 из этого есть только потолок и карточки на импорте;
/// проба, ночные карточки и промежуточные появятся на этапах 2–3.</item>
/// <item>Службы карточек (<see cref="CardJobs"/>) на этапе 1 не запускаются ни на одном уровне.</item>
/// </list>
/// Ручные кнопки и CLI уровень не смотрят — их держит <c>Loglig2053ManualEnabled</c> (В10); потолок дня — смотрят.
/// </summary>
public static class LogligLevels
{
    public const string SettingKey = "LogligLevel";

    public const int Level1 = 1;
    public const int Level2 = 2;
    public const int Level3 = 3;
    public const int Default = Level1;

    public static readonly IReadOnlyList<int> All = [Level1, Level2, Level3];

    /// <summary>«1», «2», «3»; всё остальное (пусто, мусор) — 1.</summary>
    public static int Parse(string? value) => value?.Trim() switch
    {
        "2" => Level2,
        "3" => Level3,
        _ => Level1,
    };

    public static bool IsValid(string value) => value.Trim() is "1" or "2" or "3";

    public static int Current(ISettingsService settings) => Parse(settings.Get(SettingKey)?.Value);

    /// <summary>
    /// Заборы (start-list, results-auto) идут по правилам прежнего уровня 1 — с 10.12.2026 на любом уровне (§8). Свойство,
    /// а не константа: ветки «false» (интервалы, Full-режимы) остаются в коде недостижимыми до уборки и не дают
    /// предупреждения «недостижимый код».
    /// </summary>
    public static bool GentlePulls => true;

    public static string Label(int level) => $"Уровень {Parse(level.ToString())}";

    public static string Short(int level) => $"Ур. {Parse(level.ToString())}";

    public static string Hint(int level) => Parse(level.ToString()) switch
    {
        Level2 => "Заборы как на уровне 1, потолок дня выше (Loglig2053DayCapL2); остаток дня — карточкам loglig на импорте и пробе промежуточных (одна дисциплина). " +
                  "Ночные карточки появятся на этапе 2б.",
        Level3 => "Всё из уровня 2, потолок дня ещё выше (Loglig2053DayCapL3); проба промежуточных спрашивает до двух дисциплин. " +
                  "Сами промежуточные и повторная сверка старых кандидатов смены клуба появятся на этапе 3.",
        _ => "Только обязательное: старт-листы слотами и только SL, регламент, зачёт и программа у results-auto; потолок " +
             "дня Loglig2053DayCapL1. Страницы заплывов и карточки пловцов не запрашиваются.",
    };

    /// <summary>Итог прогона и причина в карточке службы карточек, которая на этапе 1 не запускается ни на одном уровне.</summary>
    public const string SkippedByLevelText =
        "не запускается: карточки loglig в остаток появятся на этапе 2 (docs/plans/loglig-week-budget-plan.md)";

    /// <summary>
    /// Службы карточек и страниц заплывов: на этапе 1 не запускаются ни на одном уровне (§8). Ночной обход читал
    /// ≈ 45 страниц на соревнование вслепую и с потолком 60 обрывался бы посередине; его замена — этап 2б.
    /// </summary>
    public static readonly IReadOnlySet<string> CardJobs = new HashSet<string>
    {
        JobNames.LogligRowsNight, JobNames.SwimmerClubCheck, JobNames.LogligVerify, JobNames.LogligBatch,
    };

    /// <summary>
    /// Служба <paramref name="job"/> не запускается по уровню (тумблер её не трогается). На этапе 1 — любая служба карточек
    /// при любом уровне; <paramref name="settings"/> понадобится на этапе 2, когда уровни 2–3 их пустят в остаток.
    /// </summary>
    public static bool Skips(string job, ISettingsService settings) => CardJobs.Contains(job);

    /// <summary>Пометка настройки, которую фон с 12.2026 не читает ни на одном уровне (реестр, карточки /Admin/Jobs).</summary>
    public const string RetiredNote = "Не действует с 12.2026 (уровни :2053).";

    /// <summary>
    /// Настройки прежнего уровня 2 «как до 10.12»: интервалы start-list, Full-режимы, час и шаг results-auto. Ветки, которые
    /// их читают, недостижимы (<see cref="GentlePulls"/>); удаляются уборкой (шаг Ч плана).
    /// </summary>
    public static readonly IReadOnlySet<string> RetiredSettings = new HashSet<string>(StartListSweepOptions.RetiredKeys)
    {
        StartListModes.SettingKey, ResultsAutoScopes.SettingKey, ResultsAutoTickWindow.FromLocalHourKey,
        JobNames.Get(JobNames.ResultsAuto).IntervalKey,
    };

    /// <summary>Переключатель уровня для /Admin/Jobs (форма та же, что у режимов задач) — три варианта.</summary>
    public static JobModeSwitch Switch(string? stored)
    {
        var level = Parse(stored);
        return new(SettingKey, level.ToString(), Label(level), stored is null,
            All.Select(l => new JobModeOption(l.ToString(), Label(l), Hint(l))).ToList());
    }
}
