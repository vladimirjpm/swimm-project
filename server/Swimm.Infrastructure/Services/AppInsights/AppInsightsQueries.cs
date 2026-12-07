using System.Globalization;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services.AppInsights;

/// <summary>Один запрос KQL страницы: имя (ключ результата) и текст.</summary>
internal sealed record AppInsightsQuery(string Name, string Kql);

/// <summary>
/// Весь KQL страницы /Admin/AppInsights и блока дашборда — в одном файле (план Б1). Каждый запрос
/// сверен на живых данных `swimhub-logs` 17.11.2026 (REST api.loganalytics.io).
///
/// Что важно о данных (живая проверка А2/А3):
/// <list type="bullet">
/// <item>таблицы — <c>AppRequests</c>, <c>AppDependencies</c>, <c>AppExceptions</c>, <c>AppTraces</c>,
///   <c>AppMetrics</c>, <c>Usage</c>; роль — <c>AppRoleName</c>;</item>
/// <item><c>Success=false</c> стоит и у 404 — ошибки сервера только по <c>ResultCode</c> 5xx;</item>
/// <item>фон (вне запроса) — пустой <c>OperationId</c>; <c>OperationName</c> пуст и у исключений из
///   запросов, по нему фон не отличить (правило оповещения <c>swimhub-bg-errors</c>, А4);</item>
/// <item>страницы SPA приходят с конкретным адресом в <c>Name</c> (<c>GET /swimmers/8318</c>), маршруты
///   API — шаблоном (<c>GET api/clubs/{id:int}/overview</c>): числа в пути сводим к <c>{id}</c>;</item>
/// <item>метрики (<c>AppMetrics</c>) сайт шлёт раз в минуту и без трафика — по ним видна тишина;</item>
/// <item><c>Usage.Quantity</c> — МБ, строки почасовые (<c>TimeGenerated</c> — начало часа).</item>
/// </list>
/// Выборка выключена (SamplingRatio=1, А2), поэтому считаем строки, а не <c>ItemCount</c>.
/// Подстановки — только из белых списков (имя роли, длительность числом): ввод пользователя в KQL не попадает.
/// </summary>
internal static class AppInsightsQueries
{
    public const string TotalsName = "totals";
    public const string ExceptionsName = "exceptions";
    public const string SlowName = "slow";
    public const string ErrorsName = "errors";
    public const string BackgroundName = "background";
    public const string ReferrersName = "referrers";

    /// <summary>Сколько строк в таблицах страницы.</summary>
    public const int TopExceptions = 10;
    public const int TopSlow = 10;
    public const int TopErrors = 15;
    public const int TopBackground = 15;
    public const int TopReferrers = 15;

    /// <summary>
    /// Теги сайта на строке запроса (<c>Swimm.API/Telemetry</c>: RequestSource, ColdStart): кто прислал
    /// (visitor | bot | warmup | uptime) и «холодный» ли — первые 10 минут после старта процесса.
    /// Строки до 19.11.2026 тегов не имеют — считаются посетителями и тёплыми.
    /// </summary>
    internal const string SourceTag = "swimm.source";
    internal const string ColdTag = "swimm.cold";

    /// <summary>
    /// С какого внешнего сайта пришёл посетитель (<c>Swimm.API/Telemetry/RequestReferrer</c>): только имя
    /// сайта; переходы внутри сайта метки не имеют. Строки до 29.11.2026 метки не имеют.
    /// </summary>
    internal const string ReferrerTag = "swimm.referrer";

    /// <summary>
    /// С какой страницы своего сайта пришёл запрос API (<c>RequestReferrer.SameSitePage</c>): только путь.
    /// Строки до 29.11.2026 метки не имеют.
    /// </summary>
    internal const string PageTag = "swimm.page";

    /// <summary>
    /// Фильтр «внешний тёплый трафик» для перцентилей и медленных операций (нужны колонки Src, Cold). Без
    /// сканеров (<c>scanner</c>, с 29.11.2026): их быстрые 404 занижали бы p50 посетителей.
    /// </summary>
    internal const string ExternalWarm = "Src !in ('warmup', 'uptime', 'scanner') and not(Cold)";

    /// <summary>Окно запроса для API (timespan): самый длинный период — 7 дней «последней телеметрии» с запасом.</summary>
    public static readonly TimeSpan QueryWindow = TimeSpan.FromDays(8);

