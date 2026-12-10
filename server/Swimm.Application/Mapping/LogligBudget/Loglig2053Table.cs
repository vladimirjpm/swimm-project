using System.Globalization;
using Swimm.Application.Abstractions;

namespace Swimm.Application.Mapping;

/// <summary>Ячейки одной строки таблицы: приоритет и число запросов в день на уровнях 1–3 (0 — выключено).</summary>
public readonly record struct Loglig2053Cells(int Priority, int L1, int L2, int L3)
{
    public int Quota(int level) => level switch { 2 => L2, 3 => L3, _ => L1 };
}

/// <summary>
/// Таблица «вид запроса × уровень» (идея Влада 10.12.2026, docs/plans/loglig-week-budget-plan.md §15): сколько запросов
/// каждого вида фон может сделать к <c>loglig.com:2053</c> за сутки на каждом уровне и в каком порядке виды идут.
/// Хранится одной настройкой <see cref="SettingKey"/> текстом
/// <c>sl=1:30/60/80;import-card=4:0/20/20;…</c> — «вид=приоритет:ур1/ур2/ур3». Вида в тексте нет — его умолчание
/// (<see cref="Loglig2053Rows"/>): новая строка кода не требует править сохранённое.
/// Потолок дня (<c>Loglig2053DayCapL1/L2/L3</c>) — итог поверх таблицы: сумма ячеек может быть больше него.
/// </summary>
public sealed class Loglig2053Table
{
    public const string SettingKey = "Loglig2053Table";

    public const int MinQuota = 0;
    public const int MaxQuota = Loglig2053BudgetRules.MaxCap;
    public const int MinPriority = 1;
    public const int MaxPriority = 99;

    private readonly IReadOnlyDictionary<string, Loglig2053Cells> _cells;

    private Loglig2053Table(IReadOnlyDictionary<string, Loglig2053Cells> cells) => _cells = cells;

    public static readonly Loglig2053Table Default = new(new Dictionary<string, Loglig2053Cells>());

    public static string DefaultText => Format(Loglig2053Rows.All.ToDictionary(r => r.Key, DefaultCells));

    private static Loglig2053Cells DefaultCells(Loglig2053Row r) => new(r.Priority, r.L1, r.L2, r.L3);

    public Loglig2053Cells Cells(string row) =>
        _cells.TryGetValue(row, out var c) ? c : DefaultCells(Loglig2053Rows.Get(row));

    public int Quota(string row, int level) => Cells(row).Quota(level);

    public int Priority(string row) => Cells(row).Priority;

    /// <summary>Строки в порядке выполнения: приоритет, при равном — порядок <see cref="Loglig2053Rows.All"/>.</summary>
    public IReadOnlyList<Loglig2053Row> Ordered() =>
        Loglig2053Rows.All.Select((r, i) => (r, i)).OrderBy(x => Priority(x.r.Key)).ThenBy(x => x.i).Select(x => x.r).ToList();

    public static bool IsValid(string? text) => TryParse(text, out _);

    /// <summary>Таблица из настроек; записи нет или она испорчена — умолчания.</summary>
    public static Loglig2053Table From(ISettingsService settings) =>
        TryParse(settings.Get(SettingKey)?.Value, out var table) ? table : Default;

    /// <summary>Разбор текста настройки. Пусто — умолчания. Неизвестный вид, число вне границ, кривой формат — false.</summary>
    public static bool TryParse(string? text, out Loglig2053Table table)
    {
        table = Default;
        if (string.IsNullOrWhiteSpace(text)) return true;

        var cells = new Dictionary<string, Loglig2053Cells>();
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var eq = part.IndexOf('=');
            var colon = part.IndexOf(':');
            if (eq <= 0 || colon <= eq) return false;
            var key = part[..eq].Trim();
            if (Loglig2053Rows.Find(key) is null || cells.ContainsKey(key)) return false;

            var numbers = part[(colon + 1)..].Split('/');
            if (numbers.Length != 3
                || !Int(part[(eq + 1)..colon], out var priority) || priority is < MinPriority or > MaxPriority
                || !Quota(numbers[0], out var l1) || !Quota(numbers[1], out var l2) || !Quota(numbers[2], out var l3))
                return false;
            cells[key] = new(priority, l1, l2, l3);
        }
        table = new Loglig2053Table(cells);
        return true;
    }

    public string Format() => Format(Loglig2053Rows.All.ToDictionary(r => r.Key, r => Cells(r.Key)));

    private static string Format(IReadOnlyDictionary<string, Loglig2053Cells> cells) =>
        string.Join(';', Loglig2053Rows.All.Select(r =>
        {
            var c = cells[r.Key];
            return $"{r.Key}={c.Priority}:{c.L1}/{c.L2}/{c.L3}";
        }));

    private static bool Int(string s, out int value) =>
        int.TryParse(s.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out value);

    private static bool Quota(string s, out int value) => Int(s, out value) && value is >= MinQuota and <= MaxQuota;
}
