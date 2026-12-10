using Swimm.Application.Constants;
using Swimm.Domain.Entities;

namespace Swimm.Application.Mapping;

/// <summary>Что обход стартовых протоколов решил про один старт в этот тик.</summary>
public enum StartListSweepVerdict
{
    /// <summary>Пора — тянем протокол.</summary>
    Due,

    /// <summary>Смотрели недавно, по правилу частоты ещё рано.</summary>
    TooEarly,

    /// <summary>День старта, первый заплыв уже начался — больше не трогаем.</summary>
    Started,

    /// <summary>Старт прошёл (или за окном) — не наше дело.</summary>
    OutOfWindow,

    /// <summary>
    /// loglig-id нет, а старт не ближайший: тянуть нечем, loglig-id дочитает суточная догрузка
    /// деталей (<see cref="StartListSweepRules.DetailsDue"/>).
    /// </summary>
    WaitingLogligId,

    /// <summary>
    /// Уровень 1 (docs/plans/loglig-request-levels-plan.md §2.6): старт в окне StartListDaysAhead, но дальше окна
    /// уровня (StartListL1WindowDays) — пока не смотрим; первая проверка — в слот того дня, когда войдёт в окно.
    /// </summary>
    OutOfLevelWindow,
}

/// <summary>
/// Один будущий старт глазами обхода: когда начинается, есть ли loglig-id, что лежит в журнале
/// заборов <c>Sys_StartListPulls</c> и (для дня старта) когда первый заплыв.
/// </summary>
/// <param name="DateStart">Первый день старта из «Входящих» — календарная дата (полночь, время не важно).</param>
/// <param name="Pulls">Заборы этого старта из журнала, в любом порядке (можно пусто — ни разу не тянули).</param>
/// <param name="FirstHeatAt">
/// Момент старта первого заплыва в день старта (UTC, <c>CompetitionEntries.HeatStartAt</c>); null —
/// посева нет или время не назначено.
/// </param>
public sealed record StartListSweepCandidate(
    int OrgCompId,
    DateTime DateStart,
    bool HasLogligId,
    IReadOnlyList<StartListPullFact> Pulls,
    DateTime? FirstHeatAt = null);

/// <summary>
/// П3 (docs/plans/prod-auto-pull-plan.md §4.3, решение Р-4): кого из будущих стартов обход
/// стартовых протоколов смотрит в этот тик. Чистая функция — время, журнал заборов и время
/// первого заплыва приходят снаружи, поэтому правило тестируется без сети и базы.
///
/// Посев выкладывают за 12–36 ч до старта, и суточный шаг на всё окно опаздывал на сутки.
/// С 10.12.2026 (docs/plans/loglig-request-levels-plan.md) петля просыпается каждые 5 минут и заводит тик, только
/// если кому-то «пора» (<see cref="AnyDue"/>, ворота В9), а частоту для каждого старта решает уровень
/// (<see cref="LogligLevels"/>):
///
/// Уровень 1 (умолчание) — окно <c>StartListL1WindowDays</c> (3) и слоты по Израилю: за 3 дня 06:00, за 2 и 1 день
/// 06:00 и 20:00, в день старта 06:00. Пора, если сегодняшний слот полосы наступил, а забора после него не было;
/// ошибка ждёт следующего слота (В7).
///
/// Уровень 2 (поведение до 10.12.2026) — таблица ниже. Числа таблицы — умолчания <see cref="StartListSweepOptions"/>
/// (настройки /Admin/Settings с 08.12.2026, правятся и в карточке службы на /Admin/Jobs).
///
/// | До старта (дни, по Израилю)  | Как часто                                   |
/// |------------------------------|---------------------------------------------|
/// | 3 … окно                     | раз в сутки (программа, loglig-id)          |
/// | 1–2, посева ещё нет          | каждые 3 ч                                  |
/// | 1–2, посев уже забран        | каждые 6 ч (снятия, перестановки)           |
/// | день старта                  | каждые 3 ч до первого заплыва, потом не трогать |
///
/// «Посев уже забран» — в журнале есть забор ok/partial хотя бы с одной заявкой. Правило В4 в
/// силе: заявки без посева не тянем (это делает сам забор, сюда не касается).
/// </summary>
public static class StartListSweepRules
{
    // Умолчания — для тестов и чтения; действующие значения приходят в StartListSweepOptions.
    public static int NearDays => StartListSweepOptions.Default.NearDays;
    public static TimeSpan FarInterval => StartListSweepOptions.Default.FarInterval;
    public static TimeSpan NearNoSeedInterval => StartListSweepOptions.Default.NearNoSeedInterval;
    public static TimeSpan NearSeededInterval => StartListSweepOptions.Default.NearSeededInterval;
    public static TimeSpan StartDayInterval => StartListSweepOptions.Default.StartDayInterval;

