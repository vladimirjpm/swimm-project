using Swimm.Application.Constants;
using Swimm.Application.Abstractions;

namespace Swimm.Application.Mapping;

/// <summary>Итог шага ночи.</summary>
/// <param name="Row">Строка таблицы (<see cref="Loglig2053Rows"/>).</param>
/// <param name="Requests">Запросов к :2053 ушло в сеть.</param>
/// <param name="Text">Итог словами для строки прогона: «клуб 2 из 5», «пол 8», «не дошли: остаток 0».</param>
/// <param name="Stopped">Шаг оборван отказом :2053 (потолок / 429) — остальные шаги ночи не идут.</param>
/// <param name="Ran">Шаг запускался (false — не дошли, выключен).</param>
public sealed record LogligNightStepReport(string Row, int Requests, string Text, bool Stopped = false, bool Ran = true);

/// <summary>Итог ночи :2053 (служба <see cref="JobNames.LogligRowsNight"/>).</summary>
/// <param name="Queue">Постановка в очередь (без сети; идёт всегда, и на уровне 1).</param>
/// <param name="NotRunning">Почему ночь не идёт (уровень 1, :2053 выключен фону, «закрыт до»); null — шла.</param>
/// <param name="Requests">Запросов к :2053 за ночь.</param>
/// <param name="Steps">Шаги по порядку таблицы.</param>
/// <param name="Stopped">Текст отказа, оборвавшего ночь; null — не обрывалась.</param>
/// <param name="Live">Живых элементов очереди после ночи (pending + partial).</param>
public sealed record LogligNightReport(
    LogligNightEnqueueReport Queue, string? NotRunning, int Requests,
    IReadOnlyList<LogligNightStepReport> Steps, string? Stopped, int Live);

/// <summary>
/// Правила ночи :2053 (этап 2б): какие строки таблицы — шаги ночи, с какого остатка шаг запускается, каким тумблером
/// выключается, почему ночь не идёт вовсе. Чистые.
/// </summary>
public static class LogligNightRules
{
    /// <summary>Строки таблицы, которые ведёт ночь; порядок выполнения — <see cref="Loglig2053Table.Ordered"/>.</summary>
    public static readonly IReadOnlySet<string> Rows = new HashSet<string>
    {
        Loglig2053Rows.ClubNew, Loglig2053Rows.HeatPages, Loglig2053Rows.GenderCard, Loglig2053Rows.Verify, Loglig2053Rows.Scale,
        Loglig2053Rows.Splits, Loglig2053Rows.ClubRepeat,
    };

    /// <summary>Проверка предложенного id — только при остатке от трёх (иначе карточки дробятся по ночам без толку).</summary>
    public const int VerifyMinRoom = 3;

    /// <summary>Промежуточные: сетка дисциплин (1 запрос) + хотя бы одна дисциплина.</summary>
    public const int SplitsMinRoom = 2;

    /// <summary>
    /// С какого остатка шаг запускается: проверка id — от <see cref="VerifyMinRoom"/>, шкала — «всё или ничего»,
    /// от <see cref="LogligNightQueueRules.ScalePagesNeeded"/>; прочие — от 1.
    /// </summary>
    public static int MinRoom(string row) => row switch
    {
        Loglig2053Rows.Verify => VerifyMinRoom,
        Loglig2053Rows.Scale => LogligNightQueueRules.ScalePagesNeeded,
        Loglig2053Rows.Splits => SplitsMinRoom,
        _ => 1,
    };

    /// <summary>
    /// Тумблер шага: отдельные службы <c>swimmer-club-check</c> и <c>loglig-verify</c> с 2б не ходят по расписанию — их
    /// тумблеры выключают шаг ночи; пол — тумблер «пол с карточек» (<see cref="LogligCardGenderRule.SettingKey"/>).
    /// null — шаг включён; иначе ключ настройки, которой он выключен.
    /// </summary>
    public static string? OffBy(string row, ISettingsService settings)
    {
        var key = row switch
        {
            Loglig2053Rows.ClubNew or Loglig2053Rows.ClubRepeat => JobNames.Get(JobNames.SwimmerClubCheck) is var c && !c.IsEnabled(settings) ? c.EnabledKey : null,
            Loglig2053Rows.Verify => JobNames.Get(JobNames.LogligVerify) is var v && !v.IsEnabled(settings) ? v.EnabledKey : null,
            Loglig2053Rows.GenderCard => settings.GetValue(LogligCardGenderRule.SettingKey, true) ? null : LogligCardGenderRule.SettingKey,
            _ => null,
        };
        return key;
    }

    /// <summary>Почему ночь не идёт вовсе: уровень 1, выключатель :2053 фону, «закрыт до». null — идёт.</summary>
    /// <param name="closedText">Почему :2053 закрыт (<c>OutboundPaceRules.Loglig2053SkippedText(settings)</c>); null — текст выключателя фона.</param>
    public static string? NotRunning(int level, bool open, DateTime? blockedUntilUtc, string? closedText = null) =>
        level <= LogligLevels.Level1 ? LevelOneText
        : !open ? closedText ?? OutboundPaceRules.Loglig2053SkippedText()
        : blockedUntilUtc is DateTime until ? $"loglig.com:2053 закрыт до {IsraelTime.ToLocal(until):dd.MM HH:mm} (Израиль)"
        : null;

    /// <summary>Ключ «закрыт до» адреса :2053 в <see cref="IOutboundPaceStatus.BlockedHosts"/> (<see cref="OutboundPaceRules.BlockKey"/>).</summary>
    public const string BlockKey = "loglig.com:2053";

    public const string LevelOneText ="уровень 1 — карточки не идут, очередь копится";

    /// <summary>Короткое имя шага в строке итога.</summary>
    public static string Label(string row) => row switch
    {
        Loglig2053Rows.ClubNew => "клуб",
        Loglig2053Rows.HeatPages => "страницы",
        Loglig2053Rows.GenderCard => "пол",
        Loglig2053Rows.Verify => "проверка id",
        Loglig2053Rows.Scale => "шкала",
        Loglig2053Rows.Splits => "промежуточные",
        Loglig2053Rows.ClubRepeat => "клуб (повтор)",
        _ => row,
    };

    /// <summary>«клуб: не дошли — остаток 0» / «… — стоп ночи» / «… — выключено (Key)».</summary>
    public static LogligNightStepReport NotReached(string row, string why) =>
        new(row, 0, $"{Label(row)}: не дошли — {why}", Ran: false);

    /// <summary>
    /// Итог ночи одной строкой (история <c>Sys_JobRunLog</c>): «запросов 41 · клуб 2 из 5 · страницы: 3 старта, 27 стр. ·
    /// пол 8 · проверка id: не дошли — остаток 2 · в очереди 4» или «поставлено 2, ночь не идёт: уровень 1 … · в очереди 6».
    /// </summary>
    public static string Summary(LogligNightReport r)
    {
        var queued = r.Queue.Added + r.Queue.Reopened;
        var noLoglig = r.Queue.NoLoglig > 0 ? $" · без loglig-id {r.Queue.NoLoglig} дн." : "";
        if (r.NotRunning is { } why)
            return $"поставлено {queued}, ночь не идёт: {why} · в очереди {r.Live}{noLoglig}";
        var parts = new List<string> { $"запросов {r.Requests}" };
        if (queued > 0) parts.Add($"поставлено {queued}");
        parts.AddRange(r.Steps.Select(s => s.Text));
        if (r.Stopped is { } stop) parts.Add($"ночь оборвана: {stop}");
        parts.Add($"в очереди {r.Live}");
        return string.Join(" · ", parts) + noLoglig;
    }
}
