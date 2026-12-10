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
/// повторная сверка старых кандидатов смены клуба. Промежуточные и повторная сверка появятся на этапе 3.</item>
/// <item>Ночь :2053 (<c>loglig-rows-night</c>, этап 2б) идёт с уровня 2; на уровне 1 только копит очередь. Отдельные
/// службы <c>swimmer-club-check</c> и <c>loglig-verify</c> не запускаются ни на одном уровне — их работу ведёт ночь;
/// <c>loglig-batch</c> не запускается (<see cref="Skips"/>).</item>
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
        Level2 => "Заборы как на уровне 1, потолок дня выше (Loglig2053DayCapL2); остаток дня — карточкам loglig на импорте, пробе промежуточных (одна дисциплина) " +
                  "и ночной очереди :2053 (01–06): смена клуба, страницы заплывов, пол, проверка loglig-id, шкала зачёта.",
        Level3 => "Всё из уровня 2, потолок дня ещё выше (Loglig2053DayCapL3); проба промежуточных спрашивает до двух дисциплин. " +
                  "+ промежуточные по пробе (ночью, порциями) и повторная сверка старых кандидатов смены клуба.",
        _ => "Только обязательное: старт-листы слотами и только SL, регламент, зачёт и программа у results-auto; потолок " +
             "дня Loglig2053DayCapL1. Страницы заплывов и карточки пловцов не запрашиваются.",
    };

    /// <summary>Причина в карточке <c>loglig-batch</c>: не запускается ни на одном уровне.</summary>
    public const string SkippedByLevelText =
        "не запускается: карточки loglig в остаток появятся на этапе 2 (docs/plans/loglig-week-budget-plan.md)";

    /// <summary>Причина у <c>swimmer-club-check</c> и <c>loglig-verify</c> (этап 2б): их работа — шаги ночи.</summary>
    public const string NightQueueText = "работу ведёт ночная очередь (loglig-rows-night)";

    /// <summary>Службы карточек и страниц заплывов — прогноз, карточки /Admin/Jobs, параметры уровней.</summary>
    public static readonly IReadOnlySet<string> CardJobs = new HashSet<string>
    {
        JobNames.LogligRowsNight, JobNames.SwimmerClubCheck, JobNames.LogligVerify, JobNames.LogligBatch,
    };

    /// <summary>Службы, чья работа с этапа 2б — шаги ночи; по своему расписанию не ходят ни на одном уровне, тумблер выключает шаг.</summary>
    public static readonly IReadOnlySet<string> NightStepJobs = new HashSet<string>
    {
        JobNames.SwimmerClubCheck, JobNames.LogligVerify,
    };

    /// <summary>
    /// Служба <paramref name="job"/> не запускается по уровню (тумблер её не трогается). Этап 2б: ночь — только на уровне 1
    /// (там она лишь копит очередь); сверка клуба и проверка id — всегда (их ведёт ночь); <c>loglig-batch</c> — всегда.
    /// </summary>
    public static bool Skips(string job, ISettingsService settings) => job switch
    {
        JobNames.LogligRowsNight => Current(settings) == Level1,
        JobNames.LogligBatch => true,
        _ => NightStepJobs.Contains(job),
    };

    /// <summary>Причина «не запускается по уровню» для карточки службы.</summary>
    public static string SkipText(string job) => job switch
    {
        JobNames.LogligRowsNight => LogligNightRules.LevelOneText,
        _ when NightStepJobs.Contains(job) => NightQueueText,
        _ => SkippedByLevelText,
    };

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
