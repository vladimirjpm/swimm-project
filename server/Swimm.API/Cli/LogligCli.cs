using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using System.Globalization;

namespace Swimm.API.Cli;

/// <summary>Консольные команды — пособытийный источник loglig: привязка пловцов, промежуточные, эстафеты, очки. Перенесены из <c>Program.cs</c> как есть; вызов — <see cref="CliCommands"/>.</summary>
internal static class LogligCli
{
    // Штамповка loglig-id пловцам по протоколам:
    //   dotnet run -- --stamp-loglig-ids
    // После импорта не идёт с 08.12.2026 — привязку делает Р132 в шаге игроков (ночью / results-auto); прогон — для стартов,
    // импортированных раньше. Идёт по страницам заплывов на loglig — небыстро; соревнования,
    // где все пловцы уже привязаны, пропускаются без обращения к сайту.
    internal static async Task StampLogligIdsAsync(WebApplication app, string[] args)
    {
        using var scope = app.Services.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<ILogligStampService>();
        var report = await svc.BackfillAsync();

        foreach (var line in report.Lines) Console.WriteLine(line);
        Console.WriteLine(
            $"\nИтог: соревнований {report.Competitions}, привязано {report.Stamped}, " +
            $"не нашлось {report.NotFound}, пропущено {report.Skipped}");
        return;
    }

    // Игрок loglig у каждой личной строки (Р122, И-69) — дозаполнение уже затянутых стартов:
    //   dotnet run -- --stamp-row-players <compID>
    //   dotnet run -- --stamp-row-players --season <год окончания сезона> [--limit <N>]
    // compID — isr.org.il. Сам шаг идёт после импорта results-auto и ночью (loglig-rows-night, старты за 3 суток). Пишет только
    // Results.LogligPlayerId доказанным парам «заплыв + дорожка + время» и имена игроков в
    // Sys_LogligPlayers; пловцов и строки не трогает. Находки — /Admin/Health (--check-data).
    // Запрос на дисциплину с паузой 2 с: один чемпионат — минуты, сезон (--season 2026 = 2025/26) —
    // часы; --limit ограничивает число соревнований за запуск, уже пройденные пропускаются.
    internal static async Task StampRowPlayersAsync(WebApplication app, string[] args)
    {
        int? Arg(string flag)
        {
            var i = Array.IndexOf(args, flag) + 1;
            return i > 0 && i < args.Length && int.TryParse(args[i], out var v) ? v : null;
        }

        var compId = Arg("--stamp-row-players");
        var season = Arg("--season");
        if (compId is null && season is null)
        {
            Console.Error.WriteLine(
                "Usage: dotnet run -- --stamp-row-players <compID> | --stamp-row-players --season <год окончания сезона> [--limit <N>]");
            Environment.Exit(1);
            return;
        }

        using var scope = app.Services.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<ILogligRowPlayerService>();

        List<int> compIds;
        if (compId is int one) compIds = [one];
        else
        {
            var db = scope.ServiceProvider.GetRequiredService<Swimm.Infrastructure.Data.SwimmDbContext>();
            // Сезон — с 1 сентября по 31 августа; только затянутые старты с loglig-id, где ещё
            // ни у одной личной строки нет игрока (пройденные повторно не опрашиваем).
            var from = new DateTime(season!.Value - 1, 9, 1);
            var to = new DateTime(season.Value, 9, 1);
            compIds = await db.DiscoveredCompetitions.AsNoTracking()
                .Where(d => d.LogligId != null && d.DateStart >= from && d.DateStart < to)
                .Where(d => db.Results.Any(r => r.Competition!.OrgCompId == d.OrgCompId && r.RelayId == null))
                .Where(d => !db.Results.Any(r => r.Competition!.OrgCompId == d.OrgCompId && r.LogligPlayerId != null))
                .OrderBy(d => d.DateStart)
                .Select(d => d.OrgCompId)
                .Take(Arg("--limit") ?? int.MaxValue)
                .ToListAsync();
            Console.WriteLine($"Сезон {season - 1}/{season}: соревнований к прогону {compIds.Count}");
        }

        int cards = 0, requests = 0;
        foreach (var id in compIds)
        {
            var report = await svc.StampAsync(id, "cli");
            Console.WriteLine($"compID {id}: {(report.Ok ? "" : "НЕ УДАЛОСЬ — ")}{report.Message}");
            cards += report.TwoPlayerCards;
            requests += report.Requests;
        }
        if (compIds.Count > 1)
            Console.WriteLine($"\nИтог: соревнований {compIds.Count}, запросов к loglig {requests}, карточек с двумя игроками {cards}");
        if (cards > 0)
            Console.WriteLine("Раскладка «строка → игрок» — /Admin/Health, проверка «Два игрока loglig на одной карточке» (после --check-data).");
    }

