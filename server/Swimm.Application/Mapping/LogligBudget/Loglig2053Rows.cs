namespace Swimm.Application.Mapping;

/// <summary>Строка таблицы «вид запроса × уровень» и её умолчания.</summary>
/// <param name="Key">Ключ вида — он же колонка <c>Kind</c> счётчика <c>Sys_Loglig2053Counts</c> (до 16 знаков).</param>
/// <param name="Label">Подпись в таблице /Admin/Jobs.</param>
/// <param name="Pull">Забор: под него держится резерв дня (прогноз по календарю), сам он резерву не уступает.</param>
/// <param name="Priority">Приоритет по умолчанию (1 — первым).</param>
/// <param name="Stage">Кода ещё нет — на каком этапе плана появится; null — работает.</param>
public sealed record Loglig2053Row(
    string Key, string Label, bool Pull, int Priority, int L1, int L2, int L3, string? Stage = null)
{
    public int Default(int level) => level switch { 2 => L2, 3 => L3, _ => L1 };
}

/// <summary>
/// Виды запросов к <c>loglig.com:2053</c> — строки таблицы «вид × уровень» (идея Влада 10.12.2026,
/// docs/plans/loglig-week-budget-plan.md §15). Вид запроса = цель, которую пометил вызывающий
/// (<see cref="Loglig2053Purpose"/>), а без пометки — вид по адресу (<see cref="Loglig2053Kinds"/>): один и тот же адрес
/// служит разным целям (страница заплыва — игрокам и шкале зачёта; карточка — импорту, смене клуба, полу).
/// </summary>
public static class Loglig2053Rows
{
    public const string StartList = Loglig2053Kinds.StartList;
    public const string Programme = Loglig2053Kinds.Programme;
    public const string Regulation = Loglig2053Kinds.Regulation;
    public const string Standings = Loglig2053Kinds.Standings;
    public const string Probe = Loglig2053Kinds.Probe;
    public const string ImportCard = "import-card";
    public const string ClubNew = "club-new";
    public const string HeatPages = "heat-pages";
    public const string GenderCard = "gender-card";
    public const string Verify = "verify";
    public const string Scale = "scale";
    public const string Splits = Loglig2053Kinds.Splits;
    public const string ClubRepeat = "club-repeat";
    public const string Other = Loglig2053Kinds.Other;

    /// <summary>
    /// Проба темпа loglig (задача <c>loglig-2053-probe</c>, 16.12.2026): один GET корня :2053 раз в N часов — узнать, после
    /// скольких запросов loglig отвечает 429 и на сколько закрывает. НЕ строка таблицы (в <see cref="All"/> её нет): потолок
    /// дня её не держит и не считает (<see cref="IsOutsideCap"/>), выключатели :2053 её не останавливают — проба нужна как раз
    /// пока :2053 выключен. «Закрыт до» после 429 она уважает, а в счётчике <c>Sys_Loglig2053Counts</c> лежит под этим видом.
    /// Не путать с <see cref="Probe"/> — пробой «есть ли промежуточные».
    /// </summary>
    public const string RateProbe = "rate-probe";

    public static readonly IReadOnlyList<Loglig2053Row> All =
    [
        new(StartList, "Старт-листы (SL)", true, 1, 30, 60, 80),
        new(Programme, "Программа соревнования (results-auto)", true, 2, 30, 60, 80),
        new(Regulation, "Регламент", true, 2, 30, 60, 80),
        new(Standings, "Клубный зачёт", true, 2, 30, 60, 80),
        new(Probe, "Проба «есть ли промежуточные»", true, 3, 0, 5, 5),
        new(ImportCard, "Карточки пловцов на импорте", false, 4, 0, 20, 20),
        new(ClubNew, "Смена клуба — новые кандидаты", false, 5, 0, 2, 2),
        new(HeatPages, "Страницы заплывов (игроки без loglig-id)", false, 6, 0, 20, 20),
        new(GenderCard, "Пол с карточек", false, 7, 0, 10, 10),
        new(Verify, "Проверка предложенного loglig-id", false, 8, 0, 3, 3),
        new(Scale, "Шкала очков зачёта (страницы заплывов)", false, 9, 0, 24, 24),
        new(Splits, "Промежуточные", false, 10, 0, 0, 40),
        new(ClubRepeat, "Смена клуба — повторная сверка", false, 11, 0, 0, 2),
        new(Other, "Прочее на :2053", false, 12, 0, 5, 5),
    ];

    private static readonly IReadOnlyDictionary<string, Loglig2053Row> ByKey = All.ToDictionary(r => r.Key);

    public static Loglig2053Row? Find(string key) => ByKey.GetValueOrDefault(key);

    public static Loglig2053Row Get(string key) => ByKey.TryGetValue(key, out var row) ? row : ByKey[Other];

    /// <summary>Пометка цели — проба темпа: запрос идёт мимо выключателей :2053 и потолка (<see cref="RateProbe"/>).</summary>
    public static bool IsRateProbe(string? purpose) => purpose == RateProbe;

    /// <summary>Вид счётчика вне дневного потолка: место в счёте дня не занимает и потолком не режется.</summary>
    public static bool IsOutsideCap(string? kind) => kind == RateProbe;

    /// <summary>
    /// Строка запроса: пометка цели, если она есть и известна; иначе по адресу. Страница заплыва без пометки — «страницы
    /// заплывов», карточка без пометки — «прочее». null — адрес не <c>loglig.com:2053</c>.
    /// </summary>
    public static string? Of(Uri? uri, string? purpose)
    {
        var kind = Loglig2053Kinds.Of(uri);
        if (kind is null) return null;
        if (IsRateProbe(purpose)) return RateProbe;
        if (purpose is not null && ByKey.ContainsKey(purpose)) return purpose;
        return kind switch
        {
            Loglig2053Kinds.ResultsPage => HeatPages,
            Loglig2053Kinds.Card => Other,
            _ => ByKey.ContainsKey(kind) ? kind : Other,
        };
    }
}

/// <summary>
/// Цель запроса к :2053 на время работы (<see cref="AsyncLocal{T}"/>, как <see cref="BackgroundJobScope"/>): вызывающий
/// помечает, ради чего идёт на адрес, который служит нескольким строкам таблицы. Без пометки вид берётся по адресу.
/// </summary>
public static class Loglig2053Purpose
{
    private static readonly AsyncLocal<string?> CurrentPurpose = new();

    public static string? Current => CurrentPurpose.Value;

    public static IDisposable Begin(string row)
    {
        var previous = CurrentPurpose.Value;
        CurrentPurpose.Value = row;
        return new Scope(previous);
    }

    private sealed class Scope(string? previous) : IDisposable
    {
        public void Dispose() => CurrentPurpose.Value = previous;
    }
}
