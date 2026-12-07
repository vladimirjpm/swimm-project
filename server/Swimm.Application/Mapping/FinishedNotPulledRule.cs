using Swimm.Application.Constants;
using Swimm.Domain.Entities;

namespace Swimm.Application.Mapping;

/// <summary>
/// «Старт закончился, протокол есть, а в базе его нет» (П6, docs/plans/prod-auto-pull-plan.md §4.5) —
/// правило проверки данных <c>discovery.finished-not-pulled</c>. Чтобы хвост, который results-auto не
/// взяла (или не успела до конца окна), не терялся и попадал в /myswimm-dashboard-check.
/// Чистая функция — тесты без базы.
/// </summary>
public static class FinishedNotPulledRule
{
    public const string CheckId = "discovery.finished-not-pulled";

    /// <summary>
    /// Сколько ждём после полудня дня окончания по Израилю (с него results-auto уже смотрит строку,
    /// <see cref="ResultsAutoRules.FinishedFromLocalHour"/>): полтора суток — вечер старта, ночь,
    /// следующий день и ещё одна ночь. Простой старт к этому времени затянут сам или руками.
    /// </summary>
    public static readonly TimeSpan OverdueAfter = TimeSpan.FromHours(36);

    /// <summary>
    /// Глубже не смотрим: старые хвосты прошлых сезонов — решённое (их видно во «Входящих»), а
    /// находка про них забила бы список.
    /// </summary>
    public const int LookbackDays = 45;

    /// <summary>Строка «Входящих» глазами правила.</summary>
    /// <param name="InDb">Связана с соревнованием в базе (OrgCompId или имя+дата) или дубль loglig затянутой.</param>
    /// <param name="EmptySource">Помечено «протокола нет» (человеком или разбором).</param>
    public sealed record Row(
        string Status, string Discipline, int? LogligId, DateTime DateEnd, bool InDb, bool EmptySource, DateTime? MissingSince);

    /// <summary>Срок вышел: с полудня дня окончания прошло <see cref="OverdueAfter"/>, но не больше <see cref="LookbackDays"/> дней.</summary>
    public static bool IsOverdue(DateTime dateEnd, DateTime nowUtc)
    {
        var localNow = IsraelTime.ToLocal(nowUtc);
        var from = dateEnd.Date.AddHours(ResultsAutoRules.FinishedFromLocalHour) + OverdueAfter;
        return localNow >= from && (localNow.Date - dateEnd.Date).TotalDays <= LookbackDays;
    }

    /// <summary>
    /// Находка: новая строка плавания со ссылкой loglig (протокол есть где взять), не помечена «протокола
    /// нет», не пропала с сайта, в базе её нет — и срок вышел.
    /// </summary>
    public static bool Applies(Row r, DateTime nowUtc) =>
        string.Equals(r.Status, DiscoveredCompetitionStatus.New, StringComparison.OrdinalIgnoreCase)
        && string.Equals(r.Discipline, Disciplines.Swimming, StringComparison.OrdinalIgnoreCase)
        && r.LogligId is not null
        && !r.InDb && !r.EmptySource && r.MissingSince is null
        && IsOverdue(r.DateEnd, nowUtc);

    /// <summary>Сколько суток прошло с дня окончания по Израилю — для текста находки.</summary>
    public static int DaysSince(DateTime dateEnd, DateTime nowUtc) =>
        (int)(IsraelTime.ToLocal(nowUtc).Date - dateEnd.Date).TotalDays;
}