    /// <summary>
    /// Тихие часы (решение Влада 08.12.2026): с <see cref="StartListSweepOptions.QuietFromLocalHour"/> до
    /// <see cref="StartListSweepOptions.QuietToLocalHour"/> по Израилю (умолчание 00–06) фоновый обход не запускается — ночью посев не
    /// меняют, а каждый прогон — 80–90 запросов к loglig, которые съедают дневной запас адреса прода
    /// (08.12: ~325 запросов к полудню, потом 429). Ночь отдана loglig-rows-night (01–06).
    /// Ручной «Запустить» в /Admin/Jobs часы не проверяет.
    /// </summary>
    /// Окно через полночь (22 → 6) работает; начало = конец — тихих часов нет.
    public static bool InQuietHours(DateTime nowUtc, StartListSweepOptions? options = null)
    {
        var o = options ?? StartListSweepOptions.Default;
        int from = o.QuietFromLocalHour, to = o.QuietToLocalHour;
        if (from == to) return false;
        var hour = IsraelTime.ToLocal(nowUtc).Hour;
        return from < to ? hour >= from && hour < to : hour >= from || hour < to;
    }

    /// <summary>
    /// Ранняя остановка у дальних стартов (07.12.2026): сколько заплывов спросить, прежде чем
    /// решить «посева ещё нет» и остальные не трогать. То же число, что у промежуточных
    /// (<c>LogligSplitSourceProvider.ProbeDisciplines</c>).
    /// </summary>
    public const int ProbeDisciplines = 3;

    /// <summary>
    /// Дальнему старту (больше <see cref="NearDays"/> дней до начала) хватает пробы: посев
    /// выкладывают за 12–36 ч, и до того каждый заплыв отвечает пусто. Ближайшие и день старта —
    /// всегда полным обходом: там частичный посев нельзя пропустить.
    /// </summary>
    public static bool StopEarlyIfNoSeed(StartListSweepCandidate c, DateTime nowUtc, StartListSweepOptions? options = null) =>
        DaysToStart(c.DateStart, nowUtc) > (options ?? StartListSweepOptions.Standard).EffectiveNearDays;

    /// <summary>
    /// Неудачный последний забор — повтор не позже, чем через столько (даже у дальних): сеть
    /// легла на минуту, ждать из-за этого сутки незачем. Не чаще шага ближайших.
    /// </summary>
    public static TimeSpan RetryAfterError => StartListSweepOptions.Default.RetryAfterError;

    /// <summary>
    /// Допуск к интервалу. Тик идёт раз в 3 ч, а забор старта случается не в начале тика, а через
    /// минуты (заборы идут друг за другом). Без допуска старт, забранный в 10:20, на тике в 13:05
    /// был бы «ещё рано» (2 ч 45 мин &lt; 3 ч) и уехал на 16:00. Час с запасом покрывает длину тика;
    /// меньше шага, поэтому два забора одного старта в одном тике не случаются.
    /// </summary>
    /// 10.12.2026 (loglig-request-levels-plan §2.4): тик будят «ворота» — служба просыпается раз в 5 мин и идёт, как
    /// только кому-то пора. Час допуска превратил бы шаг 3 ч в 2 ч, поэтому допуска больше нет.
    public static readonly TimeSpan Slack = TimeSpan.Zero;

    /// <summary>
    /// «Пол» между тиками при воротах (§2.4): тик заводится, как только кому-то пора, но не чаще раза в 30 мин — чтобы
    /// старт, чей забор бросил исключение и не оставил строки в журнале, не гонял петлю каждые 5 минут.
    /// </summary>
    public static readonly TimeSpan TickFloor = TimeSpan.FromMinutes(30);

    /// <summary>
    /// Сегодняшняя дата по Израилю: «день старта» — по местному календарю, не по UTC (с 00:00 до
    /// 02:00/03:00 по Израилю UTC-дата ещё вчерашняя). Отдаётся в той же форме, что
    /// <c>DateStart</c> «Входящих», — полночь с <see cref="DateTimeKind.Utc"/>: колонка timestamptz,
    /// и Npgsql не пишет в неё дату с Kind=Unspecified.
    /// </summary>
    public static DateTime IsraelToday(DateTime nowUtc) =>
        DateTime.SpecifyKind(IsraelTime.ToLocal(nowUtc).Date, DateTimeKind.Utc);

