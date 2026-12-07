using Microsoft.AspNetCore.Mvc;
using Moq;
using Swimm.API.Controllers;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Infrastructure.Services.AppInsights;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// KQL страницы (<see cref="AppInsightsQueries"/>) и разбор параметров адреса — ввод пользователя в
/// запрос не попадает: роль и период только из белых списков. Сам KQL сверен на живых данных
/// 17.11.2026 (план Б1); здесь — что каждый запрос ограничен ролью, периодом и правилами данных.
/// </summary>
public class AppInsightsQueriesTests
{
    [Fact]
    public void Overview_queries_are_scoped_to_role_and_range()
    {
        var queries = AppInsightsQueries.Overview(AppInsightsRoles.WebRoleName, TimeSpan.FromHours(1), 10);

        Assert.Equal(
            [AppInsightsQueries.TotalsName, AppInsightsQueries.ExceptionsName, AppInsightsQueries.SlowName,
             AppInsightsQueries.ErrorsName, AppInsightsQueries.BackgroundName, AppInsightsQueries.ReferrersName],
            queries.Select(q => q.Name));
        Assert.All(queries, q =>
        {
            Assert.Contains("let role = 'swimhub-web';", q.Kql);
            Assert.Contains("let span = 60m;", q.Kql);
            Assert.Contains("AppRoleName == role", q.Kql);
        });
    }

    [Fact]
    public void Server_errors_are_counted_by_result_code_not_success_flag()
    {
        // Success=false стоит и у 404 (живая проверка А2) — ошибки сервера только по коду 5xx.
        var kql = AppInsightsQueries.Totals(AppInsightsRoles.WebRoleName, TimeSpan.FromHours(24), 10);
        Assert.Contains("countif(toint(ResultCode) >= 500)", kql);
        Assert.DoesNotContain("Errors5xx=countif(Success", kql);
        Assert.Contains("DbFailed=countif(Success == false)", kql);   // у Postgres Success — честный
    }