    // Р137: склейка дублей пловца по игроку loglig — догон по всей базе (сам шаг игроков склеивает по игрокам
    // своего прогона):
    //   dotnet run -- --merge-row-player-twins [--apply]
    // Без сети. Без --apply — сухой прогон: пары и причины отказа. С --apply тумблер RowPlayerTwinAutoMerge
    // уважается (выключен — ничего не склеит).
    internal static async Task MergeRowPlayerTwinsAsync(WebApplication app, string[] args)
    {
        var apply = args.Contains("--apply");
        using var scope = app.Services.CreateScope();
        var twins = scope.ServiceProvider.GetRequiredService<IRowPlayerTwinMergeService>();
        var report = await twins.MergeAsync(null, apply, CancellationToken.None);

        Console.WriteLine(apply ? $"Склеено: {report.Merged.Count}" : $"СУХОЙ ПРОГОН — склеилось бы: {report.Merged.Count}");
        foreach (var line in report.Merged) Console.WriteLine("  " + line);
        if (report.Skipped.Count > 0)
        {
            Console.WriteLine($"Не склеиваются: {report.Skipped.Count}");
            foreach (var line in report.Skipped) Console.WriteLine("  " + line);
        }
        if (!apply && report.Merged.Count > 0) Console.WriteLine("Склеить: добавить --apply.");
    }

    // Р132: привязка карточек по игроку loglig у их строк — догон стартов, затянутых до 03.12.2026:
    //   dotnet run -- --link-row-players [--competition <id>] [--apply]
    // Без сети: Results.LogligPlayerId (Р122) + имена Sys_LogligPlayers. Без --apply — сухой прогон.
    // --competition — только пловцы этого соревнования (все дни его события).
    // С --apply следом идёт «пол с карточек loglig»: с --competition — по дням этого соревнования
    // (как шаг после импорта), без него — по открытым находкам results.no-gender (как кнопка в Health).
    // Сама привязка идёт в шаге игроков (ночью и после импорта results-auto).
    internal static async Task LinkRowPlayersAsync(WebApplication app, string[] args)
    {
        var apply = args.Contains("--apply");
        var ci = Array.IndexOf(args, "--competition") + 1;
        int? competitionId = ci > 0 && ci < args.Length && int.TryParse(args[ci], out var c) ? c : null;
        if (ci > 0 && competitionId is null)
        {
            Console.Error.WriteLine("Usage: dotnet run -- --link-row-players [--competition <id>] [--apply]");
            Environment.Exit(1);
            return;
        }

        using var scope = app.Services.CreateScope();
        List<int>? days = null, swimmerIds = null;
        if (competitionId is int id)
        {
            var db = scope.ServiceProvider.GetRequiredService<Swimm.Infrastructure.Data.SwimmDbContext>();
            var eventId = await db.Competitions.AsNoTracking().Where(x => x.Id == id).Select(x => (int?)x.EventId ?? -1).FirstOrDefaultAsync();
            if (eventId == 0)
            {
                Console.Error.WriteLine($"Соревнования #{id} нет.");
                Environment.Exit(1);
                return;
            }
            days = await db.Competitions.AsNoTracking()
                .Where(x => x.Id == id || (eventId > 0 && x.EventId == eventId)).Select(x => x.Id).ToListAsync();
            swimmerIds = await db.Results.AsNoTracking()
                .Where(r => days.Contains(r.CompetitionId) && r.RelayId == null).Select(r => r.SwimmerId).Distinct().ToListAsync();
            Console.WriteLine($"Соревнование #{id}: дней {days.Count} ({string.Join(", ", days)}), пловцов {swimmerIds.Count}");
        }

        var links = scope.ServiceProvider.GetRequiredService<ILogligLinkService>();
        var report = await links.LinkFromRowPlayersAsync(swimmerIds, apply, CancellationToken.None);

        foreach (var note in report.Notes) Console.WriteLine("  " + note);
        Console.WriteLine($"\n{(apply ? "" : "СУХОЙ ПРОГОН — ")}{report.Message}");
        if (!apply)
        {
            Console.WriteLine("Записать: добавить --apply.");
            return;
        }

        var gender = scope.ServiceProvider.GetRequiredService<ILogligCardGenderService>();
        if (days is not null)
        {
            foreach (var day in days)
            {
                var g = await gender.FillDayAfterImportAsync(day);
                Console.WriteLine($"Пол с карточек loglig, день #{day}: {g.Message}");
                foreach (var note in g.Notes) Console.WriteLine("  " + note);
            }
        }
        else if (report.Linked > 0)
        {
            var g = await gender.FillFromFindingsAsync();
            Console.WriteLine(g is null
                ? "Пол с карточек loglig: прогон уже идёт (кнопка или импорт) — повторите позже кнопкой в /Admin/Health."
                : $"Пол с карточек loglig: {g.Message}");
        }
        Console.WriteLine("Находки обновит --check-data.");
    }