    /// <summary>Сколько календарных дней (по Израилю) до первого дня старта; 0 — сегодня, &lt; 0 — прошёл.</summary>
    public static int DaysToStart(DateTime dateStart, DateTime nowUtc) =>
        (dateStart.Date - IsraelToday(nowUtc)).Days;

    /// <summary>Посев уже забран: в журнале есть забор ok/partial хотя бы с одной заявкой.</summary>
    public static bool IsSeeded(IEnumerable<StartListPullFact> pulls) =>
        pulls.Any(p => p.Entries > 0 && p.Status is StartListPullStatus.Ok or StartListPullStatus.Partial);

    /// <summary>
    /// Шаг для старта по таблице (без допуска). null — старт не смотрим вовсе (прошёл, за окном,
    /// уже начался).
    /// </summary>
    public static TimeSpan? Interval(StartListSweepCandidate c, DateTime nowUtc, int daysAhead, StartListSweepOptions? options = null)
    {
        var o = options ?? StartListSweepOptions.Standard;
        var days = DaysToStart(c.DateStart, nowUtc);
        if (days < 0 || days > Math.Max(1, daysAhead)) return null;
        if (days == 0) return HasStarted(c, nowUtc) ? null : o.StartDayInterval;
        if (days <= o.NearDays) return IsSeeded(c.Pulls) ? o.NearSeededInterval : o.NearNoSeedInterval;
        return o.FarInterval;
    }

    /// <summary>
    /// Слоты уровня 1 для старта, до которого <paramref name="days"/> дней: день старта, 1–2 дня, дальше (до окна).
    /// </summary>
    public static IReadOnlyList<int> SlotsFor(int days, StartListSweepOptions o) =>
        days <= 0 ? o.StartDaySlots
        : days <= StartListSweepOptions.L1NearDays ? o.NearSlots
        : o.FarSlots;

    /// <summary>
    /// Решение по одному старту в момент <paramref name="nowUtc"/>. Без опций — прежнее правило уровня 2
    /// (<see cref="StartListSweepOptions.Standard"/>); фон передаёт настройки с уровнем.
    /// </summary>
    public static StartListSweepVerdict Decide(StartListSweepCandidate c, DateTime nowUtc, int daysAhead, StartListSweepOptions? options = null)
    {
        var o = options ?? StartListSweepOptions.Standard;
        var days = DaysToStart(c.DateStart, nowUtc);
        if (days < 0 || days > Math.Max(1, daysAhead)) return StartListSweepVerdict.OutOfWindow;
        if (o.IsGentle && days > o.Window(daysAhead)) return StartListSweepVerdict.OutOfLevelWindow;
        if (days == 0 && HasStarted(c, nowUtc)) return StartListSweepVerdict.Started;

        // Дальнему старту без loglig-id тянуть нечем — его дочитает суточная догрузка деталей.
        // Ближайшему — тянем: забор сам дочитает comp.asp (И-54) и запишет в журнал «пусто»,
        // а журнал задаст ему 3-часовой шаг. Иначе loglig-id ближайших ждал бы суток.
        if (!c.HasLogligId && days > o.EffectiveNearDays) return StartListSweepVerdict.WaitingLogligId;

        var last = c.Pulls.MaxBy(p => p.PulledAt);
        if (o.IsGentle)
        {
            // Уровень 1 (§2.3): пора, если сегодня уже наступил слот полосы, а забора после него не было. Слот
            // закрывает любой забор, и с ошибкой (В7): повтора через 3 ч нет — следующий слот.
            var slot = LocalHourSlots.LastTodayAt(nowUtc, SlotsFor(days, o));
            if (slot is null) return StartListSweepVerdict.TooEarly;
            return last is null || last.PulledAt < slot
                ? StartListSweepVerdict.Due
                : StartListSweepVerdict.TooEarly;
        }

        if (last is null) return StartListSweepVerdict.Due;
        return nowUtc - last.PulledAt >= EffectiveInterval(c, last, nowUtc, daysAhead, o) - Slack
            ? StartListSweepVerdict.Due
            : StartListSweepVerdict.TooEarly;
    }

