namespace Swimm.Application.Mapping;

/// <summary>Строка счётчика <c>Sys_Loglig2053Counts</c> глазами карточки дашборда.</summary>
public sealed record LogligDayCardCount(
    DateOnly Day, string Process, string Kind, int Level, int Requests, int Refused429, int CapRefused, int Cap,
    DateTime UpdatedAt);

/// <summary>«:2053 закрыт до» процесса (П1).</summary>
public sealed record LogligDayCardBlock(string Process, DateTime Until);

/// <summary>Вход правил карточки «loglig» (docs/plans/loglig-week-budget-plan.md §7).</summary>
/// <param name="NowUtc">Сейчас (UTC).</param>
/// <param name="Level">Текущий уровень <c>LogligLevel</c>.</param>
/// <param name="Cap">Потолок дня текущего уровня.</param>
/// <param name="OwnProcess">Процесс, который отвечает на запрос (prod / prodadmin / local).</param>
/// <param name="PullProcess">Процесс, в котором идут заборы по расписанию: его остаток уменьшает резерв.</param>
/// <param name="JobsEnabled">Выключатель «:2053 для фона» включён.</param>
/// <param name="Forecast">Прогноз обязательных: сегодня (что впереди) и будущие дни; null — не посчитался.</param>
/// <param name="Counts">Строки счётчика за окно прошедших дней и сегодня.</param>
/// <param name="CounterSince">Первый день, за который в счётчике есть хоть одна строка; null — счётчик пуст.</param>
public sealed record LogligDayCardInput(
    DateTime NowUtc, int Level, int Cap, string OwnProcess, string PullProcess, bool JobsEnabled,
    LogligDaysForecast? Forecast, IReadOnlyList<LogligDayCardCount> Counts, IReadOnlyList<LogligDayCardBlock> Blocks,
    DateOnly? CounterSince);

/// <summary>Что ушло за сутки у одного процесса — раскладка по группам видов.</summary>
/// <param name="Levels">Уровни дня в порядке появления: «1», «1 → 2»; «—» — запросов не было.</param>
/// <param name="Cap">Потолок дня (с последней записи); null — запросов не было.</param>
/// <param name="Cards">Карточки пловцов (импорт, смена клуба, пол, проверка loglig-id).</param>
/// <param name="Other">Страницы заплывов, шкала и прочее.</param>
/// <param name="Unused">Осталось неиспользованным: потолок − всего (не меньше 0); null — потолок неизвестен.</param>
/// <param name="NoData">День раньше первого дня счётчика.</param>
public sealed record LogligDayCardUsage(
    DateOnly Day, string Process, string Levels, int? Cap,
    int Sl, int Regulation, int Standings, int Programme, int Probe,
    int Cards, int Splits, int Other, int Total, int? Unused, int Refused429, int CapRefused, bool NoData = false)
{
    public int Mandatory => Sl + Regulation + Standings + Programme + Probe;
}

/// <summary>Сегодня у одного процесса: что ушло и что осталось.</summary>
/// <param name="Reserve">Обязательные, которые расписание ещё сделает сегодня (только у процесса с заборами).</param>
/// <param name="Left">Остаток для необязательного: потолок − ушло − резерв (не меньше 0).</param>
/// <param name="BlockedUntil">«:2053 закрыт до» (UTC), если срок ещё не вышел.</param>
public sealed record LogligDayCardToday(
    string Process, bool RunsPulls, LogligDayCardUsage Used, int Reserve, int Left, DateTime? BlockedUntil);

/// <summary>Прогноз одного будущего дня: обязательные по видам, потолок и сколько останется карточкам и промежуточным.</summary>
public sealed record LogligDayCardFuture(
    DateOnly Day, int Sl, int Regulation, int Standings, int Programme, int Probe, int Total, int Cap, int Left);

/// <summary>Карточка «loglig» дашборда /Admin.</summary>
/// <param name="Tone">ok / warn / danger (<see cref="LogligDayCardRules"/>).</param>
/// <param name="Headline">Строка блока: «Уровень 1 · сегодня 12 / 30 · заборам ещё 9 · остаток 9».</param>
/// <param name="Notes">Причины цвета и пометки («:2053 выключен для фона», «закрыто до…»).</param>
/// <param name="ExpectedToday">Обязательные, которые ещё ожидаются сегодня; null — прогноз не посчитался.</param>
/// <param name="Probe">Раздел «Проба :2053» (<see cref="Loglig2053ProbeRules.Card"/>); null — журнал пробы не прочитался.</param>
public sealed record LogligDayCard(
    DateTime At, DateOnly Today, int Level, int Cap, string Tone, string Headline, IReadOnlyList<string> Notes,
    bool JobsEnabled, bool ForecastFailed,
    IReadOnlyList<LogligDayCardToday> TodayByProcess, LogligDayCardFuture? ExpectedToday,
    IReadOnlyList<LogligDayCardFuture> Future, IReadOnlyList<LogligDayCardUsage> Past, DateOnly? CounterSince,
    Loglig2053ProbeCard? Probe = null);