    // Доклейка промежуточных БЕЗ переимпорта — основной путь получать промежуточные
    // (решение Влада 20.09.2026, docs/plans/splits-attach-without-repull-plan.md):
    //   dotnet run -- --attach-splits <competitionId> [--loglig <id>] [--dry-run]
    //
    // Пишет ровно два поля (RelayMembers.SplitTime, Results.TimeSplit) к строкам, которые уже в
    // базе. Переимпорт ради промежуточных при разъехавшемся ключе upsert заводит второй комплект
    // соревнования (1581: 3561 строка, И-28) — здесь этого не может быть по устройству.
    // Прогон идёт по ВСЕМ дням события, какой бы день ни передали.
    // Боевой прогон пишет итог в аудит каждому дню (как кнопка «Промежуточные», актор «cli») —
    // по нему шаг 9 чек-листа /Admin/Competitions гасит «не удалось» автозапуска. Сухой — не пишет.
    internal static async Task AttachSplitsAsync(WebApplication app, string[] args)
    {
        var idIndex = Array.IndexOf(args, "--attach-splits") + 1;
        if (idIndex >= args.Length || !int.TryParse(args[idIndex], out var competitionId))
        {
            Console.Error.WriteLine(
                "Usage: dotnet run -- --attach-splits <competitionId> [--loglig <id>] [--dry-run]");
            Environment.Exit(1);
            return;
        }

        // LogligId нужен только тем стартам, у которых нет строки discovery (склейки из
        // окружных, старый импорт из JSON) — остальным он находится сам.
        int? logligOverride = null;
        var logligIndex = Array.IndexOf(args, "--loglig") + 1;
        if (logligIndex > 0 && logligIndex < args.Length && int.TryParse(args[logligIndex], out var lg))
            logligOverride = lg;

        var apply = !args.Contains("--dry-run");
        using var scope = app.Services.CreateScope();
        var sp = scope.ServiceProvider;

        Console.WriteLine(apply
            ? $"Доклейка промежуточных соревнованию {competitionId}…"
            : $"Доклейка промежуточных соревнованию {competitionId} — СУХОЙ ПРОГОН…");
        SplitAttachResult outcome;
        if (apply)
        {
            // Сбой источника здесь — исход «не удалось» в аудите и ненулевой код выхода, а не исключение.
            var run = await sp.GetRequiredService<ISplitAutoAttachService>().AttachByCliAsync(competitionId, logligOverride);
            outcome = run.Result;
            if (run.Threw) Environment.ExitCode = 1;
            Console.WriteLine($"\nИтог в аудите: {SplitAutoAttachRules.Text(run.Kind, outcome.Report.SwimWrites, outcome.Report.LegWrites)}");
        }
        else
        {
            outcome = await sp.GetRequiredService<ISplitAttachService>().AttachAsync(competitionId, logligOverride, apply: false);
        }

        Console.WriteLine($"\n{outcome.Message}");
        // Разбивка по дням — единственный способ увидеть, что день многодневки остался пустым.
        foreach (var day in outcome.Days)
            Console.WriteLine($"  #{day.CompetitionId} {day.Date} «{day.Name}»: "
                + $"ног {day.LegWrites}, личных {day.SwimWrites}");
        if (!apply && (outcome.Report.LegWrites > 0 || outcome.Report.SwimWrites > 0))
            Console.WriteLine("\nПовтори без --dry-run, чтобы записать.");
        return;
    }