    /// <summary>Шаг уровня 2 с учётом ошибки последнего забора (повтор не позже <c>RetryAfterError</c>).</summary>
    private static TimeSpan EffectiveInterval(
        StartListSweepCandidate c, StartListPullFact last, DateTime nowUtc, int daysAhead, StartListSweepOptions o)
    {
        var interval = Interval(c, nowUtc, daysAhead, o)!.Value;
        return last.Status == StartListPullStatus.Error && o.RetryAfterError < interval ? o.RetryAfterError : interval;
    }

    /// <summary>Есть ли в окне старт, которому пора, — «ворота» тика (§2.4): нет — тик даже не заводится.</summary>
    public static bool AnyDue(IEnumerable<StartListSweepCandidate> candidates, DateTime nowUtc, int daysAhead, StartListSweepOptions? options = null) =>
        candidates.Any(c => Decide(c, nowUtc, daysAhead, options) == StartListSweepVerdict.Due);

    /// <summary>
    /// Когда старт посмотрят в следующий раз (§2.5): «пора» — сейчас; уровень 1 — ближайший будущий слот его полосы
    /// (со сменой полосы по дням и входом в окно уровня), не позже первого заплыва; уровень 2 — прошлый забор + шаг.
    /// Время в тихих часах сдвигается к их концу. null — не посмотрят (прошёл, начался, ждёт loglig-id, за окном).
    /// </summary>
    public static DateTime? NextDueAt(StartListSweepCandidate c, DateTime nowUtc, int daysAhead, StartListSweepOptions? options = null)
    {
        var o = options ?? StartListSweepOptions.Standard;
        var verdict = Decide(c, nowUtc, daysAhead, o);
        switch (verdict)
        {
            case StartListSweepVerdict.Due:
                return InQuietHours(nowUtc, o) ? QuietEnd(nowUtc, o) : nowUtc;
            case StartListSweepVerdict.OutOfWindow or StartListSweepVerdict.Started or StartListSweepVerdict.WaitingLogligId:
                return null;
        }

        if (o.IsGentle)
        {
            var today = IsraelTime.ToLocal(nowUtc).Date;
            var start = c.DateStart.Date;
            for (var day = today; day <= start; day = day.AddDays(1))
            {
                var daysTo = (start - day).Days;
                if (daysTo > o.Window(daysAhead)) continue;
                foreach (var t in LocalHourSlots.OfDay(day, SlotsFor(daysTo, o)))
                {
                    if (t <= nowUtc) continue;
                    if (daysTo == 0 && c.FirstHeatAt is { } first
                        && IsraelTime.ToLocal(first).Date == start && t >= first)
                        return null;
                    return InQuietHours(t, o) ? QuietEnd(t, o) : t;
                }
            }
            return null;
        }

        var last = c.Pulls.MaxBy(p => p.PulledAt)!;
        var at = last.PulledAt + EffectiveInterval(c, last, nowUtc, daysAhead, o) - Slack;
        if (at < nowUtc) at = nowUtc;
        return InQuietHours(at, o) ? QuietEnd(at, o) : at;
    }

    /// <summary>Конец тихих часов, в которые попал момент <paramref name="atUtc"/>.</summary>
    private static DateTime QuietEnd(DateTime atUtc, StartListSweepOptions o)
    {
        var local = IsraelTime.ToLocal(atUtc);
        var end = local.Date.AddHours(o.QuietToLocalHour);
        if (end <= local) end = end.AddDays(1);
        return LocalHourSlots.At(end.Date, o.QuietToLocalHour) ?? atUtc;
    }

    /// <summary>
    /// День старта и первый заплыв уже начался — больше не трогаем: программа на месте, а что
    /// происходит в бассейне, покажут результаты. Время первого заплыва не на день старта (Р86:
    /// у 16853 два заплыва стояли на чужую дату) — не в счёт, как «не назначено».
    /// </summary>
    public static bool HasStarted(StartListSweepCandidate c, DateTime nowUtc) =>
        c.FirstHeatAt is { } first
        && IsraelTime.ToLocal(first).Date == c.DateStart.Date
        && nowUtc >= first;

    /// <summary>
    /// Суточная часть обхода — догрузка loglig-id всем стартам окна (и недавно прошедшим, И-54): раз
    /// в календарный день по Израилю. Первый тик нового дня (или самый первый прогон) — пора.
    /// </summary>
    /// <param name="previousRunAt">Начало прошлого УСПЕШНОГО прогона задачи (журнал <c>Sys_JobRuns</c>); null — не было.</param>
    public static bool DetailsDue(DateTime? previousRunAt, DateTime nowUtc) =>
        previousRunAt is not { } prev || IsraelToday(prev) < IsraelToday(nowUtc);
}
