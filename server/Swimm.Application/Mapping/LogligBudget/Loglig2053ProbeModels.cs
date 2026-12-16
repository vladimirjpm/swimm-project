namespace Swimm.Application.Mapping;

/// <summary>
/// Исход одной пробы темпа :2053 (задача <c>loglig-2053-probe</c>) — он же JSON в <c>Sys_JobRunLog.Details</c>
/// (<see cref="Loglig2053ProbeRules.Serialize"/>). Следующая проба читает его, чтобы продолжить счёт «подряд без 429».
/// </summary>
/// <param name="Status"><see cref="Loglig2053ProbeRules.Ok"/> / <see cref="Loglig2053ProbeRules.TooMany"/> /
/// <see cref="Loglig2053ProbeRules.Blocked"/> / <see cref="Loglig2053ProbeRules.Error"/>.</param>
/// <param name="AtUtc">Когда проба шла.</param>
/// <param name="Process">prod / prodadmin / local (<see cref="Loglig2053Process"/>).</param>
/// <param name="HttpStatus">Код ответа; null — ответа не было (закрыто, сбой сети).</param>
/// <param name="RetryAfterSeconds">Retry-After ответа 429 в секундах; null — заголовка нет.</param>
/// <param name="BlockedUntilUtc">«:2053 закрыт до» процесса после этой пробы (429 — новый срок, blocked — действующий).</param>
/// <param name="ProbesSinceLast429">Сколько проб подряд получили ответ не 429 с прошлого 429 (у ok — вместе с этой, у 429 —
/// до неё; blocked и error счёт не двигают).</param>
/// <param name="RequestsTodayProcess">Запросов процесса к :2053 за сутки по Израилю — все виды из <c>Sys_Loglig2053Counts</c>.</param>
/// <param name="RequestsSinceLast429Process">Запросов процесса с суток прошлого 429 (включая те сутки целиком) до сейчас;
/// прошлого 429 не было — с начала счётчика.</param>
/// <param name="RequestsSinceDay">С каких суток сумма <paramref name="RequestsSinceLast429Process"/>; null — с начала счётчика.</param>
/// <param name="Previous429AtUtc">Прошлый ответ 429 пробе до этой (переносится от пробы к пробе).</param>
/// <param name="ErrorMessage">Текст сбоя (status = error).</param>
/// <param name="UserAgent">Режим User-Agent пробы (<see cref="Loglig2053ProbeUserAgent"/>): neutral / none. У строк до настройки — none (заголовка тогда не было).</param>
/// <param name="Denial">У 429 — кто отказал: Cloudflare или сервер, заголовки cf-* и страница (<see cref="OutboundDenialRules"/>).</param>
public sealed record Loglig2053ProbeOutcome(
    string Status,
    DateTime AtUtc,
    string Process,
    int? HttpStatus = null,
    long? RetryAfterSeconds = null,
    DateTime? BlockedUntilUtc = null,
    int ProbesSinceLast429 = 0,
    int? RequestsTodayProcess = null,
    int? RequestsSinceLast429Process = null,
    DateOnly? RequestsSinceDay = null,
    DateTime? Previous429AtUtc = null,
    string? ErrorMessage = null,
    string UserAgent = Loglig2053ProbeUserAgent.None,
    OutboundDenial? Denial = null);

/// <summary>Что случилось с самим запросом пробы — вход <see cref="Loglig2053ProbeRules.Next"/>.</summary>
public sealed record Loglig2053ProbeAttempt(
    string Status, int? HttpStatus = null, long? RetryAfterSeconds = null, DateTime? BlockedUntilUtc = null,
    string? ErrorMessage = null,
    string UserAgent = Loglig2053ProbeUserAgent.None,
    OutboundDenial? Denial = null);

/// <summary>Строка журнала пробы для карточки дашборда (<c>Sys_JobRunLog</c>, UTC).</summary>
public sealed record Loglig2053ProbeRun(DateTime StartedAt, bool Success, string? Summary, string? Error, string? Details);

/// <summary>Один ответ 429 пробе — строка таблицы «последние 429» на дашборде.</summary>
/// <param name="AtText">Время по Израилю «16.12 15:00 IL».</param>
/// <param name="ProbesBefore">Проб подряд без 429 перед этим.</param>
/// <param name="RequestsSincePrevious">Запросов процесса с суток прошлого 429; null — не посчиталось.</param>
/// <param name="SinceDay">С каких суток счёт; null — с начала счётчика.</param>
/// <param name="RetryAfterText">«12 ч 33 мин» или «нет».</param>
/// <param name="UntilText">«17.12 00:00 IL»; null — срока нет.</param>
public sealed record Loglig2053Probe429(
    DateTime At, string AtText, string Process, int ProbesBefore, int? RequestsSincePrevious, DateOnly? SinceDay,
    long? RetryAfterSeconds, string RetryAfterText, DateTime? UntilUtc, string? UntilText,
    string UserAgent = Loglig2053ProbeUserAgent.None, string? DeniedBy = null, string? DenialText = null);

/// <summary>Раздел «Проба :2053» карточки loglig дашборда /Admin.</summary>
/// <param name="LastStatus">Исход последней пробы (<see cref="Loglig2053ProbeRules"/>) или «failed» — прогон упал; null — проб не было.</param>
/// <param name="Streak">Проб подряд без 429 сейчас.</param>
/// <param name="NextText">«17.12 03:00 IL», «пора — при ближайшей проверке», «выключена».</param>
/// <param name="Recent429">До <see cref="Loglig2053ProbeRules.RecentLimit"/> последних ответов 429, свежие первыми.</param>
/// <param name="ProbeOnly">«:2053 только пробе» (<see cref="OutboundPaceRules.Loglig2053ProbeOnlyKey"/>) включено.</param>
/// <param name="UserAgent">Текущий режим User-Agent пробы (настройка <see cref="Loglig2053ProbeUserAgent.SettingKey"/>).</param>
/// <param name="ByUserAgent">Счёт по режимам за журнал — сравнить, сколько выдерживает каждый.</param>
public sealed record Loglig2053ProbeCard(
    bool Enabled, string EnabledKey, int IntervalHours, string IntervalKey,
    DateTime? LastAt, string? LastAtText, string? LastStatus, string? LastSummary,
    int Streak, DateTime? NextDueAt, string NextText,
    IReadOnlyList<Loglig2053Probe429> Recent429,
    bool ProbeOnly = false, string ProbeOnlyKey = OutboundPaceRules.Loglig2053ProbeOnlyKey,
    string UserAgent = Loglig2053ProbeUserAgent.Neutral, string UserAgentKey = Loglig2053ProbeUserAgent.SettingKey,
    IReadOnlyList<Loglig2053ProbeUaTally>? ByUserAgent = null);

/// <summary>Счёт по режиму User-Agent за журнал пробы (≤ 50 прогонов): сколько запросов ушло (ответ пришёл) и сколько из них 429.</summary>
public sealed record Loglig2053ProbeUaTally(string UserAgent, int Probes, int TooMany);