    // Чистка невозможных этапов эстафет, записанных до сторожа RelayLegFloor (решение Влада
    // 10.10.2026, docs/relays.md «Невозможный этап»):
    //   dotnet run -- --clear-implausible-legs [--apply] [--report <файл.tsv>]
    // Без --apply — сухой прогон. С --apply — одна транзакция, аудит relay.splits-clear на команду.
    // Доклейка (--attach-splits) судит этапы тем же правилом и сама их уже не пишет.
    internal static async Task ClearImplausibleLegsAsync(WebApplication app, string[] args)
    {
        var apply = args.Contains("--apply");
        var reportIndex = Array.IndexOf(args, "--report") + 1;
        var reportPath = reportIndex > 0 && reportIndex < args.Length ? args[reportIndex] : null;

        using var scope = app.Services.CreateScope();
        var cleanup = scope.ServiceProvider.GetRequiredService<IRelayLegCleanupService>();
        Console.WriteLine(apply
            ? "Невозможные этапы эстафет — ЗАПИСЬ…"
            : "Невозможные этапы эстафет — СУХОЙ ПРОГОН (база не меняется)…");
        var report = await cleanup.RunAsync(apply);

        foreach (var r in report.Rows)
            Console.WriteLine($"  relay #{r.RelayId} comp {r.CompetitionId} {r.Distance} {r.Style} итог {r.Time}: "
                              + $"{r.Reason} | этапы {string.Join(" / ", r.OldSplits.Select(s => s ?? "—"))}");
        Console.WriteLine($"\nЭстафет с этапами {report.RelaysChecked}; невозможный этап у {report.Rows.Count}, "
                          + $"ног {(report.Applied ? "обнулено" : "к обнулению")} {report.LegsCleared}");
        if (!report.Applied && report.LegsCleared > 0)
            Console.WriteLine("Повтори с --apply, чтобы записать. Сделай бэкап базы перед этим.");

        if (reportPath != null)
        {
            await File.WriteAllLinesAsync(reportPath, report.Rows
                .Select(r => string.Join('\t', r.RelayId, r.CompetitionId, r.Distance, r.Style, r.Time, r.Reason,
                    string.Join(";", r.OldSplits.Select(s => s ?? ""))))
                .Prepend("relay_id\tcompetition_id\tdistance\tstyle\ttime\treason\told_splits"));
            Console.WriteLine($"Отчёт: {reportPath}");
        }
    }

