using Azure.Monitor.OpenTelemetry.AspNetCore;
using Npgsql;
using OpenTelemetry.Instrumentation.AspNetCore;
using OpenTelemetry.Instrumentation.Http;
using OpenTelemetry.Logs;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Swimm.API.Hosting;

namespace Swimm.API.Telemetry;

/// <summary>
/// Отправка телеметрии в Application Insights (docs/plans/application-insights-plan.md, А2).
/// Только сервер: браузерный SDK не ставим (куки, согласие, на сайте дети).
/// </summary>
public static class SwimmTelemetryExtensions
{
    internal const string AspNetCoreRedactionOffKey = "OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_DISABLE_URL_QUERY_REDACTION";
    internal const string HttpClientRedactionOffKey = "OTEL_DOTNET_EXPERIMENTAL_HTTPCLIENT_DISABLE_URL_QUERY_REDACTION";

    /// <summary>
    /// Statsbeat — служебная статистика SDK для Microsoft (версия, регион, сколько пакетов ушло).
    /// Нам пользы ноль, выключено решением Влада 17.11. Экспортёр читает только переменную
    /// окружения процесса и кэширует её при создании (DefaultPlatform), поэтому ставим её здесь,
    /// до UseAzureMonitor, — а не настройкой App Service: так выключено и на проде, и в ProdAdmin.
    /// </summary>
    internal const string StatsbeatDisabledVariable = "APPLICATIONINSIGHTS_STATSBEAT_DISABLED";

    public static WebApplicationBuilder AddSwimmTelemetry(this WebApplicationBuilder builder)
    {
        if (!HostingMode.TelemetryEnabled(builder.Configuration)) return builder;
        ColdStart.Touch();

        var roleName = TelemetryRoleName.Resolve(builder.Configuration, builder.Environment);
        var connectionString = builder.Configuration[HostingMode.TelemetryConnectionStringKey]!;

        Environment.SetEnvironmentVariable(StatsbeatDisabledVariable, "true");

        // ⚠ ДО UseAzureMonitor: процессор вычистки должен стоять в цепочке раньше экспортёра.
        builder.Services.AddSwimmTelemetryGuards(builder.Configuration);

        builder.Services.AddOpenTelemetry()
            .UseAzureMonitor(o =>
            {
                o.ConnectionString = connectionString;
                // Выборку задаём явно (А2.6): умолчание пакета 1.6.0 — 5 трасс в секунду, и оно
                // менялось между версиями. Трафик мал, при 100 % видна каждая ошибка; страховка
                // от счёта — дневной лимит приёма на ресурсе (А1.3).
                o.SamplingRatio = 1.0F;
                o.TracesPerSecond = null;
            })
            // ПОСЛЕ UseAzureMonitor: детектор App Service ставит service.name = имя сайта,
            // а при слиянии ресурсов побеждает добавленный позже.
            // Версия сборки (коммит) — в Azure колонка AppVersion: видно, какая выкатка что сделала.
            .ConfigureResource(r => r.AddService(serviceName: roleName, serviceVersion: TelemetryVersion.Current))
            // Postgres (А2.7): длительность и текст SQL с плейсхолдерами ($1), без значений параметров.
            .WithTracing(t => t.AddNpgsql());

        // В Azure — только Warning и выше (А2.5). Правило для провайдера важнее общих правил
        // Logging:LogLevel, поэтому Information категорий не просочится. Консоль — как была.
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>(null, LogLevel.Warning);
        // Исключение для учёта читающих клиентов (З2а): его сводка — Information, а в Azure нужна. Правило
        // с категорией точнее общего «null», поэтому остальной Information по-прежнему не уходит.
        builder.Logging.AddFilter<OpenTelemetryLoggerProvider>(ReadApiWatch.LoggerCategory, LogLevel.Information);

        return builder;
    }

