namespace Swimm.Application.Dtos;

/// <summary>
/// Прогноз обращений расписаний к loglig на ближайшие сутки — блок «Прогноз на 24 ч» на /Admin/Jobs
/// (решение Влада 09.12.2026). Два сценария: «данные есть сразу» (каждая строка забирается один раз,
/// целиком — заход дороже, заходов меньше) и «данных ещё нет» (строку перепроверяют на каждом шаге —
/// заходы дешёвые, их больше). Запросов за заход — замер телеметрии за 7 дней (<see cref="LogligPaceJobCost"/>).
/// </summary>
/// <param name="From">Начало окна прогноза (UTC) — момент расчёта.</param>
/// <param name="To">Конец окна (UTC), +24 ч.</param>
/// <param name="Jobs2053Enabled">Выключатель <c>Loglig2053JobsEnabled</c>: выключен — к :2053 расписания не ходят вовсе.</param>
/// <param name="Costs">Удалось ли прочитать замер числа запросов за заход (Log Analytics); нет — цифр запросов нет, только заходы.</param>
public sealed record LogligForecast(
    DateTime From, DateTime To, bool Jobs2053Enabled, AppInsightsConnection Costs,
    IReadOnlyList<LogligForecastRow> Rows);

/// <summary>Одна задача расписания.</summary>
/// <param name="Job">Имя задачи (<c>JobNames</c>).</param>
/// <param name="Where">Кто её гоняет: «прод» / «ProdAdmin» (по телеметрии); пусто — не замерено.</param>
/// <param name="Enabled">Включена ли настройкой.</param>
/// <param name="RunsWithData">Заходов с работой, если данные есть сразу.</param>
/// <param name="RunsNoData">Заходов, если данных ещё нет (перепроверки).</param>
/// <param name="WithData">Запросов в сценарии «данные есть сразу».</param>
/// <param name="NoData">Запросов в сценарии «данных ещё нет».</param>
/// <param name="Note">Пояснение: почему 0, откуда цифры.</param>
public sealed record LogligForecastRow(
    string Job, string Where, bool Enabled, int RunsWithData, int RunsNoData,
    LogligForecastRequests? WithData, LogligForecastRequests? NoData, string Note);

/// <summary>Запросов к loglig за сутки: всего (loglig.com и :2053) и из них к :2053.</summary>
public sealed record LogligForecastRequests(long Loglig, long Port2053);

/// <summary>
/// Запросов за один заход задачи по телеметрии за 7 дней (заход — запросы задачи к loglig / isr.org.il в
/// одном 30-минутном окне): сколько запросов было в самом лёгком и в самом тяжёлом заходе — отдельно к
/// loglig.com без порта (PDF протокола) и к loglig.com:2053. Заход, сходивший только на isr.org.il,
/// тоже заход: у него 0 и 0.
/// </summary>
/// <param name="Role">prod | prodadmin.</param>
public sealed record LogligPaceJobCost(
    string Job, string Role, long Runs, long MinPdf, long MaxPdf, long Min2053, long Max2053);
