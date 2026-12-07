namespace Swimm.Application.Dtos;

/// <summary>
/// Посетители прод-сайта за неделю — блок «Посетители» на /Admin/AppInsights (решение Влада 07.12.2026).
/// Источник — телеметрия запросов сайта (Log Analytics, <c>AppRequests</c>, роль <c>swimhub-web</c>) с
/// метками <c>swimm.human</c> / <c>swimm.signed_in</c> (Swimm.API/Telemetry/VisitorTelemetry.cs).
/// </summary>
/// <param name="Connection">Состояние чтения из Azure — как у /Admin/AppInsights.</param>
/// <param name="Days">По дням (Израиль), свежие первыми.</param>
/// <param name="Places">Страны и города живых посетителей за неделю, частые первыми.</param>
public sealed record VisitorStats(
    AppInsightsConnection Connection,
    int Days7,
    IReadOnlyList<VisitorDay> Days,
    IReadOnlyList<VisitorPlace> Places,
    DateTime GeneratedAt);

/// <summary>Один день по Израилю.</summary>
/// <param name="Humans">Живых посетителей: страница сайта выполнила скрипт, User-Agent не робота. Адрес + браузер = один.</param>
/// <param name="SignedIn">Пользователей с входом (по id).</param>
/// <param name="PageLoads">Открытий страниц не-роботами (сам HTML, без запросов API).</param>
/// <param name="BotPageLoads">Открытий страниц представившимися роботами (поисковики, превью ссылок).</param>
/// <param name="BotRequests">Всех запросов роботов.</param>
/// <param name="ScannerRequests">Проб сканеров уязвимостей.</param>
public sealed record VisitorDay(
    DateTime Day, long Humans, long SignedIn, long PageLoads, long BotPageLoads, long BotRequests, long ScannerRequests);

/// <summary>Место по адресу посетителя (Azure определяет его при приёме, адрес обнуляет).</summary>
/// <param name="Humans">Посетителе-дней: один человек, заходивший три дня, — три.</param>
public sealed record VisitorPlace(string Country, string City, long Humans);