    // Разведка пособытийного источника loglig (шаг 3 «склеенных сессий», data-integrity §10):
    //   dotnet run -- --pull-events <discoveredId> [--import]
    //   dotnet run -- --pull-events <discoveredId> --relays-only [--import]
    // --relays-only (Р107): только эстафеты, по составу со страниц событий (с 2026/27 страница его
    // печатает). С --import заменяет эстафеты соревнования, личные строки не трогает.
    // Только читает и отчитывается: сколько событий, строк, по каким раундам, какие имена не
    // сопоставились с пловцами в БД и сколько официальных клубных очков насчитал организатор.
    // Ходит в чужой прод с паузой 2 с между запросами — на большом чемпионате это минуты.
    internal static async Task PullEventsAsync(WebApplication app, string[] args)
    {
        var peIndex = Array.IndexOf(args, "--pull-events") + 1;
        if (peIndex >= args.Length || !int.TryParse(args[peIndex], out var discoveredId))
        {
            Console.Error.WriteLine("Usage: dotnet run -- --pull-events <discoveredId>");
            Environment.Exit(1);
            return;
        }

        using var scope = app.Services.CreateScope();
        var pull = scope.ServiceProvider.GetRequiredService<ILogligEventPullService>();

        if (args.Contains("--relays-only"))
        {
            var relaysImport = args.Contains("--import");
            var relaysSummary = string.Empty;
            LogligRelayPullReport relays;
            if (relaysImport)
                (relays, relaysSummary) = await pull.ImportRelaysAsync(discoveredId);
            else
                relays = await pull.RelaysDryRunAsync(discoveredId);

            Console.WriteLine($"«{relays.CompetitionName}»: эстафетных событий {relays.RelayEvents}, " +
                              $"команд у источника {relays.Teams} (без состава {relays.TeamsWithoutLegs}), у нас эстафет {relays.OurRelays}");
            Console.WriteLine($"  ног {relays.Legs}: по id карточки {relays.LegsByLogligId}, по имени {relays.LegsByName}, " +
                              $"не узнано {relays.UnresolvedLegs.Count}");
            foreach (var leg in relays.UnresolvedLegs.Take(20))
                Console.WriteLine($"      {leg}");
            Console.WriteLine(relaysImport
                ? $"ИМПОРТ ЭСТАФЕТ: {relaysSummary}"
                : relays.CanImport
                    ? "Можно импортировать: повторите с --import (личные строки не тронутся)."
                    : "Импорт невозможен — см. выше.");
            return;
        }

        // Без --import это чистая разведка. С ним — переимпорт поверх существующего:
        // upsert с удалением исчезнувших (ключ сменился из-за Round) и сохранением эстафет.
        var doImport = args.Contains("--import");
        var summary = string.Empty;
        LogligPullReport report;
        if (doImport)
            (report, summary) = await pull.ImportAsync(discoveredId);
        else
            report = await pull.DryRunAsync(discoveredId);

        Console.WriteLine($"«{report.CompetitionName}»: событий {report.Events}, личных строк {report.IndividualRows}");
        Console.WriteLine($"  эстафетных событий пропущено: {report.RelayEvents} (эстафеты по составу со страниц — --relays-only, Р107)");
        foreach (var (round, count) in report.RowsByRound.OrderByDescending(r => r.Value))
            Console.WriteLine($"  раунд {round}: {count}");

        Console.WriteLine($"  официальные клубные очки: сумма {report.OfficialClubPoints.Values.Sum()}");
        foreach (var (club, points) in report.OfficialClubPoints.OrderByDescending(c => c.Value).Take(5))
            Console.WriteLine($"      {points,6}  {club}");

        Console.WriteLine($"  имена без пары в БД: {report.UnresolvedNames.Count}");
        foreach (var name in report.UnresolvedNames.Take(10))
            Console.WriteLine($"      {name}");

        if (doImport)
        {
            Console.WriteLine($"ИМПОРТ: {summary}");
            Console.WriteLine("Не забудь пересчитать зачёт: dotnet run -- --rebuild-club-standings");
        }
        return;
    }