    [Fact]
    public void Background_means_empty_operation_id_and_admin_failures_match_alert_rule()
    {
        var totals = AppInsightsQueries.Totals(AppInsightsRoles.WebRoleName, TimeSpan.FromHours(24), 10);
        Assert.Contains("isempty(OperationId)", totals);
        Assert.Contains("AppRoleName == 'swimhub-prodadmin' | summarize AdminFailures", totals);
        Assert.Contains("SeverityLevel >= 3", totals);
        Assert.Contains("isempty(OperationId)", AppInsightsQueries.Background(AppInsightsRoles.WebRoleName, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Ingestion_counts_billable_usage_since_cap_reset()
    {
        var kql = AppInsightsQueries.Totals(AppInsightsRoles.WebRoleName, TimeSpan.FromHours(24), 10);
        Assert.Contains("let capResetHour = 10h;", kql);
        Assert.Contains("Usage | where TimeGenerated >= resetAt and IsBillable == true", kql);
    }

    [Fact]
    public void Spa_paths_are_grouped_with_id_placeholder()
    {
        Assert.Contains(@"replace_regex(Name, @'/\d+', '/{id}')", AppInsightsQueries.SlowOperations(AppInsightsRoles.WebRoleName, TimeSpan.FromHours(1)));
        Assert.Contains(@"replace_regex(Name, @'/\d+', '/{id}')", AppInsightsQueries.Errors(AppInsightsRoles.WebRoleName, TimeSpan.FromHours(1)));
    }

    [Fact]
    public void Errors_show_original_path_instead_of_error_page()
    {
        var kql = AppInsightsQueries.Errors(AppInsightsRoles.WebRoleName, TimeSpan.FromDays(7));
        Assert.Contains("ReExec = Name endswith ' /error'", kql);
        Assert.Contains("coalesce(tostring(parse_url(Url).Path), '/')", kql);
        Assert.Contains($"Path matches regex @\"{AppInsightsQueries.ProbePathRegex}\"", kql);
        Assert.Contains($"strcat('{AppInsightsQueries.ProbePrefix}', {AppInsightsQueries.PurposeCase()})", kql);
        // Пробы — после настоящих ошибок и сверх лимита строк: не вытесняют их.
        Assert.Contains("order by ServerError desc, Probe asc, Count desc", kql);
        Assert.Contains($"where Probe or Rank <= {AppInsightsQueries.TopErrors}", kql);
        Assert.Contains("' · напр. '", kql);
        Assert.Contains($"'{AppInsightsQueries.OnceOperation}'", kql);
        Assert.Contains("Count == 1", kql);
        Assert.Contains("Probe = Src == 'scanner' or (ReExec and", kql);
        Assert.Contains("Page = tostring(Properties['swimm.page'])", kql);
        Assert.Contains("Pages=iff(isnull(TopPages), '', strcat_array(TopPages, ' · '))", kql);
    }

    [Fact]
    public void Scanners_count_as_robots_and_stay_out_of_percentiles()
    {
        var kql = AppInsightsQueries.Totals(AppInsightsRoles.WebRoleName, TimeSpan.FromHours(24), 10);
        Assert.Contains("Bots=countif(Src in ('bot', 'scanner'))", kql);
        Assert.Contains("Src !in ('warmup', 'uptime', 'scanner')", kql);
    }

    [Fact]
    public void Probe_hit_alarm_is_2xx_outside_controller_routes_on_site_only()
    {
        var kql = AppInsightsQueries.Totals(AppInsightsRoles.WebRoleName, TimeSpan.FromHours(24), 10);
        Assert.Contains($"where role == '{AppInsightsRoles.WebRoleName}' and toint(ResultCode) between (200 .. 299)", kql);
        Assert.Contains(AppInsightsQueries.ProbeHitFilter, kql);
        Assert.Contains("join kind=inner ph on k", kql);
        Assert.Contains("ProbeHits, ProbeHitPaths", kql);
    }

    // Подозрительные клиенты читающего API (З2б): запись scrape-suspect категории Swimm.ReadApiWatch у роли, один join к итогам.
    [Fact]
    public void Totals_count_scrape_suspects_of_the_watch_category()
    {
        var kql = AppInsightsQueries.Totals(AppInsightsRoles.WebRoleName, TimeSpan.FromHours(24), 10);
        Assert.Contains("tostring(Properties['CategoryName']) == 'Swimm.ReadApiWatch'", kql);
        Assert.Contains("== 'scrape-suspect' | summarize ScrapeSuspects=count()", kql);
        Assert.Contains("join kind=inner ss on k", kql);
        Assert.Contains("ProbeHits, ProbeHitPaths, ScrapeSuspects", kql);
    }

    // Имя запроса, попавшего в маршрут контроллера, — шаблон без «/» (живые данные 29.11.2026): его тревога не трогает.
    [Theory]
    [InlineData("GET api/me/hub-groups/{id:int}/admins", true)]
    [InlineData("GET auth/login/google", true)]
    [InlineData("GET /.env", false)]
    [InlineData("GET /static../etc/passwd", false)]
    [InlineData("GET /swimmers/8318", false)]
    public void Route_matched_names_are_told_apart(string name, bool routeMatched) =>
        Assert.Equal(routeMatched, System.Text.RegularExpressions.Regex.IsMatch(name, "^[A-Z]+ [^/]"));

    [Fact]
    public void Purpose_case_follows_purposes_order_and_ends_with_other()
    {
        var kql = AppInsightsQueries.PurposeCase();
        Assert.StartsWith($"case(Path matches regex @\"{ScannerProbes.Purposes[0].Regex}\", '{ScannerProbes.Purposes[0].Label}', ", kql);
        Assert.EndsWith($"'{ScannerProbes.OtherPurpose}')", kql);
        // Подставляются в KQL как '…' и @"…" — кавычек внутри быть не должно.
        Assert.All(ScannerProbes.Purposes, p =>
        {
            Assert.DoesNotContain("'", p.Label);
            Assert.DoesNotContain("\"", p.Regex);
        });
    }

    [Theory]
    [InlineData("/static../.git/config", "выход из папки сайта")]
    [InlineData("/media../etc/passwd", "выход из папки сайта")]
    [InlineData("/.git/config", "ищут ключи, пароли и исходники")]
    [InlineData("/api/.env.production", "ищут ключи, пароли и исходники")]
    [InlineData("/.aws/credentials", "ищут ключи, пароли и исходники")]
    [InlineData("/id_rsa", "ищут ключи, пароли и исходники")]
    [InlineData("/Jenkinsfile", "ищут ключи, пароли и исходники")]
    [InlineData("/wp-login.php", "чужие движки: WordPress, PHP")]
    [InlineData("/phpmyadmin/", "чужие движки: WordPress, PHP")]
    [InlineData("/actuator/loggers", "служебные панели и API")]
    [InlineData("/api/graphql", "служебные панели и API")]
    [InlineData("/Admin/Competitions", "служебные панели и API")]
    [InlineData("/_status", "служебные панели и API")]
    [InlineData("/phpinfo", "чужие движки: WordPress, PHP")]
    [InlineData("/Capfile", "ищут ключи, пароли и исходники")]
    [InlineData("/.cache/huggingface/token", "ищут ключи, пароли и исходники")]
    [InlineData("/v2/_catalog", "служебные панели и API")]
    [InlineData("/umbraco/mini-profiler-resources/results", "чужие движки: WordPress, PHP")]
    public void Probe_purpose_by_path(string path, string purpose) =>
        Assert.Equal(purpose, ScannerProbes.PurposeOf(path));

    // Шаблон сканера — синтаксис общий у RE2 (KQL) и .NET: здесь его проверяет .NET на образцах из прода 29.11.
    [Theory]
    [InlineData("/.git/config")]
    [InlineData("/static../.git/config")]
    [InlineData("/media../etc/passwd")]
    [InlineData("/.env")]
    [InlineData("/api/graphql")]
    [InlineData("/graphiql")]
    [InlineData("/actuator/loggers")]
    [InlineData("/debug/pprof")]
    [InlineData("/_debugbar")]
    [InlineData("/api/v1/config/")]
    [InlineData("/api/env")]
    [InlineData("/wp-login.php")]
    [InlineData("/Jenkinsfile")]
    [InlineData("/Makefile")]
    [InlineData("/id_rsa")]
    [InlineData("/.vagrant/machines/default/virtualbox/private_key")]
    [InlineData("/oauth/token")]
    [InlineData("/Admin/Competitions")]
    [InlineData("/_status")]
    [InlineData("/_info")]
    [InlineData("/phpinfo")]
    [InlineData("/Capfile")]
    [InlineData("/direnv")]
    [InlineData("/.config/huggingface/token")]
    [InlineData("/storage/sessions/")]
    [InlineData("/v2/_catalog")]
    [InlineData("/_version")]
    [InlineData("/umbraco/mini-profiler-resources/results")]
    public void Probe_regex_catches_scanner_paths(string path) =>
        Assert.Matches(AppInsightsQueries.ProbePathRegex, path);

    [Theory]
    [InlineData("/")]
    [InlineData("/swimmers/59404")]
    [InlineData("/clubs/490")]
    [InlineData("/competitions/1875")]
    [InlineData("/setup-profile")]
    [InlineData("/season-best")]
    [InlineData("/my-favorites")]
    [InlineData("/results_main.html")]
    [InlineData("/.well-known/traffic-advice")]
    [InlineData("/api/start-list/1495")]
    [InlineData("/version")]
    [InlineData("/api/client-config")]
    [InlineData("/api/db-status")]
    [InlineData("/sitemap.xml")]
    public void Probe_regex_leaves_site_paths(string path) =>
        Assert.DoesNotMatch(AppInsightsQueries.ProbePathRegex, path);

    [Fact]
    public void Referrers_count_external_visits_without_our_checks()
    {
        var kql = AppInsightsQueries.Referrers(AppInsightsRoles.WebRoleName, TimeSpan.FromDays(7));
        Assert.Contains("Properties['swimm.referrer']", kql);
        Assert.Contains("isnotempty(Ref) and Src !in ('warmup', 'uptime')", kql);
        Assert.Contains($"take {AppInsightsQueries.TopReferrers}", kql);
        Assert.Contains("project Referrer=Ref, Visits, Pages, LastAt, TopPage", kql);
    }

    [Fact]
    public void Summary_is_one_query_for_site_24h()
    {
        var q = Assert.Single(AppInsightsQueries.Summary(10));
        Assert.Contains("let role = 'swimhub-web';", q.Kql);
        Assert.Contains("let span = 1440m;", q.Kql);
    }

    [Theory]
    [InlineData("swimhub-dev")]
    [InlineData("swimhub-web'; Usage | take 1; let x='")]
    [InlineData("")]
    public void Unknown_role_never_reaches_kql(string role) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AppInsightsQueries.Totals(role, TimeSpan.FromHours(1), 10));

    [Fact]
    public void Range_must_be_sane() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => AppInsightsQueries.Span(TimeSpan.FromDays(400)));

    // ── Параметры адреса ────────────────────────────────────────────────────

    [Theory]
    [InlineData(null, "24h")]
    [InlineData("", "24h")]
    [InlineData("1h", "1h")]
    [InlineData("24H", "24h")]
    [InlineData("7d", "7d")]
    [InlineData("30d", null)]
    [InlineData("1h;drop", null)]
    public void Range_keys(string? key, string? normalized) => Assert.Equal(normalized, AppInsightsRanges.Normalize(key));

    [Theory]
    [InlineData(null, "web", "swimhub-web")]
    [InlineData("web", "web", "swimhub-web")]
    [InlineData("ProdAdmin", "prodadmin", "swimhub-prodadmin")]
    [InlineData("dev", null, null)]
    public void Role_keys(string? key, string? normalized, string? roleName)
    {
        Assert.Equal(normalized, AppInsightsRoles.Normalize(key));
        Assert.Equal(roleName, AppInsightsRoles.RoleName(key));
    }

    [Fact]
    public async Task Controller_rejects_unknown_range_and_role_without_calling_reader()
    {
        var reader = new Mock<IAppInsightsReader>(MockBehavior.Strict);
        var controller = new AppInsightsAdminController(reader.Object, Mock.Of<ILogligPaceStatsReader>(), Mock.Of<IVisitorStatsReader>());

        Assert.IsType<BadRequestObjectResult>(await controller.Overview("30d", "web", false, default));
        Assert.IsType<BadRequestObjectResult>(await controller.Overview("1h", "dev", false, default));
    }

    [Fact]
    public async Task Controller_passes_normalized_range_and_role()
    {
        var reader = new Mock<IAppInsightsReader>();
        reader.Setup(r => r.GetOverviewAsync(TimeSpan.FromDays(7), "prodadmin", true, It.IsAny<CancellationToken>()))
            .ReturnsAsync((AppInsightsOverview)null!);
        var controller = new AppInsightsAdminController(reader.Object, Mock.Of<ILogligPaceStatsReader>(), Mock.Of<IVisitorStatsReader>());

        Assert.IsType<OkObjectResult>(await controller.Overview("7d", "PRODADMIN", true, default));
        reader.VerifyAll();
    }
}