    /// <summary>Шесть запросов страницы — уходят параллельно, по одному (не <c>$batch</c>: см. <see cref="AzureLogsQueryRunner"/>).</summary>
    public static IReadOnlyList<AppInsightsQuery> Overview(string roleName, TimeSpan range, int capResetHourUtc) =>
    [
        new(TotalsName, Totals(roleName, range, capResetHourUtc)),
        new(ExceptionsName, Exceptions(roleName, range)),
        new(SlowName, SlowOperations(roleName, range)),
        new(ErrorsName, Errors(roleName, range)),
        new(BackgroundName, Background(roleName, range)),
        new(ReferrersName, Referrers(roleName, range)),
    ];

    /// <summary>Блок дашборда — один запрос: итоги сайта за 24 ч.</summary>
    public static IReadOnlyList<AppInsightsQuery> Summary(int capResetHourUtc) =>
        [new(TotalsName, Totals(AppInsightsRoles.WebRoleName, TimeSpan.FromHours(24), capResetHourUtc))];

    /// <summary>
    /// Одна строка итогов: запросы, 5xx, p50/p95, медленные операции, Postgres, исключения, фон, ошибки
    /// ProdAdmin (как правило <c>swimhub-bg-errors</c>), последняя телеметрия роли за 7 дней, приём с
    /// последнего сброса дневного лимита. <c>summarize</c> без <c>by</c> отдаёт строку и на пустых данных
    /// (счётчики 0, перцентили null) — соединение по <c>k=1</c> всегда даёт ровно одну строку.
    /// </summary>
    public static string Totals(string roleName, TimeSpan range, int capResetHourUtc) => $$"""
        let role = '{{Role(roleName)}}';
        let span = {{Span(range)}};
        let slowMs = {{AppInsightsThresholds.SlowOperationMs.ToString(CultureInfo.InvariantCulture)}};
        let capResetHour = {{Math.Clamp(capResetHourUtc, 0, 23)}}h;
        let req = AppRequests | where TimeGenerated > ago(span) and AppRoleName == role
          | extend Src=tostring(Properties['{{SourceTag}}']), Cold=tostring(Properties['{{ColdTag}}']) == 'true';
        let ext = req | where {{ExternalWarm}};
        let ph = req | where role == '{{AppInsightsRoles.WebRoleName}}' and toint(ResultCode) between (200 .. 299) and Src !in ('warmup', 'uptime')
          | extend Path = coalesce(tostring(parse_url(Url).Path), '/')
          | where {{ProbeHitFilter}}
          | summarize ProbeHits=count(), ProbeHitPaths=strcat_array(make_set(substring(Path, 0, 80), 5), ' · ') | extend k=1;
        let ss = AppTraces | where TimeGenerated > ago(span) and AppRoleName == role and tostring(Properties['CategoryName']) == '{{ApiProtectionQueries.Category}}'
          | where tostring(Properties['EventName']) == 'scrape-suspect' | summarize ScrapeSuspects=count() | extend k=1;
        let r = req | summarize Requests=count(), Errors5xx=countif(toint(ResultCode) >= 500),
            Visitors=countif(Src == 'visitor' or isempty(Src)), Bots=countif(Src in ('bot', 'scanner')),
            Internal=countif(Src in ('warmup', 'uptime')), Cold=countif(Cold), Starts=dcount(AppRoleInstance) | extend k=1;
        let pc = ext | summarize P50Ms=percentile(DurationMs, 50), P95Ms=percentile(DurationMs, 95) | extend k=1;
        let so = ext | extend Op=replace_regex(Name, @'/\d+', '/{id}') | summarize p95=percentile(DurationMs, 95) by Op | summarize SlowOperations=countif(p95 > slowMs) | extend k=1;
        let d = AppDependencies | where TimeGenerated > ago(span) and AppRoleName == role and DependencyType == 'postgresql' | summarize DbCalls=count(), DbP95Ms=percentile(DurationMs, 95), DbFailed=countif(Success == false) | extend k=1;
        let e = AppExceptions | where TimeGenerated > ago(span) and AppRoleName == role | summarize Exceptions=count() | extend k=1;
        let bg = union AppExceptions, (AppTraces | where SeverityLevel >= 3) | where TimeGenerated > ago(span) and AppRoleName == role and isempty(OperationId) | summarize BackgroundFailures=count() | extend k=1;
        let adm = union AppExceptions, (AppTraces | where SeverityLevel >= 3) | where TimeGenerated > ago(span) and AppRoleName == '{{AppInsightsRoles.ProdAdminRoleName}}' | summarize AdminFailures=count() | extend k=1;
        let l = union AppRequests, AppDependencies, AppExceptions, AppTraces, AppMetrics | where TimeGenerated > ago(7d) and AppRoleName == role | summarize LastTelemetryAt=max(TimeGenerated) | extend k=1;
        let resetAt = iff(now() >= startofday(now()) + capResetHour, startofday(now()) + capResetHour, startofday(now()) + capResetHour - 1d);
        let u = Usage | where TimeGenerated >= resetAt and IsBillable == true | summarize IngestedTodayMb=sum(Quantity) | extend k=1;
        r | join kind=inner pc on k | join kind=inner so on k | join kind=inner d on k | join kind=inner e on k | join kind=inner bg on k
          | join kind=inner adm on k | join kind=inner l on k | join kind=inner u on k | join kind=inner ph on k | join kind=inner ss on k
        | project Requests, Errors5xx, P50Ms, P95Ms, SlowOperations, DbCalls, DbP95Ms, DbFailed, Exceptions, BackgroundFailures, AdminFailures, LastTelemetryAt, IngestedTodayMb, Visitors, Bots, Internal, Cold, Starts, ProbeHits, ProbeHitPaths, ScrapeSuspects
        """;