    // Сверка ЛИЧНЫХ строк с пособытийным источником и ремонт мест (И-62):
    //   dotnet run -- --pull-places <discoveredId> [--apply] [--report <file.tsv>]
    // PDF сводит секцию «כללי» обоих полов в один список со сквозными местами; страница события
    // у loglig одного пола. Сверяет место, время, год по паре «день+дисциплина+пол+заплыв+дорожка»,
    // пишет только МЕСТО и только у пар с тем же временем и годом. Без --apply — dry-run.
    internal static async Task PullPlacesAsync(WebApplication app, string[] args)
    {
        var index = Array.IndexOf(args, "--pull-places") + 1;
        if (index >= args.Length || !int.TryParse(args[index], out var discoveredId))
        {
            Console.Error.WriteLine("Usage: dotnet run -- --pull-places <discoveredId> [--apply] [--report <file.tsv>]");
            Environment.ExitCode = 1;
            return;
        }
        var reportIndex = Array.IndexOf(args, "--report") + 1;
        var reportPath = reportIndex > 0 && reportIndex < args.Length ? args[reportIndex] : null;

        using var scope = app.Services.CreateScope();
        var svc = scope.ServiceProvider.GetRequiredService<ILogligPlaceRepairService>();
        var report = await svc.RepairAsync(discoveredId, args.Contains("--apply"));
        var plan = report.Plan;

        Console.WriteLine($"«{report.CompetitionName}»: личных событий {report.Events}, " +
                          $"строк у источника {report.SourceRows}, у нас {report.DbRows}, сопоставлено {plan.Changes.Count}");
        if (report.UnreadableEvents.Count > 0)
            Console.WriteLine($"  loglig не отдал события (пропущены): {string.Join(", ", report.UnreadableEvents)}");

        var changes = plan.Changes.Where(c => c.WillApply).ToList();
        Console.WriteLine($"  «כללי» — место к правке: {changes.Count}, из них медаль меняется у " +
                          $"{changes.Count(c => (c.PositionBefore is >= 1 and <= 3) != (c.PositionAfter is >= 1 and <= 3))}");
        foreach (var g in changes.GroupBy(c => $"{c.Date} {c.Distance} {c.StyleName} · {c.Gender}"))
            Console.WriteLine($"      {g.Key}: {g.Count()}");
        foreach (var c in changes.Take(8))
            Console.WriteLine($"      #{c.ResultId} {c.FullName}: место {c.PositionBefore} → {c.PositionAfter}");

        // Возрастные секции не пишем: там расхождение — напечатанное в протоколе (Р76).
        var ageSections = plan.Changes.Where(c => c.HasChanges && !c.IsOpenSection).ToList();
        Console.WriteLine($"  возрастные секции — место расходится, НЕ пишем (решает человек): {ageSections.Count}");
        foreach (var c in ageSections.Take(30))
            Console.WriteLine($"      {c.Date} {c.Distance} {c.StyleName} · {c.Category} · #{c.ResultId} {c.FullName}: " +
                              $"у нас {c.PositionBefore}, по секции источника {c.PositionAfter}");

        Console.WriteLine($"  время или год не совпали (место не трогаем): {plan.Mismatches.Count}");
        foreach (var m in plan.Mismatches.Take(30)) Console.WriteLine($"      {m}");
        Console.WriteLine($"  без пары: {plan.Unmatched.Count}");
        foreach (var u in plan.Unmatched.Take(30)) Console.WriteLine($"      {u}");

        if (reportPath != null)
        {
            await File.WriteAllLinesAsync(reportPath, plan.Changes
                .Select(c => string.Join('\t', c.ResultId, c.Date, c.Distance, c.StyleName, c.Gender, c.Category,
                    c.FullName, c.PositionBefore, c.PositionAfter, c.HasChanges ? "change" : ""))
                .Prepend("result_id\tdate\tdistance\tstyle\tgender\tcategory\tname\tplace_before\tplace_after\tstatus")
                .Concat(plan.Mismatches.Select(m => "mismatch\t" + m))
                .Concat(plan.Unmatched.Select(u => "unmatched\t" + u)));
            Console.WriteLine($"Отчёт: {reportPath}");
        }

        if (!plan.CanApply)
        {
            Console.WriteLine($"  НЕПРИМЕНИМО — общий ключ, пары не доказаны ({plan.Problems.Count}):");
            foreach (var p in plan.Problems.Take(20)) Console.WriteLine($"      {p}");
            return;
        }

        Console.WriteLine(report.Applied > 0
            ? $"ПРИМЕНЕНО: обновлено мест {report.Applied}, дни события пересчитаны"
            : "Ничего не записано (dry-run). Повторите с --apply.");
    }

