namespace Swimm.Application.Mapping;

/// <summary>
/// Темп обращений к loglig.com / isr.org.il — одна пауза на ВЕСЬ процесс, а не своя у каждой
/// службы (docs/plans/prod-auto-pull-plan.md, «Темп запросов к loglig»).
///
/// Зачем. С 03.12.2026 loglig режет частые запросы: ответ 429 и страница «יותר מדי בקשות»,
/// доступ с адреса закрыт на часы. Замер по телеметрии (AppDependencies): блок приходит после
/// ~150 запросов подряд при нашем прежнем темпе 30 в минуту — и у прода (ночной обход
/// стартовых протоколов, 03–05.12), и у ProdAdmin (три импорта подряд, 05.12). Свои паузы
/// у служб были (~1 с), но каждая считала только себя, а после импорта их идёт несколько сразу.
///
/// Оба значения — в /Admin/Settings, читаются на каждом запросе: поднять паузу можно без деплоя.
/// </summary>
public static class OutboundPaceRules
{
    /// <summary>Минимальный промежуток между двумя запросами процесса, мс.</summary>
    public const string GapKey = "LogligRequestGapMs";

    /// <summary>6 с = 10 запросов в минуту: втрое реже темпа, на котором пришёл блок.</summary>
    public const int DefaultGapMs = 6000;

    public const int MinGapMs = 0;
    public const int MaxGapMs = 60_000;

    /// <summary>На сколько минут замолчать после ответа 429; 0 — не замолкать.</summary>
    public const string BlockPauseKey = "LogligBlockPauseMinutes";

    /// <summary>
    /// 3 часа: 05.12 прод получил 429 в 02:38 UTC и снова работал в 05:20; 04.12 повторные
    /// попытки шли три часа и все получали отказ.
    /// </summary>
    public const int DefaultBlockPauseMinutes = 180;

    public const int MinBlockPauseMinutes = 0;
    public const int MaxBlockPauseMinutes = 1440;

    public static bool IsValidGap(int ms) => ms is >= MinGapMs and <= MaxGapMs;

    public static bool IsValidBlockPause(int minutes) =>
        minutes is >= MinBlockPauseMinutes and <= MaxBlockPauseMinutes;

    /// <summary>
    /// Запрос идёт к loglig или сайту федерации (его страницы соревнований отдаёт тот же loglig —
    /// блок-страница на isr.org.il/comp.asp та же). Остальные адреса пауза не касается.
    /// </summary>
    public static bool IsPacedHost(Uri? uri)
    {
        if (uri is null || !uri.IsAbsoluteUri) return false;
        var host = uri.Host;
        return IsHostOrSubdomain(host, "loglig.com") || IsHostOrSubdomain(host, "isr.org.il");
    }

    /// <summary>
    /// Ключ остановки после 429 — адрес вместе с портом: «loglig.com:2053», «loglig.com», «isr.org.il».
    /// С 08.12.2026 loglig закрыл нашему клиенту только :2053 (программа, старт-листы, результаты по
    /// заплывам), а PDF протокола на loglig.com:443 и isr.org.il отвечали 200 — общий стоп на всё
    /// заодно гасил «Входящие» и затягивание протоколов.
    /// </summary>
    public static string BlockKey(Uri uri) => uri.Authority.ToLowerInvariant();

    /// <summary>
    /// Заголовок <c>Retry-After</c> ответа 429 — строкой для лога: «нет», «300 с» или
    /// «до 2026-12-09 15:00:00Z (через 300 с)»; не разобрался — как прислали. Узнать, просит ли loglig
    /// переждать и сколько (09.12.2026: заголовок ни разу не смотрели, в телеметрии только код).
    /// </summary>
    public static string DescribeRetryAfter(TimeSpan? delta, DateTimeOffset? date, string? raw, DateTime nowUtc)
    {
        if (delta is { } d) return $"{(long)d.TotalSeconds} с";
        if (date is { } at)
        {
            var left = (long)Math.Max(0, (at.UtcDateTime - nowUtc).TotalSeconds);
            return $"до {at.UtcDateTime:yyyy-MM-dd HH:mm:ss}Z (через {left} с)";
        }
        return string.IsNullOrWhiteSpace(raw) ? "нет" : raw.Trim();
    }

    /// <summary>
    /// Выключатель «ходить ли на loglig.com:2053» для ручной работы — всё, что запускает админ:
    /// превью и импорт протокола (карточки пловцов, сезон, участники), «После импорта» (Loglig-id,
    /// промежуточные), проверки пар клубов, CLI. Решение Влада 09.12.2026: пока :2053 отвечает
    /// нам 429, не стучаться туда вовсе — и не продлевать бан.
    /// </summary>
    public const string Loglig2053ManualKey = "Loglig2053ManualEnabled";

    /// <summary>
    /// То же для фоновых задач расписания (<c>ScheduledJob</c>: results-auto, start-list, ночной
    /// обход loglig-строк и др.). Отдельно от ручного: открыть админу :2053 для одного протокола,
    /// не выпуская туда фон.
    /// </summary>
    public const string Loglig2053JobsKey = "Loglig2053JobsEnabled";

    /// <summary>Без записи в базе — ходим, как до выключателя.</summary>
    public const bool DefaultLoglig2053Enabled = true;

    /// <summary>Запрос к страницам loglig на порту 2053 (программа, старт-листы, карточки, заплывы).</summary>
    public static bool IsLoglig2053(Uri? uri) =>
        uri is { IsAbsoluteUri: true } && uri.Port == 2053 && IsHostOrSubdomain(uri.Host, "loglig.com");

    /// <summary>Какой выключатель смотреть: внутри прогона расписания — фоновый, иначе — ручной.</summary>
    public static string Loglig2053KeyFor(string? currentJob) =>
        currentJob is null ? Loglig2053ManualKey : Loglig2053JobsKey;

    /// <summary>
    /// Можно ли сейчас на loglig.com:2053 — тот же выключатель, что смотрит <c>OutboundPaceHandler</c>
    /// (фон или ручная работа — по <see cref="BackgroundJobScope"/>). Шаги после импорта, которые
    /// целиком живут на :2053 (клубный зачёт, промежуточные, игроки по строкам, пол с карточек),
    /// спрашивают это ДО запуска: выключено — шаг не стартует и пишет почему, а не падает на отказе
    /// (решение Влада 09.12.2026).
    /// </summary>
    public static bool Loglig2053Allowed(Abstractions.ISettingsService settings) =>
        settings.GetValue(Loglig2053KeyFor(BackgroundJobScope.Current), DefaultLoglig2053Enabled);

    /// <summary>Итог пропущенного шага: «пропущено — loglig.com:2053 выключен (Loglig2053ManualEnabled)».</summary>
    public static string Loglig2053SkippedText() =>
        $"пропущено — loglig.com:2053 выключен ({Loglig2053KeyFor(BackgroundJobScope.Current)})";

    private static bool IsHostOrSubdomain(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase)
        || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
}
