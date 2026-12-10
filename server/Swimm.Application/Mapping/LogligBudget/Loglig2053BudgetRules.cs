using Swimm.Application.Abstractions;
using Swimm.Application.Constants;

namespace Swimm.Application.Mapping;

/// <summary>Чем кончилась проверка потолка дня перед уходом запроса на <c>loglig.com:2053</c>.</summary>
public enum Loglig2053Verdict
{
    /// <summary>Идёт в сеть.</summary>
    Go,

    /// <summary>Потолок дня выбран — не идёт ни обязательный, ни необязательный.</summary>
    CapReached,

    /// <summary>Необязательный: остаток дня оставлен заборам (резерв).</summary>
    LeftForPulls,

    /// <summary>Вид выключен в таблице «вид × уровень»: на этом уровне число 0.</summary>
    RowOff,

    /// <summary>Дневное число вида из таблицы выбрано.</summary>
    RowQuotaReached,
}

/// <summary>
/// Дневной потолок запросов к <c>loglig.com:2053</c> (docs/plans/loglig-week-budget-plan.md §1, §3; решения Влада
/// 10.12.2026). Чистые правила: потолок по уровню, решение «идёт / потолок выбран / остаток оставлен заборам» и тексты
/// отказа. Счёт и сверку с базой держит <c>Loglig2053DayBudget</c> (Infrastructure).
/// <code>
/// обязательный запрос   идёт, пока  Used &lt; Cap
/// необязательный запрос идёт, пока  Used + Reserve &lt; Cap
/// </code>
/// </summary>
public static class Loglig2053BudgetRules
{
    public const string CapL1Key = "Loglig2053DayCapL1";
    public const string CapL2Key = "Loglig2053DayCapL2";
    public const string CapL3Key = "Loglig2053DayCapL3";

    public const int DefaultCapL1 = 30;
    public const int DefaultCapL2 = 60;
    public const int DefaultCapL3 = 80;

    /// <summary>0 — на этом уровне на :2053 не ходим вовсе.</summary>
    public const int MinCap = 0;
    public const int MaxCap = 500;

    /// <summary>Сколько дней хранится счётчик <c>Sys_Loglig2053Counts</c>.</summary>
    public const int KeepDays = 90;

    public static bool IsValidCap(int cap) => cap is >= MinCap and <= MaxCap;

    public static bool IsCapKey(string key) => key is CapL1Key or CapL2Key or CapL3Key;

    /// <summary>Уровень для выбора потолка — разбор <see cref="LogligLevels.Parse"/>: «1», «2», «3»; всё остальное — 1.</summary>
    public static int ParseLevel(string? value) => LogligLevels.Parse(value);

    public static int CurrentLevel(ISettingsService settings) => LogligLevels.Current(settings);

    public static string CapKeyFor(int level) => level switch
    {
        2 => CapL2Key,
        3 => CapL3Key,
        _ => CapL1Key,
    };

    public static int DefaultCapFor(int level) => level switch
    {
        2 => DefaultCapL2,
        3 => DefaultCapL3,
        _ => DefaultCapL1,
    };

    /// <summary>Потолок уровня по сохранённому значению: нет его или вне 0–500 — умолчание уровня.</summary>
    public static int CapFor(int level, int? stored) =>
        stored is { } v && IsValidCap(v) ? v : DefaultCapFor(level);

    /// <summary>Потолок уровня из настроек (/Admin/Settings).</summary>
    public static int CapFor(int level, ISettingsService settings) =>
        CapFor(level, settings.GetValue(CapKeyFor(level), DefaultCapFor(level)));

    /// <summary>Сутки по Израилю — граница счёта и потолка.</summary>
    public static DateOnly Day(DateTimeOffset utcNow) => DateOnly.FromDateTime(IsraelTime.ToLocal(utcNow.UtcDateTime));

    /// <summary>Больше стольких карточек loglig за один импорт не открываем, что бы ни стояло в таблице.</summary>
    public const int ImportCardsHardMax = 20;

    /// <summary>
    /// Лимит карточек loglig на один импорт: ячейка «карточки на импорте» текущего уровня (умолчание 0 / 20 / 20), не
    /// больше <see cref="ImportCardsHardMax"/>. Действует на любой импорт, в том числе ручной.
    /// </summary>
    public static int ImportCardsMax(ISettingsService settings) =>
        Math.Min(ImportCardsHardMax, Loglig2053Table.From(settings).Quota(Loglig2053Rows.ImportCard, LogligLevels.Current(settings)));