    // Ремонт зачётных полос эстафет по пособытийному источнику (data-integrity §10):
    //   dotnet run -- --pull-relays <discoveredId> [--whole-event] [--apply]
    // PDF печатает эстафеты сквозной дисциплиной (пол «none», места через все полосы), а сайт
    // держит их полосными событиями. Прогон правит ТОЛЬКО пол, полосу и место; состав, ноги и
    // RelayId остаются как есть. Без --apply — dry-run. Ходит в чужой прод с паузой 2 с.
    // --whole-event — место по всей эстафете, а не внутри секции страницы loglig («בנות 14»…):
    // так, когда регламент считает эстафету одним событием (событие 60, решение 01.12.2026).
    internal static async Task PullRelaysAsync(WebApplication app, string[] args)
    {
        var prIndex = Array.IndexOf(args, "--pull-relays") + 1;
        if (prIndex >= args.Length || !int.TryParse(args[prIndex], out var relayDiscoveredId))
        {
            Console.Error.WriteLine("Usage: dotnet run -- --pull-relays <discoveredId> [--whole-event] [--apply]");
            Environment.Exit(1);
            return;
        }

        using var scope = app.Services.CreateScope();
        var relays = scope.ServiceProvider.GetRequiredService<ILogligRelayBandService>();
        var relayReport = await relays.RepairAsync(
            relayDiscoveredId, args.Contains("--apply"), wholeEventPlaces: args.Contains("--whole-event"));

        Console.WriteLine($"«{relayReport.CompetitionName}»: эстафетных событий {relayReport.RelayEvents}, " +
                          $"строк у источника {relayReport.SourceRows}, у нас {relayReport.DbRows}");
        Console.WriteLine($"  клубные очки эстафет: было {relayReport.PointsBefore}, " +
                          $"станет {relayReport.PointsAfter}, официально {relayReport.OfficialPoints}");
        if (relayReport.UnreadableEvents is { Count: > 0 } unreadableEvents)
            Console.WriteLine($"  loglig не отдал события (пропущены): {string.Join(", ", unreadableEvents)}");
        if (relayReport.NotSwumEvents is { Count: > 0 } notSwumEvents)
            Console.WriteLine($"  ещё не проплыты, ни одного времени (пропущены): {string.Join(", ", notSwumEvents)}");

        if (relayReport.Plan.Problems.Count > 0)
        {
            Console.WriteLine($"  НЕПРИМЕНИМО, расхождений {relayReport.Plan.Problems.Count}:");
            foreach (var problem in relayReport.Plan.Problems.Take(20))
                Console.WriteLine($"      {problem}");
            Console.WriteLine("  План не применяется целиком: полосы разложены наполовину дали бы кривые места.");
            return;
        }

        var relayChanges = relayReport.Plan.Changes.Where(c => c.HasChanges).ToList();
        Console.WriteLine($"  строк к правке: {relayChanges.Count} из {relayReport.Plan.Changes.Count}");
        foreach (var band in relayChanges.GroupBy(c => $"{c.StyleName} {c.Distance} · {c.GenderAfter} {c.BandAfter}"))
            Console.WriteLine($"      {band.Key}: {band.Count()}");
        foreach (var change in relayChanges.Take(5))
            Console.WriteLine($"      #{change.ResultId} {change.Club}: " +
                              $"{change.GenderBefore}/{change.BandBefore}/место {change.PositionBefore} → " +
                              $"{change.GenderAfter}/{change.BandAfter}/место {change.PositionAfter}");

        Console.WriteLine(relayReport.Applied > 0
            ? $"ПРИМЕНЕНО: обновлено строк {relayReport.Applied}, зачёт соревнования пересчитан"
            : "Ничего не записано (dry-run). Повторите с --apply.");
        return;
    }