    /// <summary>
    /// Частые исключения: группа — тип + место броска (<c>ProblemId</c>), сообщение — последнее.
    /// Операция — имя запроса по <c>OperationId</c> (у самого исключения <c>OperationName</c> пуст); «» — фон.
    /// </summary>
    public static string Exceptions(string roleName, TimeSpan range) => $$"""
        let role = '{{Role(roleName)}}';
        let span = {{Span(range)}};
        let ops = AppRequests | where TimeGenerated > ago(span) and AppRoleName == role | summarize ReqName=take_any(Name) by OperationId;
        AppExceptions | where TimeGenerated > ago(span) and AppRoleName == role
        | join kind=leftouter ops on OperationId
        | extend Op = iff(isempty(OperationId), '', replace_regex(coalesce(ReqName, ''), @'/\d+', '/{id}'))
        | summarize arg_max(TimeGenerated, OuterMessage, Op), Count=count() by ExceptionType, ProblemId
        | order by Count desc, TimeGenerated desc | take {{TopExceptions}}
        | project ExceptionType, Message=substring(OuterMessage, 0, 300), Count, LastAt=TimeGenerated, Operation=Op
        """;

    /// <summary>
    /// Самые медленные операции по p95 (числа в пути — <c>{id}</c>) — внешний тёплый трафик, как p95 в итогах
    /// (<see cref="ExternalWarm"/>): без прогрева, мониторинга и первых 10 минут после старта.
    /// </summary>
    public static string SlowOperations(string roleName, TimeSpan range) => $$"""
        let role = '{{Role(roleName)}}';
        let span = {{Span(range)}};
        AppRequests | where TimeGenerated > ago(span) and AppRoleName == role
        | extend Src=tostring(Properties['{{SourceTag}}']), Cold=tostring(Properties['{{ColdTag}}']) == 'true'
        | where {{ExternalWarm}}
        | extend Op = replace_regex(Name, @'/\d+', '/{id}')
        | summarize Count=count(), P50Ms=percentile(DurationMs, 50), P95Ms=percentile(DurationMs, 95), Errors5xx=countif(toint(ResultCode) >= 500) by Op
        | order by P95Ms desc | take {{TopSlow}}
        | project Operation=Op, Count, P50Ms, P95Ms, Errors5xx
        """;

    /// <summary>
    /// Начало подписи строк, в которые сведены пробы сканеров (<see cref="ProbePathRegex"/>): дальше — цель
    /// (<see cref="ScannerProbes.Purposes"/>), число разных адресов и до трёх примеров.
    /// </summary>
    internal const string ProbePrefix = "сканеры: ";

