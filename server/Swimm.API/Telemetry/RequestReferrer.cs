using System.Text.RegularExpressions;

namespace Swimm.API.Telemetry;

/// <summary>
/// С какого внешнего сайта пришёл посетитель — тег <see cref="Tag"/> на спане запроса (в Azure —
/// <c>AppRequests.Properties</c>). Решение Влада 29.11.2026: Search Console показывает клики из Google
/// только сводкой, а свой сайт не знал, кто пришёл из Google, кто из Facebook, кто по ссылке из чата.
/// <list type="bullet">
/// <item>Пишем ТОЛЬКО имя сайта (<c>google.com</c>), без пути и строки запроса: в адресе ссылающейся
///   страницы бывают поисковые слова и личные параметры. Ведущее <c>www.</c> снимаем.</item>
/// <item>Переход внутри своего сайта (тот же хост, что у запроса) — метки нет. Поэтому запросы API, которые
///   страница шлёт сама, метку не получают: метка стоит на первом запросе захода — на самой странице.</item>
/// <item>Приложения Android (Google, Gmail) шлют <c>android-app://имя.пакета/</c> — пишем имя пакета.</item>
/// <item>Нет заголовка — метки нет: прямой заход, закладка, многие мессенджеры (WhatsApp заголовок не шлёт).</item>
/// </list>
/// Заголовок присылает клиент — подделывается. Метка для статистики, прав по ней не даём.
/// </summary>
internal static partial class RequestReferrer
{
    internal const string Tag = "swimm.referrer";

    /// <summary>Длиннее имени домена (253) не бывает; всё длиннее — мусор.</summary>
    private const int MaxLength = 253;

    /// <param name="referer">Значение заголовка Referer.</param>
    /// <param name="requestHost">Хост самого запроса (без порта) — переход с него же меткой не считается.</param>
    /// <returns>Имя внешнего сайта в нижнем регистре или null — метку не ставить.</returns>
    internal static string? ExternalHost(string? referer, string? requestHost)
    {
        if (string.IsNullOrWhiteSpace(referer)) return null;
        if (!Uri.TryCreate(referer.Trim(), UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme is not ("http" or "https" or "android-app")) return null;

        var host = StripWww(uri.Host.ToLowerInvariant());
        if (host.Length is 0 or > MaxLength || !HostRx().IsMatch(host)) return null;
        if (!string.IsNullOrEmpty(requestHost) && host == StripWww(requestHost.ToLowerInvariant())) return null;
        return host;
    }

    private static string StripWww(string host) => host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;

    // Буквы, цифры, точка, дефис (и подчёркивание — бывает в именах пакетов Android). IP-адреса тоже проходят.
    [GeneratedRegex(@"^[a-z0-9._-]+$")]
    private static partial Regex HostRx();
}