    /// <summary>
    /// Фильтр запросов и вычистка адресов — без экспортёра, чтобы тест собрал тот же конвейер со
    /// своим сборщиком спанов (TelemetryRedactionTests).
    /// </summary>
    internal static IServiceCollection AddSwimmTelemetryGuards(this IServiceCollection services, ConfigurationManager configuration)
    {
        // UseAzureMonitor() выключает встроенную вычистку строки запроса (ставит эти ключи в True,
        // если они не заданы). Задаём false последним источником — его не перебьёт и переменная
        // окружения: выключать вычистку на этом сайте незачем.
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [AspNetCoreRedactionOffKey] = "false",
            [HttpClientRedactionOffKey] = "false",
        });

        // SQL (решение Влада 19.11): сначала счётчик команд на запрос, потом фильтр быстрых — порядок важен.
        var sqlMinMs = configuration.GetValue(SqlSpans.MinDurationMsKey, SqlSpans.DefaultMinDurationMs);
        // Метка фоновой задачи (swimm.source=job) — на старте спана, до фильтров.
        services.ConfigureOpenTelemetryTracerProvider(t => t
            .AddProcessor(new JobTelemetryProcessor())
            .AddProcessor(new SqlRequestStatsProcessor())
            .AddProcessor(new FastSqlSpanFilter(TimeSpan.FromMilliseconds(sqlMinMs)))
            .AddProcessor(new TelemetryRedactionProcessor()));

        services.Configure<AspNetCoreTraceInstrumentationOptions>(o =>
        {
            o.Filter = ctx => TelemetryRequestFilter.ShouldRecord(ctx.Request.Path);
            // Своя вычистка поверх встроенной: правило строже (/auth — целиком, см. QueryStringRedactor).
            o.EnrichWithHttpRequest = (activity, request) =>
            {
                TelemetryRedactionProcessor.Redact(activity);
                // Кто прислал и холодный ли старт (решение Влада 19.11) — страница считает p95 по людям.
                // Адрес соединения здесь ещё ДО UseForwardedHeaders: заголовками его не подменить.
                activity.SetTag(RequestSource.Tag, RequestSource.Classify(
                    request.Headers.UserAgent.ToString(),
                    request.Headers.ContainsKey(RequestSource.WarmupHeader),
                    request.HttpContext.Connection.RemoteIpAddress));
                if (ColdStart.IsCold()) activity.SetTag(ColdStart.Tag, true);
                // С какого внешнего сайта пришли (решение Влада 29.11) — только имя сайта, без адреса страницы.
                var referer = request.Headers.Referer.ToString();
                if (RequestReferrer.ExternalHost(referer, request.Host.Host) is { } referrer)
                    activity.SetTag(RequestReferrer.Tag, referrer);
                // С какой страницы сайта пришёл запрос API (решение Влада 29.11) — только путь страницы.
                if (request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
                    && RequestReferrer.SameSitePage(referer, request.Host.Host) is { } page)
                    activity.SetTag(RequestReferrer.PageTag, page);
            };
            // Сканер уязвимостей — по ответу: 404 на адрес из шаблона (решение Влада 29.11). Путь здесь уже
            // исходный — перерисовка через /error его восстанавливает. Прогрев (warmup) не трогаем.
            o.EnrichWithHttpResponse = (activity, response) =>
            {
                if (RequestSource.IsScannerProbe(response.StatusCode, response.HttpContext.Request.Path.Value)
                    && activity.GetTagItem(RequestSource.Tag) as string != RequestSource.Warmup)
                    activity.SetTag(RequestSource.Tag, RequestSource.Scanner);
                // Настоящий адрес (страна и город в Azure) и «живой за день» (решение Влада 07.12). На ответе:
                // адрес соединения уже переписан ForwardedHeaders, вход уже прочитан.
                VisitorTelemetry.Enrich(activity, response.HttpContext, VisitorTelemetry.Shared, CompetitionVisits.Shared);
            };
        });

        services.Configure<HttpClientTraceInstrumentationOptions>(o =>
        {
            o.EnrichWithHttpRequestMessage = (activity, _) => TelemetryRedactionProcessor.Redact(activity);
        });

        return services;
    }
}