    /// <summary>
    /// Страницы заплывов ради шкалы очков клубного зачёта фон сейчас не читает: в таблице у вида «шкала» на текущем
    /// уровне 0 (умолчание уровня 1 — решение Влада 10.12.2026, план §14). Ручная работа шкалу снимает всегда.
    /// </summary>
    public static bool ScalePagesOff(ISettingsService settings) =>
        BackgroundJobScope.Current is not null
        && Loglig2053Table.From(settings).Quota(Loglig2053Rows.Scale, LogligLevels.Current(settings)) == 0;

    /// <summary>
    /// Решение с таблицей «вид × уровень» (§15). Потолок дня — для всех. Числа таблицы — только для фона
    /// (<paramref name="background"/>): ручную работу держит потолок дня. Заборы (<paramref name="pull"/>) резерву не уступают.
    /// </summary>
    /// <param name="quota">Число вида на текущем уровне (0 — выключен).</param>
    /// <param name="usedRow">Сколько запросов этого вида процесс уже сделал сегодня.</param>
    public static Loglig2053Verdict Decide(bool background, bool pull, int quota, int usedRow, int used, int reserve, int cap)
    {
        if (used >= cap) return Loglig2053Verdict.CapReached;
        if (background && quota <= 0) return Loglig2053Verdict.RowOff;
        if (background && usedRow >= quota) return Loglig2053Verdict.RowQuotaReached;
        return Decide(pull, used, reserve, cap);
    }

    /// <summary>
    /// Сколько запросов вида фон может сделать прямо сейчас (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §4):
    /// <c>min(число вида − ушло вида, потолок − ушло − резерв)</c>, не меньше 0. Забору (<paramref name="pull"/>) резерв
    /// не вычитается — как в <see cref="Decide(bool,bool,int,int,int,int,int)"/>.
    /// </summary>
    public static int Room(int quota, int usedRow, int used, int reserve, int cap, bool pull)
    {
        var byRow = quota - usedRow;
        var byDay = cap - used - (pull ? 0 : Math.Max(0, reserve));
        return Math.Max(0, Math.Min(byRow, byDay));
    }

    /// <summary>Текст отказа по таблице.</summary>
    public static string RowRefusalText(Loglig2053Verdict verdict, string row, int usedRow, int quota, int level) =>
        verdict == Loglig2053Verdict.RowOff
            ? $"loglig.com:2053: вид «{row}» на уровне {level} выключен (0 в таблице {Loglig2053Table.SettingKey})"
            : $"loglig.com:2053: дневное число вида «{row}» выбрано ({usedRow} из {quota}, уровень {level}) — поднять в таблице {Loglig2053Table.SettingKey}";

    /// <summary>Решение до ухода запроса в сеть (§3).</summary>
    /// <param name="required">Обязательный вид (<see cref="Loglig2053Kinds.IsRequired"/>).</param>
    /// <param name="used">Сколько запросов процесса к :2053 ушло сегодня.</param>
    /// <param name="reserve">Обязательные запросы, которые расписание процесса ещё сделает сегодня.</param>
    /// <param name="cap">Потолок дня текущего уровня.</param>
    public static Loglig2053Verdict Decide(bool required, int used, int reserve, int cap)
    {
        if (used >= cap) return Loglig2053Verdict.CapReached;
        if (!required && used + Math.Max(0, reserve) >= cap) return Loglig2053Verdict.LeftForPulls;
        return Loglig2053Verdict.Go;
    }

    /// <summary>Текст отказа — его увидит вызывающий в <see cref="HttpRequestException"/> и журнал прогона службы.</summary>
    public static string RefusalText(Loglig2053Verdict verdict, int used, int reserve, int cap, int level) => verdict switch
    {
        Loglig2053Verdict.CapReached when cap == 0 =>
            $"loglig.com:2053: на уровне {level} дневной потолок 0 — на :2053 не ходим (поднять: {CapKeyFor(level)})",
        Loglig2053Verdict.CapReached =>
            $"loglig.com:2053: дневной потолок :2053 выбран ({used} из {cap}, уровень {level}) — поднять: {CapKeyFor(level)}",
        Loglig2053Verdict.LeftForPulls =>
            $"loglig.com:2053: остаток дня оставлен заборам (ушло {used}, заборам {reserve}, потолок {cap})",
        _ => string.Empty,
    };
}