    /// <summary>
    /// Цель пробы в KQL: <c>case()</c> по <see cref="ScannerProbes.Purposes"/> в их порядке (первая
    /// совпавшая), иначе <see cref="ScannerProbes.OtherPurpose"/>. Нужна колонка <c>Path</c>.
    /// </summary>
    internal static string PurposeCase() =>
        "case(" + string.Concat(ScannerProbes.Purposes.Select(p => $"Path matches regex @\"{p.Regex}\", '{p.Label}', "))
        + $"'{ScannerProbes.OtherPurpose}')";

    /// <summary>
    /// Тревога «проба сканера получила 2xx» (решение Влада 29.11.2026): путь сканера, но запрос НЕ попал в
    /// маршрут контроллера — у тех имя шаблоном без «/» (<c>GET api/me/hub-groups/{id:int}/admins</c>,
    /// <c>/admins</c> совпадает с <c>/admin</c>), это наш код с проверкой прав. Остаются отданные файлы и
    /// страницы — то, что могло утечь. <c>/healthz</c>, <c>/readyz</c> — наши проверки. Нужна колонка <c>Path</c>.
    /// </summary>
    internal const string ProbeHitFilter =
        "Path matches regex @\"" + ScannerProbes.PathRegex + "\" and not(Name matches regex @'^[A-Z]+ [^/]') and Path !in~ ('/healthz', '/readyz')";

    /// <summary>
    /// Подпись строки для несуществующих адресов, на которые за период пришли ровно один раз (одиночные
    /// догадки сканеров, опечатки). Адрес, куда пришли хотя бы дважды, остаётся своей строкой.
    /// </summary>
    internal const string OnceOperation = "прочие несуществующие адреса, по одному разу";

    /// <summary>Шаблон адресов сканеров — общий с сайтом: <see cref="ScannerProbes.PathRegex"/>.</summary>
    internal const string ProbePathRegex = ScannerProbes.PathRegex;

    /// <summary>
    /// Ответы с кодом 400+ по маршруту и коду; 5xx первыми. Запрос, не совпавший ни с одним маршрутом,
    /// сайт перерисовывает через <c>/error</c> (UseStatusCodePagesWithReExecute и UseExceptionHandler,
    /// Program.cs), и имя у него — <c>GET /error</c>; для таких берём ИСХОДНЫЙ путь из <c>Url</c>
    /// (решение Влада 29.11.2026: под «/error» битая ссылка тонула среди сканеров). Пробы сканеров
    /// сведены в строки по цели (<see cref="ProbePrefix"/> + <see cref="PurposeCase"/>, с примерами адресов) и
    /// идут ПОСЛЕ настоящих ошибок, сверх лимита строк — их не вытесняют; одиночные несуществующие адреса — в
    /// <see cref="OnceOperation"/>; у тех и других дописано число адресов. Страницы SPA (<c>/swimmers/{id}</c>)
    /// сервер отдаёт всегда, поэтому сюда попадают только адреса вне сайта и старые ссылки.
    /// <c>Pages</c> — до трёх страниц сайта, с которых шли эти запросы API (<see cref="PageTag"/>, с 29.11.2026).
    /// </summary>
    public static string Errors(string roleName, TimeSpan range) => $$"""
        let role = '{{Role(roleName)}}';
        let span = {{Span(range)}};
        AppRequests | where TimeGenerated > ago(span) and AppRoleName == role and toint(ResultCode) >= 400
        | extend Code = toint(ResultCode), Path = coalesce(tostring(parse_url(Url).Path), '/'), ReExec = Name endswith ' /error',
            Src = tostring(Properties['{{SourceTag}}']), Page = tostring(Properties['{{PageTag}}'])
        | extend Probe = Src == 'scanner' or (ReExec and Path matches regex @"{{ProbePathRegex}}")
        | extend Op = case(Probe, strcat('{{ProbePrefix}}', {{PurposeCase()}}),
            ReExec, strcat(tostring(split(Name, ' ')[0]), ' ', replace_regex(Path, @'/\d+', '/{id}')),
            replace_regex(Name, @'/\d+', '/{id}'))
        | summarize Count=count(), LastAt=max(TimeGenerated), Paths=dcount(Path), TopPages=make_set_if(Page, isnotempty(Page), 3),
            Samples=make_set_if(substring(Path, 0, 60), Probe, 3) by Op, Code, ReExec, Probe
        | extend Op = iff(ReExec and not(Probe) and Count == 1, '{{OnceOperation}}', Op)
        | summarize Count=sum(Count), LastAt=max(LastAt), Paths=sum(Paths), TopPages=take_anyif(TopPages, array_length(TopPages) > 0),
            Samples=take_anyif(Samples, array_length(Samples) > 0) by Op, Code, Probe
        | extend ServerError = Code >= 500
        | order by ServerError desc, Probe asc, Count desc | extend Rank = row_number() | where Probe or Rank <= {{TopErrors}}
        | project Operation=case(
                Probe, strcat(Op, ' · адресов: ', Paths, iff(array_length(Samples) > 0, strcat(' · напр. ', strcat_array(Samples, ', ')), '')),
                Op == '{{OnceOperation}}', strcat(Op, ' · адресов: ', Paths),
                Op), Code, Count, LastAt, ServerError,
            Pages=iff(isnull(TopPages), '', strcat_array(TopPages, ' · '))
        """;