    // Построчный разбор расхождения с официальными клубными очками (data-integrity §10):
    //   dotnet run -- --points-diff <competitionId>
    // Проверка реестра показывает величину долга («наши X, официальные Y»), а этот прогон —
    // из чего он состоит: отделяет наши ошибки от дефектов источника. Только читает.
    internal static async Task PointsDiffAsync(WebApplication app, string[] args)
    {
        var pdIndex = Array.IndexOf(args, "--points-diff") + 1;
        if (pdIndex >= args.Length || !int.TryParse(args[pdIndex], out var diffCompetitionId))
        {
            Console.Error.WriteLine("Usage: dotnet run -- --points-diff <competitionId>");
            Environment.Exit(1);
            return;
        }

        using var scope = app.Services.CreateScope();
        var diffDb = scope.ServiceProvider.GetRequiredService<Swimm.Infrastructure.Data.SwimmDbContext>();

        var comp = await diffDb.Competitions.AsNoTracking()
            .Where(c => c.Id == diffCompetitionId)
            .Select(c => new { c.Id, c.Name, c.Date, c.IsMasters, c.PointRuleClubsId, c.CountryId })
            .FirstOrDefaultAsync();
        if (comp is null)
        {
            Console.Error.WriteLine($"Соревнование #{diffCompetitionId} не найдено");
            Environment.Exit(1);
            return;
        }

        var diffRules = await diffDb.PointRulesClubs.AsNoTracking().Include(r => r.Entries).ToListAsync();
        var diffRule = Swimm.Infrastructure.Services.CompetitionRuleResolver.Resolve(
            diffRules, comp.PointRuleClubsId, comp.IsMasters,
            DateOnly.TryParseExact(comp.Date, "dd/MM/yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsedDate) ? parsedDate : DateOnly.MinValue,
            Swimm.Infrastructure.Services.HomeCountry.Effective(comp.CountryId,
                await Swimm.Infrastructure.Services.HomeCountry.IdAsync(diffDb.Countries)));

        var diffRaw = await diffDb.Results.AsNoTracking()
            .Where(r => r.CompetitionId == diffCompetitionId && r.OfficialClubPoints != null)
            .Select(r => new
            {
                r.Id,
                Style = r.Style!.Name,
                r.Distance,
                r.Gender,
                r.EventStyleAge,
                r.Round,
                r.HeatType,
                r.Position,
                r.Heat,
                r.TimeMillisecond,
                r.TimeFail,
                IsRelay = r.RelayId != null,
                Official = r.OfficialClubPoints!.Value
            })
            .ToListAsync();

        var diffRows = diffRaw.Select(r =>
        {
            // Ровно как на витрине: предварительный заплыв (Р34) и общий финал «כללי» (Р43)
            // места не дают. Гашение — это НАШЕ правило, и разбор обязан его учитывать.
            var suppressed = r.HeatType == "prelim" || r.HeatType == "extra"
                          || r.Round == Swimm.Domain.ResultRounds.FinalOpen;
            var ours = Swimm.Infrastructure.Services.PointRulesClubsScoring.RelayPointsFor(
                diffRule, suppressed ? null : r.Position, r.TimeFail, r.IsRelay);
            return new OfficialPointsRow(
                r.Id,
                SectionKey: $"{r.Style}|{r.Distance}|{r.Gender}|{r.EventStyleAge}|{r.Round}",
                Label: $"{r.Distance} {r.Style} · {r.Gender} {r.EventStyleAge} · {r.Round ?? "—"}",
                r.Position, r.Heat, r.TimeMillisecond, suppressed, ours, r.Official);
        }).ToList();

        var diff = OfficialPointsDiffAnalyzer.Analyze(
            diffRows,
            place => Swimm.Infrastructure.Services.PointRulesClubsScoring.PointsFor(diffRule, place, false));

        Console.WriteLine($"«{comp.Name}» ({comp.Date}), правило #{diffRule?.Id.ToString() ?? "нет"}");
        Console.WriteLine($"  строк с эталоном {diff.Rows}: наши {diff.Ours}, официальные {diff.Official}, " +
                          $"расхождение {diff.Ours - diff.Official}, строк с расхождением {diff.Mismatched}");
        foreach (var group in diff.Groups)
        {
            Console.WriteLine($"\n  [{group.Kind}] строк {group.Rows}, очков {group.Diff:+#;-#;0}");
            Console.WriteLine($"      {group.Explanation}");
            foreach (var example in group.Examples) Console.WriteLine($"      · {example}");
        }
        return;
    }
}
