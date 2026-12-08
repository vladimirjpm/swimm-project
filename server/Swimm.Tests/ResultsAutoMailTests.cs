using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;
using Swimm.Infrastructure.Services;
using Xunit;

namespace Swimm.Tests;

/// <summary>
/// Письма results-auto (П6): когда слать сводку, что в ней, кому, и что «не ушло» не считается
/// отправленным (иначе журнал задачи запишет успех и сводка за сутки потеряется).
/// </summary>
public class ResultsAutoMailTests
{
    // 20.11.2026 18:00 UTC = 20:00 по Израилю.
    private static readonly DateTime Now = new(2026, 11, 20, 18, 0, 0, DateTimeKind.Utc);
    private const string Site = "https://swimhub.co.il";

    // ── правила ────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(5, false)]  // 07:00 по Израилю — рано
    [InlineData(6, true)]   // 08:00 — пора
    [InlineData(20, true)]  // 22:00 — пора (журнал не даст второй раз за сутки)
    public void Send_window_from_8_local(int utcHour, bool expected) =>
        Assert.Equal(expected, ResultsAutoMailRules.InSendWindow(new DateTime(2026, 11, 20, utcHour, 0, 0, DateTimeKind.Utc)));

    [Fact]
    public void Since_is_last_success_but_not_older_than_two_days()
    {
        Assert.Equal(Now.AddHours(-20), ResultsAutoMailRules.Since(Now.AddHours(-20), Now));
        Assert.Equal(Now.AddDays(-1), ResultsAutoMailRules.Since(Now.AddDays(-3), Now));
        Assert.Equal(Now.AddDays(-1), ResultsAutoMailRules.Since(null, Now));
    }

    [Fact]
    public void Recipients_parsed_split_deduped_without_garbage()
    {
        Assert.Equal(["a@x.il", "b@y.com"], ResultsAutoMailRules.ParseRecipients(" a@x.il; b@y.com,A@X.IL\nnot-an-email "));
        Assert.Empty(ResultsAutoMailRules.ParseRecipients(""));
        Assert.Empty(ResultsAutoMailRules.ParseRecipients(null));
    }

    // ── тексты ─────────────────────────────────────────────────────────────────

    private static ResultsAutoRowOutcome Outcome(string verdict, string name = "ליגה מס 3", ResultsAutoImportSummary? import = null) =>
        new(1, 17001, name, new DateTime(2026, 11, 20), "בריכת אפק", verdict, ["сверка с файлом: не сошлось заплывов — 1"],
            "25m", "venue", "ok", 2, 1, 1, 0, 10, import);

    [Fact]
    public void Alert_subjects_say_what_happened()
    {
        Assert.Contains("не сошлось", ResultsAutoMail.Alert(Outcome(ResultsAutoVerdicts.ImportMismatch), Site).Subject);
        Assert.Contains("не удался", ResultsAutoMail.Alert(Outcome(ResultsAutoVerdicts.ImportFailed), Site).Subject);
    }

    [Fact]
    public void Alert_escapes_names_and_links_competition()
    {
        var import = new ResultsAutoImportSummary(1923, 40, "Сверка: РАСХОЖДЕНИЕ", "Проверки данных: чисто.", 0, 0, []);
        var (_, html) = ResultsAutoMail.Alert(Outcome(ResultsAutoVerdicts.ImportMismatch, "<script>x</script>", import), Site);

        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("https://swimhub.co.il/competitions/1923", html);
        Assert.Contains("compID=17001", html);
    }

    [Fact]
    public void Digest_null_when_nothing_to_say() =>
        Assert.Null(ResultsAutoMail.Digest([], [], Now.AddDays(-1), Now, Site));

