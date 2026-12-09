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

    private static bool IsHostOrSubdomain(string host, string domain) =>
        host.Equals(domain, StringComparison.OrdinalIgnoreCase)
        || host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
}
