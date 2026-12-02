namespace Swimm.Application.Mapping;

/// <summary>
/// Правила ввода результатов заплывов из сетки (потоки занятия, этап 4; решения Влада 02.12.2026,
/// docs/important.md) — без БД. Времена пишутся в те же времена тренировки (<c>Sys_TrainingResults</c>),
/// что и ручная заливка: строку задаёт ключ «сессия + пловец + сет + порядок», и сетка с заливкой
/// попадают в одну и ту же строку. Ошибки — видимый UI, по-английски.
/// </summary>
public static class RaceTimesRules
{
    /// <summary>Стили результата (имена таблицы <c>Styles</c>); эстафетных у заплыва на тренировке нет.</summary>
    public static readonly IReadOnlyList<string> Styles =
        ["freestyle", "backstroke", "breaststroke", "butterfly", "individual_medley"];

    public const string DefaultStyle = "freestyle";
    public const string Backstroke = "backstroke";

    /// <summary>Интенсивность новой строки: заплыв на время — максимум (так же у ручной заливки 01.12).</summary>
    public const string Intensity = "v5";

    public const string FutureMessage = "Times can be entered from the day of the session.";
    public const string NoStartsMessage = "This session has no timed starts — tick “Timed” on the races set in the workout.";

    /// <summary>Стиль из запроса: не прислан — вольный; неизвестный — null (отказ).</summary>
    public static string? NormalizeStyle(string? style)
    {
        var value = style?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(value)) return DefaultStyle;
        return Styles.Contains(value) ? value : null;
    }

    /// <summary>Старт с прыжка, как хранится: на спине прыжка нет (Р131, docs/data-integrity.md).</summary>
    public static bool Dive(string style, bool dive) => dive && style != Backstroke;

    /// <summary>Вводить можно с дня занятия и без срока давности; на будущие даты ввод закрыт.</summary>
    public static bool CanEnter(DateOnly sessionDate, DateOnly today) => sessionDate <= today;

    /// <summary>Сессия времён того же дня: её начало (null — не задано) и ключ источника.</summary>
    public sealed record SessionRef(int Id, string? StartTime, string ExternalId);

    /// <summary>
    /// Какая из сессий времён этого дня — времена занятия <paramref name="start"/>: с тем же началом;
    /// нет — сессия без начала (ручная заливка начала не ставит), из нескольких — с ключом дня
    /// <c>yyyyMMdd</c>, иначе самая ранняя. Сессии с ДРУГИМ началом не годятся: это другое занятие дня.
    /// null — подходящей нет (ввод из сетки заведёт свою).
    /// </summary>
    public static SessionRef? PickSession(IReadOnlyCollection<SessionRef> sameDay, DateOnly date, string start)
    {
        var exact = sameDay.Where(s => s.StartTime == start).MinBy(s => s.Id);
        if (exact != null) return exact;

        var loose = sameDay.Where(s => string.IsNullOrEmpty(s.StartTime)).ToList();
        return loose.FirstOrDefault(s => s.ExternalId == DayExternalId(date)) ?? loose.MinBy(s => s.Id);
    }

    /// <summary>Ключ источника сессии дня, как у ручной заливки («20261201»).</summary>
    public static string DayExternalId(DateOnly date) => date.ToString("yyyyMMdd");

    /// <summary>
    /// Ключ новой сессии, заведённой вводом из сетки: ключ дня; занят (в этот день уже есть сессия
    /// другого занятия) — ключ дня с началом («20261201-2000»); занят и он — null (вызывающий берёт
    /// случайный, как у тренировки, заведённой кнопкой).
    /// </summary>
    public static string? NewExternalId(DateOnly date, string start, IReadOnlyCollection<string> taken)
    {
        var day = DayExternalId(date);
        if (!taken.Contains(day)) return day;
        var session = $"{day}-{start.Replace(":", "")}";
        return taken.Contains(session) ? null : session;
    }

    /// <summary>Пол строки времён — из карточки пловца (И14): «M»/«F» локальных и полные слова isr.</summary>
    public static string Gender(string? cardGender) => cardGender?.Trim().ToLowerInvariant() switch
    {
        "male" or "m" => "male",
        "female" or "f" => "female",
        _ => "",
    };
}
