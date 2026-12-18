using Swimm.Application.Dtos;
using Swimm.Infrastructure.Services.AppInsights;
using Xunit;

namespace Swimm.Tests;

/// <summary>KQL страницы /Admin/ApiProtection (З2б): роль, категория, период, шаг графика, длина таблиц.</summary>
public class ApiProtectionQueriesTests
{
    [Fact]
    public void Every_query_reads_site_role_category_and_period()
    {
        var all = ApiProtectionQueries.All(TimeSpan.FromHours(24));

        Assert.Equal(["totals", "limits", "clients", "timeline", "suspects", "degrades"], all.Select(q => q.Name));
        foreach (var q in all)
        {
            Assert.StartsWith("AppTraces | where TimeGenerated > ago(1440m)", q.Kql);
            Assert.Contains($"AppRoleName == '{AppInsightsRoles.WebRoleName}'", q.Kql);
            Assert.Contains("tostring(Properties['CategoryName']) == 'Swimm.ReadApiWatch'", q.Kql);
            Assert.Contains("extend Ev=tostring(Properties['EventName'])", q.Kql);
        }
    }

    [Theory]
    [InlineData(1, "ago(60m)")]
    [InlineData(24, "ago(1440m)")]
    [InlineData(168, "ago(10080m)")]
    public void Period_is_substituted_as_minutes(int hours, string expected) =>
        Assert.All(ApiProtectionQueries.All(TimeSpan.FromHours(hours)), q => Assert.Contains(expected, q.Kql));

    [Theory]
    [InlineData(1, "5m", "5 минут")]
    [InlineData(24, "1h", "1 час")]
    [InlineData(168, "6h", "6 часов")]
    public void Chart_step_follows_the_period(int hours, string bin, string label)
    {
        var range = TimeSpan.FromHours(hours);
        Assert.Equal(bin, ApiProtectionQueries.Bin(range));
        Assert.Equal(label, ApiProtectionQueries.BucketLabel(range));
        Assert.Contains($"by Bucket=bin(TimeGenerated, {bin})", ApiProtectionQueries.Timeline(range));
    }

    [Fact]
    public void Tables_are_capped()
    {
        var day = TimeSpan.FromHours(24);
        // Отбор — 30 самых активных, порядок показа — по «последний раз», свежие сверху.
        Assert.EndsWith("top 30 by Requests desc | order by LastSeen desc, Requests desc", ApiProtectionQueries.Clients(day));
        Assert.Contains("top 50 by TimeGenerated desc", ApiProtectionQueries.Suspects(day));
        Assert.Contains("top 50 by TimeGenerated desc", ApiProtectionQueries.Degrades(day));
    }

    [Fact]
    public void Degrades_read_stage_records_and_totals_count_slowed_and_blocked_clients()
    {
        var day = TimeSpan.FromHours(24);
        var degrades = ApiProtectionQueries.Degrades(day);
        Assert.Contains("where Ev == 'read-api-degrade'", degrades);
        Assert.Contains("Stage=tolong(Properties['Stage'])", degrades);
        Assert.Contains("Ip=tostring(Properties['Ip'])", degrades);
        Assert.Contains("join kind=leftouter (AppRequests", degrades);

        var totals = ApiProtectionQueries.Totals(day);
        Assert.Contains("IsDeg = Ev == 'read-api-degrade'", totals);
        Assert.Contains("Slowed=dcountif(DegKey, IsDeg and DegStage < 3)", totals);
        Assert.Contains("Blocked=dcountif(DegKey, IsDeg and DegStage == 3)", totals);
        Assert.Contains("Stripped=sumif(tolong(Properties['Stripped']), IsSum)", totals);
        Assert.Contains("Stripped=sum(tolong(T.st))", ApiProtectionQueries.Clients(day));
    }

    /// <summary>Первый/последний раз — время запросов клиента из десятки; у старых сводок — время записи.</summary>
    [Fact]
    public void Clients_times_come_from_top_with_summary_fallback()
    {
        var kql = ApiProtectionQueries.Clients(TimeSpan.FromHours(24));
        Assert.Contains("FirstSeen=min(coalesce(todatetime(T.t0), TimeGenerated))", kql);
        Assert.Contains("LastSeen=max(coalesce(todatetime(T.t1), TimeGenerated))", kql);
    }

    /// <summary>Id вошедшего — из десятки (<c>u</c>); <c>max</c> берёт непустое, у старых сводок и не вошедших пусто.</summary>
    [Fact]
    public void Clients_carry_signed_in_user_id()
    {
        Assert.Contains("UserId=max(tostring(T.u))", ApiProtectionQueries.Clients(TimeSpan.FromHours(24)));
    }

    [Fact]
    public void Each_query_filters_its_event()
    {
        var day = TimeSpan.FromHours(24);
        Assert.Contains("Ev == 'scrape-suspect'", ApiProtectionQueries.Suspects(day));
        Assert.Contains("Suspects=countif(Ev == 'scrape-suspect')", ApiProtectionQueries.Totals(day));
        foreach (var kql in new[] { ApiProtectionQueries.Limits(day), ApiProtectionQueries.Clients(day), ApiProtectionQueries.Timeline(day) })
            Assert.Contains("where Ev == 'read-api-summary'", kql);
    }
}
