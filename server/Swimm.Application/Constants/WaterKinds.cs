namespace Swimm.Application.Constants;

/// <summary>
/// Площадка соревнования: бассейн или открытая вода (<c>Competition.WaterKind</c>).
/// Отдельное поле, а не третье значение <c>PoolType</c>: <c>PoolType</c> — ось справочников
/// рекордов и нормативов («в каком бассейне»), и у моря её нет. Инвариант WK1 держит CHECK
/// <c>CK_Competitions_WaterKind_PoolType</c>: у открытой воды <c>PoolType</c> пуст, у бассейна — нет.
///
/// ⚠ Два поля живут ТОЛЬКО в сущности. Всё, что выходит за её пределы — опции импорта, флаги
/// превью, DTO админки, публичный <c>pool_type</c> — возит один токен КУРСА
/// (<c>25m</c> | <c>50m</c> | <c>openwater</c>): два поля на проводе можно рассогласовать, один
/// токен нельзя. Склейка — <see cref="Course"/>, разложение — <see cref="Split"/>, других мест нет.
/// См. docs/plans/open-water-course-plan.md.
/// </summary>
public static class WaterKinds
{
    public const string Pool = "pool";

    /// <summary>Открытая вода. То же слово, что <see cref="StandingKinds.OpenWater"/> и токен курса.</summary>
    public const string OpenWater = "openwater";

    public static readonly IReadOnlyList<string> All = [Pool, OpenWater];

    public static bool IsValid(string? value) => value is not null && All.Contains(value);

    public static bool IsOpenWater(string? value) => value == OpenWater;

    /// <summary>
    /// Единственная эвристика «это открытая вода» — по названию: «מים פתוחים» (ловит и
    /// «במים פתוחים»), «צליחת» / «צליחה» (заплыв через водоём — «צליחת הכנרת») и английское
    /// «open water» / «openwater». Одна на превью, импорт, пачку, автозабор, календарь и проверку
    /// реестра, чтобы правило не разъехалось: до 04.12.2026 календарь знал «צליחה», а превью — нет,
    /// и пачка завела бы заплыв через озеро бассейном 25 м. Дистанцию не смотрим: 3 км плавают и
    /// в бассейне. ⚠ Бэкфилл-миграция держит СВОЙ список слов (снимок на день миграции) — новые
    /// слова сюда её не меняют.
    /// </summary>
    public static bool IsOpenWaterName(string? name) => OpenWaterPhrase(name) is not null;

    /// <summary>Какое именно слово названия сказало «открытая вода» (для фразы-основания); null — никакое.</summary>
    public static string? OpenWaterPhrase(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        foreach (var phrase in OpenWaterHebrewPhrases)
            if (name.Contains(phrase, StringComparison.Ordinal)) return phrase;
        return name.Contains("open water", StringComparison.OrdinalIgnoreCase)
               || name.Contains("openwater", StringComparison.OrdinalIgnoreCase)
            ? "open water"
            : null;
    }

    private static readonly string[] OpenWaterHebrewPhrases = ["מים פתוחים", "צליחת", "צליחה"];

    /// <summary>
    /// ЕДИНСТВЕННОЕ место, где два поля склеиваются в токен курса: ключ идентичности
    /// соревнования, значение фильтра и то, что уезжает наружу в <c>pool_type</c>.
    /// </summary>
    public static string Course(string? waterKind, string? poolType) =>
        IsOpenWater(waterKind) ? OpenWater : (poolType ?? "");

    /// <summary>Токен курса — открытая вода (а не длина бассейна и не пусто).</summary>
    public static bool IsOpenWaterCourse(string? course) =>
        string.Equals(course?.Trim(), OpenWater, StringComparison.OrdinalIgnoreCase);

    /// <summary>Допустимый курс: длина бассейна из <see cref="PoolTypes"/> или открытая вода.</summary>
    public static bool IsValidCourse(string? course) =>
        IsOpenWaterCourse(course) || PoolTypes.IsValid(course);

    /// <summary>Курсы для селектов админки, в порядке показа.</summary>
    public static readonly IReadOnlyList<string> Courses = [PoolTypes.Short, PoolTypes.Long, OpenWater];

    /// <summary>
    /// Разложение курса обратно в два поля сущности (обратное к <see cref="Course"/>):
    /// <c>openwater</c> → (openwater, ""), иначе (pool, курс как есть). Пустой курс даёт
    /// (pool, "") — такую пару CHECK не пропустит, вызывающий обязан проверить курс раньше.
    /// </summary>
    public static (string WaterKind, string PoolType) Split(string? course) =>
        IsOpenWaterCourse(course) ? (OpenWater, "") : (Pool, (course ?? "").Trim());

    /// <summary>Подпись курса по-русски для админки: «25m», «50m», «открытая вода».</summary>
    public static string AdminLabel(string? course) =>
        IsOpenWaterCourse(course) ? "открытая вода" : string.IsNullOrWhiteSpace(course) ? "—" : course!;

    /// <summary>Подпись курса для витрины (видимый UI — English): «Open water» / «25m pool».</summary>
    public static string Label(string? course) =>
        IsOpenWaterCourse(course) ? "Open water" : string.IsNullOrWhiteSpace(course) ? "" : $"{course!.Trim()} pool";
}