    /// <summary>
    /// Сбои вне запроса (фоновые службы): исключения и логи Error+ с пустым <c>OperationId</c>.
    /// Группа — вид + тип исключения / категория лога, сообщение — последнее.
    /// </summary>
    public static string Background(string roleName, TimeSpan range) => $$"""
        let role = '{{Role(roleName)}}';
        let span = {{Span(range)}};
        union
          (AppExceptions | project TimeGenerated, AppRoleName, OperationId, Kind='exception', Source=ExceptionType, Message=OuterMessage),
          (AppTraces | where SeverityLevel >= 3 | project TimeGenerated, AppRoleName, OperationId, Kind='log', Source=tostring(Properties.CategoryName), Message)
        | where TimeGenerated > ago(span) and AppRoleName == role and isempty(OperationId)
        | summarize arg_max(TimeGenerated, Message), Count=count() by Kind, Source
        | order by TimeGenerated desc | take {{TopBackground}}
        | project Kind, Source, Message=substring(Message, 0, 300), Count, LastAt=TimeGenerated
        """;

    /// <summary>
    /// Откуда пришли (решение Влада 29.11.2026): заходы с внешних сайтов по метке <see cref="ReferrerTag"/>,
    /// частые сверху. Без наших проверок (прогрев, мониторинг). Заход — запрос с меткой: она стоит только на
    /// первом запросе с чужого сайта (на самой странице), запросы API страницы метки не получают.
    /// <c>Pages</c> — сколько разных адресов открыли, <c>TopPage</c> — самый частый (числа в пути как есть:
    /// видно, какой пловец или клуб).
    /// </summary>
    public static string Referrers(string roleName, TimeSpan range) => $$"""
        let role = '{{Role(roleName)}}';
        let span = {{Span(range)}};
        let byPage = AppRequests | where TimeGenerated > ago(span) and AppRoleName == role
          | extend Src=tostring(Properties['{{SourceTag}}']), Ref=tostring(Properties['{{ReferrerTag}}'])
          | where isnotempty(Ref) and Src !in ('warmup', 'uptime')
          | summarize N=count(), LastAt=max(TimeGenerated) by Ref, Name;
        byPage | summarize Visits=sum(N), LastAt=max(LastAt), Pages=count() by Ref
        | join kind=inner (byPage | summarize arg_max(N, Name) by Ref | project Ref, TopPage=Name) on Ref
        | order by Visits desc, LastAt desc | take {{TopReferrers}}
        | project Referrer=Ref, Visits, Pages, LastAt, TopPage
        """;

    /// <summary>Только известные имена ролей — подстановка в KQL из белого списка.</summary>
    internal static string Role(string roleName) => roleName switch
    {
        AppInsightsRoles.WebRoleName or AppInsightsRoles.ProdAdminRoleName => roleName,
        _ => throw new ArgumentOutOfRangeException(nameof(roleName), roleName, "Неизвестная роль телеметрии"),
    };

    /// <summary>Длительность литералом KQL в минутах (<c>1440m</c>).</summary>
    internal static string Span(TimeSpan range) =>
        range > TimeSpan.Zero && range <= TimeSpan.FromDays(31)
            ? $"{(long)Math.Ceiling(range.TotalMinutes)}m"
            : throw new ArgumentOutOfRangeException(nameof(range), range, "Период — от минуты до 31 дня");
}