    [Fact]
    public void Digest_counts_sections_in_subject()
    {
        var auto = new List<ResultsAutoMailRow>
        {
            new(1, 17001, "A", Now.Date, ResultsAutoVerdicts.Imported, null, Now, 10, "25m"),
            new(2, 17002, "B", Now.Date, ResultsAutoVerdicts.ImportMismatch, "сверка", Now, 11, "50m"),
            new(3, 17003, "C", Now.Date, ResultsAutoVerdicts.ImportFailed, "упал", Now, null, "25m"),
        };
        var waiting = new List<ResultsAutoWaitingRow> { new(4, 17004, "D", Now.Date, Now.Date, "рекорд", Now) };

        var (subject, html) = ResultsAutoMail.Digest(auto, waiting, Now.AddDays(-1), Now, Site)!.Value;

        Assert.Equal("SwimHub: результаты стартов — затянуто само 2, проблем 2, ждут тебя 1", subject);
        Assert.Contains("/competitions/10", html);
        Assert.Contains("рекорд", html);
    }

    // ── отправка ───────────────────────────────────────────────────────────────

    private sealed class FakeEmail(bool fail = false) : IEmailSender
    {
        public List<(string To, string Subject, string Html)> Sent { get; } = [];
        public Task SendAsync(string toEmail, string subject, string htmlBody, CancellationToken ct = default)
        {
            if (fail) throw new InvalidOperationException("SMTP down");
            Sent.Add((toEmail, subject, htmlBody));
            return Task.CompletedTask;
        }
    }

    private sealed class Settings(string? to) : ISettingsService
    {
        public IReadOnlyList<AdminSetting> GetAll() => [];
        public AdminSetting? Get(string key) =>
            key == ResultsAutoMailRules.RecipientsKey && to is not null ? new AdminSetting(key, to, "string", "admin", "") : null;
        public T GetValue<T>(string key, T fallback) => fallback;
        public bool Update(string key, string newValue) => true;
    }

    private sealed class Waiting(params ResultsAutoWaitingRow[] rows) : IResultsAutoWaitingQuery
    {
        public Task<IReadOnlyList<ResultsAutoWaitingRow>> ListAsync(DateTime now, CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<ResultsAutoWaitingRow>>(rows);
    }

    private static SwimmDbContext Db()
    {
        var db = new SwimmDbContext(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase("results-auto-mail-" + Guid.NewGuid()).Options);
        var admin = new AppRole { Id = 1, Name = "Admin" };
        var user = new AppRole { Id = 2, Name = "User" };
        db.AppRoles.AddRange(admin, user);
        db.AppUsers.AddRange(
            new AppUser { Id = 1, Email = "admin@example.com", DisplayName = "A" },
            new AppUser { Id = 2, Email = "old-admin@example.com", DisplayName = "B", IsActive = false },
            new AppUser { Id = 3, Email = "user@example.com", DisplayName = "C" });
        db.AppUserRoles.AddRange(
            new AppUserRole { UserId = 1, RoleId = 1 },
            new AppUserRole { UserId = 2, RoleId = 1 },
            new AppUserRole { UserId = 3, RoleId = 2 });
        db.SaveChanges();
        return db;
    }

    private static DiscoveredCompetition Discovered(int id, string verdict, DateTime checkedAt) => new()
    {
        Id = id, OrgCompId = 17000 + id, Name = $"Meet {id}", DateStart = Now.Date, DateEnd = Now.Date,
        LogligId = 16000 + id, Status = DiscoveredCompetitionStatus.New,
        AutoPullVerdict = verdict, AutoPullCheckedAt = checkedAt, AutoPullPoolType = "25m",
    };

    private static ResultsAutoMailer Mailer(SwimmDbContext db, IEmailSender email, string? to = null, IResultsAutoWaitingQuery? waiting = null) =>
        new(db, email, new Settings(to), waiting ?? new Waiting(), new ConfigurationBuilder().Build(),
            NullLogger<ResultsAutoMailer>.Instance);

