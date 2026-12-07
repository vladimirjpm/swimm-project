using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.Extensions.Options;
using Microsoft.Net.Http.Headers;

namespace Swimm.API.Hosting;

/// <summary>
/// Ступень 2 «без наших выводов» (З3б, <c>docs/plans/api-scrape-protection-plan.md</c>) для JSON-ответов
/// контроллеров. Глобальный фильтр результата: срабатывает, только когда <see cref="ReadApiDegrade.StripsDerived"/>,
/// иначе ответ не трогается вовсе (ступени 0–1 — байт-в-байт как раньше).
/// <list type="bullet">
/// <item><c>CachedJson</c> отдаёт <see cref="ContentResult"/> с JSON из кэша — урезается копия, кэш остаётся полным;</item>
/// <item><c>Ok(...)</c> (<see cref="ObjectResult"/>) — сериализуется теми же настройками MVC и урезается;</item>
/// <item>заголовки: <c>Cache-Control: private, no-store</c> и без <c>ETag</c> — урезанное не должен запомнить ни
///   браузер, ни прокси, ни CDN, а ETag полного ответа не должен совпасть с урезанным.</item>
/// </list>
/// Сработало (хоть одно значение заменено) — <see cref="ReadApiWatch.CountStripped"/>: цифра для /Admin/ApiProtection.
/// Тихо: ни заголовка, ни поля о ступени — ответ просто короче.
/// </summary>
public sealed class ReadApiStripFilter(IOptions<JsonOptions> json, ReadApiWatch watch) : IAsyncResultFilter
{
    /// <summary>Заголовок кэша урезанного ответа.</summary>
    public const string NoStore = "private, no-store";

    public Task OnResultExecutionAsync(ResultExecutingContext context, ResultExecutionDelegate next)
    {
        var http = context.HttpContext;
        if (ReadApiDegrade.StripsDerived(http)) Apply(context, http);
        return next();
    }

    private void Apply(ResultExecutingContext context, HttpContext http)
    {
        // Заголовки — у любого ответа ступени 2, даже если в нём не нашлось наших полей: решение «не кэшировать»
        // не должно зависеть от содержимого.
        http.Response.Headers[HeaderNames.CacheControl] = NoStore;
        http.Response.Headers.Remove(HeaderNames.ETag);

        var (body, status) = context.Result switch
        {
            ContentResult c when IsJson(c.ContentType) => (c.Content, c.StatusCode),
            // Строку MVC отдаёт text/plain — не JSON, наших полей в ней нет.
            ObjectResult { Value: not null and not string } o => (
                JsonSerializer.Serialize(o.Value, o.Value.GetType(), json.Value.JsonSerializerOptions), o.StatusCode),
            _ => ((string?)null, (int?)null),
        };
        if (body is null) return;

        var (stripped, removed) = DerivedFieldStripper.Strip(http.Request.Path.Value, body);
        context.Result = new ContentResult
        {
            Content = stripped,
            ContentType = "application/json; charset=utf-8",
            StatusCode = status,
        };
        if (removed > 0 && ReadApiRateLimiter.PartitionKey(http) is { } key) watch.CountStripped(key);
    }

    private static bool IsJson(string? contentType) =>
        contentType is not null && contentType.Contains("json", StringComparison.OrdinalIgnoreCase);
}
