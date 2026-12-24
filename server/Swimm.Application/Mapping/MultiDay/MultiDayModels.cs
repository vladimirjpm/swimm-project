using System.Text.RegularExpressions;

namespace Swimm.Application.Mapping.MultiDay;

/// <summary>
/// Ключ события многодневки: дисциплина × пол × категория. Один и тот же у строки разбора PDF и у заявки
/// стартового листа, хотя категорию они печатают по-разному («13-99» и «נשים 13-99»).
/// </summary>
public readonly partial record struct MultiDayEventKey(string Style, string Distance, string Gender, string Category)
{
    /// <summary>Категория смешанного заплыва соблюдающих субботу — у неё нет возраста, а пол в листе «none».</summary>
    public const string MixShabbat = "mix-shabbat";

    public static MultiDayEventKey Of(string? style, string? distance, string? gender, string? category)
    {
        var cat = NormalizeCategory(category);
        // У категории без возраста пол источники пишут по-разному (mix / none / пусто) — в ключ не берём.
        var g = AgeRx().IsMatch(cat) ? (gender ?? "").Trim().ToLowerInvariant() : "*";
        return new((style ?? "").Trim().ToLowerInvariant(), (distance ?? "").Trim().ToUpperInvariant(), g, cat);
    }

    /// <summary>«נשים 13-99» → «13-99», «בנות 14» → «14», «שומרי שבת מיקס» → «mix-shabbat»; прочее — как есть.</summary>
    public static string NormalizeCategory(string? category)
    {
        var text = (category ?? "").Trim();
        if (text.Contains("שומרי שבת", StringComparison.Ordinal)) return MixShabbat;
        var m = AgeRx().Match(text);
        return m.Success ? m.Value : text.ToLowerInvariant();
    }

    public override string ToString() => $"{Style}|{Distance}|{Gender}|{Category}";

    [GeneratedRegex(@"\d+(-\d+)?")]
    private static partial Regex AgeRx();
}

/// <summary>Строка разбора общего PDF — только то, что нужно правилу дней.</summary>
/// <param name="Title">Заголовок события как напечатан (поле <c>event</c>).</param>
/// <param name="Date">Дата события в PDF. У 16923 №49 напечатан не своим днём — см. <see cref="MultiDayRules"/>.</param>
public sealed record MultiDayRow(
    MultiDayEventKey Key, string Title, DateOnly Date, bool IsRelay, int Heat,
    string? Printed, bool TimeFail, string? FailNote);

/// <summary>Событие стартового листа: день и раунд берём отсюда, а не из PDF.</summary>
/// <param name="Number">Номер события в программе (№49); null — не знаем.</param>
/// <param name="Round">Раунд листа (<c>ResultRounds</c>): timed-final / prelim / final.</param>
/// <param name="ConfirmedByLastPull">Хотя бы одна заявка события пришла последним забором листа. Нет — все
/// заявки снялись (16923, №56): событие, пропавшее из PDF целиком, день не держит.</param>
public sealed record MultiDayStartListEvent(
    MultiDayEventKey Key, int? Number, DateOnly Day, string? Round, int Entries, bool ConfirmedByLastPull);

public static class MultiDayStates
{
    /// <summary>День уже в базе — не заносим, только сверяем (В-1).</summary>
    public const string InDb = "in-db";
    public const string Ready = "ready";
    public const string NotReady = "not-ready";
}

/// <summary>Событие дня глазами правила.</summary>
/// <param name="Take">Берём в занос дня.</param>
/// <param name="SkipReason">Почему не берём (остаётся человеку); null — берём.</param>
/// <param name="Round">Раунд из стартового листа; null — листа для события нет (эстафета).</param>
/// <param name="MovedFrom">Дата в PDF, если она не совпала с днём листа.</param>
public sealed record MultiDayEvent(
    MultiDayEventKey Key, string Title, bool IsRelay, int? Number, int Rows, int Timed, bool Finished,
    bool Take, string? SkipReason, string? Round, DateOnly? MovedFrom);

/// <summary>Вердикт по одному дню файла.</summary>
/// <param name="Reasons">Почему день не готов; у готового и занесённого — пусто.</param>
/// <param name="Notes">Что автозабор не взял или сделал не как в PDF — в отчёт «хвосты дня».</param>
/// <param name="Incomplete">День готов, но часть событий не взята — отметка «неполные» (Р114).</param>
public sealed record MultiDayVerdict(
    DateOnly Day, string State, IReadOnlyList<string> Reasons, IReadOnlyList<MultiDayEvent> Events,
    IReadOnlyList<DayTail> Notes, bool Incomplete)
{
    public int Rows => Events.Sum(e => e.Rows);
    public int Timed => Events.Sum(e => e.Timed);
}

/// <summary>Строка отчёта «хвосты дня»: что проверить человеку на следующий день (Влад, 24.12.2026).</summary>
/// <param name="Kind">Вид хвоста — <see cref="DayTailKinds"/>.</param>
public sealed record DayTail(string Kind, string Event, string Reason, int? Heat = null, int? Lane = null, string? Time = null)
{
    public override string ToString() =>
        $"[{Kind}] {Event}"
        + (Heat is { } h ? $", заплыв {h}" : "") + (Lane is { } l ? $", дорожка {l}" : "")
        + (Time is { } t ? $", {t}" : "") + $": {Reason}";
}

public static class DayTailKinds
{
    /// <summary>Событие не взято: времён меньше половины, не проплытая эстафета, личное вне стартового листа.</summary>
    public const string EventSkipped = "event-skipped";
    /// <summary>Событие листа, которого нет в PDF (заявки снялись).</summary>
    public const string EventMissingInPdf = "event-missing-in-pdf";
    /// <summary>В PDF событие напечатано другим днём, взят день листа.</summary>
    public const string EventMoved = "event-moved";
    /// <summary>Промежуточные: под ключ подошли разные наборы отрезков.</summary>
    public const string SplitAmbiguous = "split-ambiguous";
    /// <summary>Промежуточные: в файле пары нет.</summary>
    public const string SplitMissing = "split-missing";
    /// <summary>Имя приведено к карточке пловца из стартового листа.</summary>
    public const string NameChanged = "name-changed";
    /// <summary>На дорожке листа другой год рождения — имя не трогали.</summary>
    public const string YearMismatch = "year-mismatch";
}