    [Fact]
    public async Task Nothing_to_report_sends_nothing_and_is_not_a_failure()
    {
        await using var db = Db();
        var email = new FakeEmail();

        var report = await Mailer(db, email).SendDigestAsync(Now.AddDays(-1), Now);

        Assert.False(report.Sent);
        Assert.False(report.Failed);
        Assert.NotNull(report.Skipped);
        Assert.Empty(email.Sent);
    }

    [Fact]
    public async Task Digest_goes_to_active_admins_with_competition_link()
    {
        await using var db = Db();
        db.DiscoveredCompetitions.Add(Discovered(1, ResultsAutoVerdicts.Imported, Now.AddHours(-3)));
        db.DiscoveredCompetitions.Add(Discovered(2, ResultsAutoVerdicts.Imported, Now.AddDays(-3))); // прошлая сводка
        db.Competitions.Add(new Competition { Id = 1923, Name = "Meet 1", Date = "20/11/2026", OrgCompId = 17001 });
        await db.SaveChangesAsync();
        var email = new FakeEmail();

        var report = await Mailer(db, email).SendDigestAsync(Now.AddDays(-1), Now);

        Assert.True(report.Sent);
        Assert.Equal(1, report.Imported);
        var mail = Assert.Single(email.Sent);
        Assert.Equal("admin@example.com", mail.To); // неактивный админ и не-админ — мимо
        Assert.Contains("/competitions/1923", mail.Html);
        Assert.DoesNotContain("Meet 2", mail.Html);
    }

    [Fact]
    public async Task Setting_overrides_admin_recipients()
    {
        await using var db = Db();
        db.DiscoveredCompetitions.Add(Discovered(1, ResultsAutoVerdicts.Imported, Now.AddHours(-3)));
        await db.SaveChangesAsync();
        var email = new FakeEmail();

        await Mailer(db, email, to: "vlad@example.com, coach@example.com").SendDigestAsync(Now.AddDays(-1), Now);

        Assert.Equal(["coach@example.com", "vlad@example.com"], email.Sent.Select(s => s.To).Order());
    }

    [Fact]
    public async Task Failed_import_listed_once_not_again_in_waiting()
    {
        await using var db = Db();
        db.DiscoveredCompetitions.Add(Discovered(1, ResultsAutoVerdicts.ImportFailed, Now.AddHours(-3)));
        await db.SaveChangesAsync();
        var email = new FakeEmail();
        var waiting = new Waiting(new ResultsAutoWaitingRow(1, 17001, "Meet 1", Now.Date, Now.Date, "упал", Now.AddHours(-3),
            ResultsAutoVerdicts.ImportFailed));

        var report = await Mailer(db, email, waiting: waiting).SendDigestAsync(Now.AddDays(-1), Now);

        Assert.Equal(0, report.Waiting);
        Assert.Equal(1, report.Problems);
        Assert.Equal(0, report.Imported);
        Assert.DoesNotContain("ждут тебя", email.Sent.Single().Subject);
    }

    [Fact]
    public async Task Send_failure_is_reported_so_the_job_retries()
    {
        await using var db = Db();
        db.DiscoveredCompetitions.Add(Discovered(1, ResultsAutoVerdicts.Imported, Now.AddHours(-3)));
        await db.SaveChangesAsync();

        var report = await Mailer(db, new FakeEmail(fail: true)).SendDigestAsync(Now.AddDays(-1), Now);

        Assert.False(report.Sent);
        Assert.True(report.Failed);
        Assert.Contains("не отправлена", JobRunSummaries.ResultsAutoMail(report));
    }

    [Fact]
    public async Task Alert_without_recipients_returns_false()
    {
        await using var db = new SwimmDbContext(new DbContextOptionsBuilder<SwimmDbContext>()
            .UseInMemoryDatabase("results-auto-mail-empty-" + Guid.NewGuid()).Options);

        Assert.False(await Mailer(db, new FakeEmail()).SendImportAlertAsync(Outcome(ResultsAutoVerdicts.ImportFailed)));
    }
}
