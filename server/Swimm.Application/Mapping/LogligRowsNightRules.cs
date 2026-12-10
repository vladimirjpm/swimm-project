using Swimm.Application.Constants;

namespace Swimm.Application.Mapping;

/// <summary>
/// День, затянутый недавно, у личных строк которого ещё нет игрока loglig (<c>Results.LogligPlayerId</c>, Р122) —
/// сырьё для ночной службы <see cref="JobNames.LogligRowsNight"/>.
/// </summary>
/// <param name="OrgCompId">compID isr.org.il у самого дня (у дня многодневки без штампа — null, И-60).</param>
/// <param name="EventOrgCompId">compID события, в которое входит день (для дня без своего штампа).</param>
/// <param name="CompLogligId">loglig-id соревнования по строке «Входящих» этого compID (дня или события); null — нет.</param>
/// <param name="SiblingLogligId">Р124: день затянут кнопкой «Затянуть этот день» — номер соседа на loglig.</param>
public sealed record LogligRowsNightDay(
    int CompetitionId, int? OrgCompId, int? EventOrgCompId, int? CompLogligId, int? SiblingLogligId, DateTime ImportedAt);

/// <summary>Что обойти ночью: соревнование по compID или (Р124) один день со страницами соседа.</summary>
/// <param name="DayId">Только у дня-соседа: прогон по этому дню и <paramref name="LogligId"/>.</param>
public sealed record LogligRowsNightTarget(int OrgCompId, int? DayId, int? LogligId)
{
    /// <summary>«compID 1505» или «день #1923 (loglig 41431)».</summary>
    public string Label => DayId is int day ? $"день #{day} (loglig {LogligId})" : $"compID {OrgCompId}";
}

/// <summary>Итог ночного прогона: сколько ждало, сколько пройдено, что записано.</summary>
/// <param name="Pending">Стартов к обходу (после склейки дней в соревнования).</param>
/// <param name="NoLoglig">Дней без игрока, у которых loglig-id взять неоткуда — их не обойти.</param>
/// <param name="Done">Пройдено (шаг игроков отработал, пусть и неполно).</param>
/// <param name="Failed">Шаг игроков не состоялся или сорвался.</param>
/// <param name="NotReached">Не начаты: кончился бюджет ночи — следующая ночь.</param>
public sealed record LogligRowsNightReport(
    int Pending, int NoLoglig, int Done, int Failed, int NotReached,
    int Requests, int RowsWritten, int CardsLinked, int GenderSet, IReadOnlyList<string> Lines,
    string? Skipped = null);

/// <summary>
/// Ночная служба «игроки loglig по строкам + пол» (prod-auto-pull-plan, «Страницы заплывов после
/// импорта», решение Влада 08.12.2026). Импорт из ProdAdmin страницы дисциплин loglig больше не
/// обходит: это лишние ~36 запросов с домашнего адреса на каждый старт. Прод ночью сам находит
/// недавно затянутые дни, у личных строк которых нет игрока loglig, и прогоняет по ним тот же шаг
/// игроков (Р122, с привязкой карточек Р132), что раньше шёл за импортом, а за ним — пол с карточек
/// loglig (Р125). Цена — loglig-id и находка Health «две карточки в одной» появляются наутро.
///
/// Чистые правила: окно ночи, кого брать, бюджет, итог строкой.
/// </summary>
public static class LogligRowsNightRules
{
    /// <summary>Окно по Израилю: с этого часа…</summary>
    public const int FromLocalHour = 1;

    /// <summary>…и до этого (не включая). Утром loglig нужен живым людям и стартовым протоколам.</summary>
    public const int ToLocalHour = 6;

    /// <summary>
    /// Сколько дней назад затянутый день ещё ждёт ночи (по <c>Sys_ImportHistory.ImportDate</c>).
    /// Это и потолок повторов: старт, у которого страницы без ссылок на игроков, обходится не больше
    /// трёх ночей. Помеченные «затянуто без :2053» ждут и вне окна, одну ночь после пометки (10.12.2026).
    /// Старое — CLI <c>--stamp-row-players</c>.
    /// </summary>
    public const int LookbackDays = 3;

    /// <summary>
    /// Новое соревнование после этого времени ночи не начинается. Вместе с потолком одного прогона
    /// (<see cref="LogligRowPlayerRules.Timeout"/>, 25 мин) прогон заканчивается до протухания заявки
    /// (<see cref="JobSchedule.ClaimStaleAfter"/>, 2 ч).
    /// </summary>
    public static readonly TimeSpan RunBudget = TimeSpan.FromMinutes(60);

    /// <summary>Значение <c>trigger</c> в аудите шага игроков.</summary>
    public const string Trigger = "night";

    /// <summary>Актор аудита ночной службы.</summary>
    public const string ActorName = "auto:loglig-rows-night";

    /// <summary>Пора ли по часам. «Раз за ночь» держат журнал задачи (шаг 20 ч) и замок П1.</summary>
    public static bool InNightWindow(DateTime nowUtc)
    {
        var hour = IsraelTime.ToLocal(nowUtc).Hour;
        return hour >= FromLocalHour && hour < ToLocalHour;
    }

    /// <summary>
    /// Дни → что обойти. День-сосед (Р124) — своим днём и номером соседа: по compID события его
    /// страниц не увидеть. Остальные склеиваются в соревнование по compID (своему или события):
    /// шаг игроков по compID берёт все его дни. Без loglig-id — в <c>NoLoglig</c>: читать нечего.
    /// Порядок — кто затянут раньше, тот первый.
    /// </summary>
    public static (IReadOnlyList<LogligRowsNightTarget> Targets, int NoLoglig) Plan(IEnumerable<LogligRowsNightDay> days)
    {
        var targets = new List<LogligRowsNightTarget>();
        var seen = new HashSet<int>();
        var noLoglig = 0;
        foreach (var d in days.OrderBy(d => d.ImportedAt).ThenBy(d => d.CompetitionId))
        {
            var org = d.OrgCompId ?? d.EventOrgCompId;
            if (d.SiblingLogligId is int sibling)
            {
                targets.Add(new LogligRowsNightTarget(org ?? 0, d.CompetitionId, sibling));
                continue;
            }
            if (org is not int compId || d.CompLogligId is null)
            {
                noLoglig++;
                continue;
            }
            if (seen.Add(compId)) targets.Add(new LogligRowsNightTarget(compId, null, null));
        }
        return (targets, noLoglig);
    }
}
