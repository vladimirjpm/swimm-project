using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Mapping;
using Swimm.Application.Dtos;

namespace Swimm.API.BackgroundServices;

/// <summary>
/// Фоновая проверка isr.org.il (B3, фаза 6): по расписанию синхронизирует «входящие»
/// Sys_DiscoveredCompetitions. Управляется настройками DiscoveryEnabled /
/// DiscoveryIntervalHours (Admin/Settings) — проверяются каждый тик, перезапуск не нужен.
/// Выключено по умолчанию.
///
/// «Последний запуск» — в журнале <c>Sys_JobRuns</c> (В12, <see cref="ScheduledJob"/>), задачи
/// <see cref="JobNames.Discovery"/> и <see cref="JobNames.StartList"/>: перезапуск API наружу не
/// ходит. Кнопка «Проверить сейчас» (текущий сезон) пишет в тот же журнал успех discovery.
/// Регистрируется только там, где включены фоновые расписания (<c>HostingMode.BackgroundJobsEnabled</c>:
/// ProdAdmin — да, прод и локальная разработка — нет).
///
/// С10 (docs/plans/start-list-plan.md): второй проход в том же цикле, отдельного сервиса
/// не заводим. Управляется StartListEnabled / StartListDaysAhead / StartListIntervalHours (П3),
/// тоже выключен по умолчанию. Забор одного соревнования — под две сотни запросов с паузой (минуты), это
/// фон — торопиться некуда, но каждая итерация берёт свой DbContext-скоуп, не держит его
/// на всё окно, и уважает stoppingToken.
///
/// П5 (docs/plans/prod-auto-pull-plan.md §4.4): третий проход — results-auto, режим
/// ResultsAutoMode (off / report / import), шаг ResultsAutoIntervalHours; одна строка за тик.
/// П6: в import строка «взяла бы» импортируется в том же тике; четвёртый проход — сводное письмо
/// results-auto-mail раз в сутки с 08:00 по Израилю, пока режим не off.
///
/// 08.12.2026: пятый проход — loglig-rows-night, ночью (01–06 по Израилю) игроки loglig по строкам и
/// пол у недавно затянутых стартов, где игроков ещё нет: импорт из ProdAdmin страницы дисциплин больше
/// не обходит (prod-auto-pull-plan, «Страницы заплывов после импорта»). От режима results-auto не зависит.
/// </summary>
public sealed class CompetitionDiscoveryBackgroundService : BackgroundService
{
    /// <summary>Как часто перечитываем настройки и журнал.</summary>
    private static readonly TimeSpan IdleCheck = TimeSpan.FromMinutes(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<CompetitionDiscoveryBackgroundService> _logger;

    /// <summary>Ночь (дата по Израилю), когда дни обхода уже помечены «без :2053» (служба не запускается по уровню).</summary>
    private DateTime? _level1MarkedNight;

    public CompetitionDiscoveryBackgroundService(
        IServiceScopeFactory scopeFactory,
        ILogger<CompetitionDiscoveryBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = _scopeFactory.CreateAsyncScope();
                var settings = scope.ServiceProvider.GetRequiredService<ISettingsService>();
                var discoveryJob = JobNames.Get(JobNames.Discovery);
                if (discoveryJob.IsEnabled(settings))
                {
                    await ScheduledJob.RunIfDueAsync(_scopeFactory, JobNames.Discovery, discoveryJob.Interval(settings), async ct =>
                    {
                        await using var jobScope = _scopeFactory.CreateAsyncScope();
                        var discovery = jobScope.ServiceProvider.GetRequiredService<ICompetitionDiscoveryService>();
                        var result = await discovery.SyncAsync(year: null, ct); // фон тянет только текущий сезон
                        var summary = JobRunSummaries.Discovery(result);
                        _logger.LogInformation("Discovery (фон): {Summary}", summary);
                        return new JobRunOutcome(summary, JobRunDetails.Discovery(result));
                    }, _logger, stoppingToken);
                }

                // С10: второй проход, стартовый протокол будущих стартов. Забор одного
                // соревнования занимает минуты, поэтому идёт следом, а не параллельно с
                // discovery.SyncAsync выше. Своя строка журнала: упавший забор списка не
                // откладывает протоколы и наоборот.
                // П3 (prod-auto-pull-plan §4.3): интервал свой (StartListIntervalHours, 3 ч) —
                // это шаг тика, а кого смотреть в тик, решает StartListSweepRules по близости
                // старта и журналу заборов. ScheduledJob по-прежнему решает только «пора ли тик»
                // и держит заявку (П1) на весь тик.
                // Тихие часы (умолчание 00–06 по Израилю, 08.12.2026): правилом до заявки, как у ночной
                // службы — ночью задача даже не «пора», первый тик после конца окна идёт сразу. Времена
                // обхода — настройки (StartListSweepOptions), читаются каждый тик: правка без деплоя.
                var startListJob = JobNames.Get(JobNames.StartList);
                var sweepOptions = StartListSweepOptions.From(settings);
                // Ворота (loglig-request-levels-plan §2.4, В9, оба уровня): тик заводится, только если какому-то старту
                // окна пора по правилу уровня или пора суточная догрузка loglig-id. Проверка — три запроса к базе, без
                // сети; пустых прогонов в журнале нет, а забор идёт сразу, как наступил слот/шаг.
                if (startListJob.IsEnabled(settings) && !StartListSweepRules.InQuietHours(DateTime.UtcNow, sweepOptions)
                    && await StartListGateOpenAsync(settings, sweepOptions, stoppingToken))
                {
                    await ScheduledJob.RunIfDueAsync(_scopeFactory, JobNames.StartList, StartListSweepRules.TickFloor, async ct =>
                    {
                        await using var jobScope = _scopeFactory.CreateAsyncScope();
                        var daysAhead = Math.Max(1, settings.GetValue(JobNames.StartListDaysAheadKey, 14));
                        // Итог этого тика ещё не записан — в журнале прошлый успех: по нему
                        // решается, нужна ли суточная догрузка loglig-id.
                        var previous = await jobScope.ServiceProvider.GetRequiredService<IJobRunStore>()
                            .GetAsync(JobNames.StartList, ct);
                        var sweep = jobScope.ServiceProvider.GetRequiredService<IStartListScheduleService>();
                        var sweepReport = await sweep.RunAsync(daysAhead, previous.LastSuccessAt, ct, sweepOptions);
                        var summary = JobRunSummaries.StartList(sweepReport, daysAhead);
                        _logger.LogInformation("Стартовый протокол (фон): {Summary}", summary);
                        return summary;
                    }, _logger, stoppingToken);
                }

                // П5 (prod-auto-pull-plan §4.4): третий проход — результаты прошедших стартов,
                // одна строка «Входящих» за тик. Здесь, а не своей службой: так он строго
                // последователен с забором старт-листов (loglig не получает два потока сразу,
                // процесс сайта — два разбора PDF сразу) и идёт ровно там, где discovery
                // (HostingMode.DiscoveryScheduleEnabled), без второго правила регистрации.
                // Режим off (умолчание) — тик даже не заводится: журнал не копит пустых строк.
                var resultsJob = JobNames.Get(JobNames.ResultsAuto);
                if (resultsJob.IsEnabled(settings)
                    && ResultsAutoModes.Parse(settings.Get(ResultsAutoModes.SettingKey)?.Value) != ResultsAutoModes.Off)
                {
                    // Вечернее окно (09.12.2026, ResultsAutoFromLocalHour): до него тик даже не «пора» —
                    // журнал не трогается. Сводка ниже от окна не зависит, у неё своё (с 08:00).
                    // Слоты (loglig-request-levels-plan §5.2, В13; с 12.2026 — на всех уровнях): заходы только в слоты (20:00 и 22:00), за слот —
                    // ResultsAutoL1RowsPerSlot строк; перепроверки попадают в ближайший слот.
                    if (LogligLevels.GentlePulls)
                    {
                        var slots = ResultsAutoLevelRules.Slots(settings);
                        JobRunState state;
                        await using (var stateScope = _scopeFactory.CreateAsyncScope())
                            state = await stateScope.ServiceProvider.GetRequiredService<IJobRunStore>()
                                .GetAsync(JobNames.ResultsAuto, stoppingToken);
                        if (ResultsAutoLevelRules.IsDue(state.LastAttemptAt, DateTime.UtcNow, slots))
                        {
                            await ScheduledJob.RunIfDueAsync(_scopeFactory, JobNames.ResultsAuto, StartListSweepRules.TickFloor, async ct =>
                            {
                                var summaries = new List<string>();
                                string? details = null;
                                for (var i = 0; i < ResultsAutoLevelRules.RowsPerSlot(settings); i++)
                                {
                                    await using var jobScope = _scopeFactory.CreateAsyncScope();
                                    var report = await jobScope.ServiceProvider.GetRequiredService<IResultsAutoService>()
                                        .RunOnceAsync(new ResultsAutoRunOptions(PickAhead: ResultsAutoLevelRules.PickAhead), ct);
                                    summaries.Add(JobRunSummaries.ResultsAuto(report));
                                    details ??= JobRunDetails.ResultsAuto(report);
                                    if (report.Row is null) break; // брать больше нечего
                                }
                                // Этап 2а: проба «есть ли промежуточные» — после обычной работы слота, под тем же
                                // BackgroundJobScope (в счётчике — results-auto, вид probe). Идёт и когда «Входящих» не нашлось.
                                var probeTail = await RunSplitProbeAsync(settings, ct);
                                var summary = string.Join(" | ", summaries) + probeTail;
                                _logger.LogInformation("Результаты (фон, слоты): {Summary}", summary);
                                return new JobRunOutcome(summary, details);
                            }, _logger, stoppingToken);
                        }
                    }
                    else if (ResultsAutoTickWindow.IsOpen(DateTime.UtcNow, ResultsAutoTickWindow.FromHour(settings)))
                    {
                        await ScheduledJob.RunIfDueAsync(_scopeFactory, JobNames.ResultsAuto, resultsJob.Interval(settings), async ct =>
                        {
                            await using var jobScope = _scopeFactory.CreateAsyncScope();
                            var report = await jobScope.ServiceProvider.GetRequiredService<IResultsAutoService>().RunTickAsync(ct);
                            var summary = JobRunSummaries.ResultsAuto(report);
                            _logger.LogInformation("Результаты (фон): {Summary}", summary);
                            return new JobRunOutcome(summary, JobRunDetails.ResultsAuto(report));
                        }, _logger, stoppingToken);
                    }

                    // П6 (Р-5): сводка Владу раз в сутки. Час — правилом до заявки: до восьми утра
                    // задача даже не «пора», журнал не трогается. Период — с прошлой отправки.
                    var mailJob = JobNames.Get(JobNames.ResultsAutoMail);
                    if (mailJob.IsEnabled(settings) && ResultsAutoMailRules.InSendWindow(DateTime.UtcNow))
                    {
                        await ScheduledJob.RunIfDueAsync(_scopeFactory, JobNames.ResultsAutoMail, mailJob.Interval(settings), async ct =>
                        {
                            await using var jobScope = _scopeFactory.CreateAsyncScope();
                            var now = DateTime.UtcNow;
                            var previous = await jobScope.ServiceProvider.GetRequiredService<IJobRunStore>()
                                .GetAsync(JobNames.ResultsAutoMail, ct);
                            var digest = await jobScope.ServiceProvider.GetRequiredService<IResultsAutoMailer>()
                                .SendDigestAsync(ResultsAutoMailRules.Since(previous.LastSuccessAt, now), now, ct);
                            var summary = JobRunSummaries.ResultsAutoMail(digest);
                            _logger.LogInformation("Сводка results-auto (фон): {Summary}", summary);
                            // Было что сообщить, а не ушло — неудача: ScheduledJob повторит через час.
                            if (digest.Failed) throw new InvalidOperationException(summary);
                            return summary;
                        }, _logger, stoppingToken);
                    }
                }

                // Пятый проход (08.12.2026): игроки loglig по строкам + пол — ночью, раз за ночь. Час —
                // правилом до заявки, как у сводки: днём задача даже не «пора». Здесь, в той же петле:
                // loglig не получает два потока сразу (со старт-листами и results-auto).
                var rowsJob = JobNames.Get(JobNames.LogligRowsNight);
                // Службы карточек на этапе 1 не запускаются ни на одном уровне (loglig-week-budget-plan §8): игроки по строкам и пол
                // ходят только на страницы заплывов и карточки — их место в остатке дня, этап 2б.
                if (rowsJob.IsEnabled(settings) && !LogligLevels.Skips(JobNames.LogligRowsNight, settings)
                    && LogligRowsNightRules.InNightWindow(DateTime.UtcNow))
                {
                    await ScheduledJob.RunIfDueAsync(_scopeFactory, JobNames.LogligRowsNight, rowsJob.Interval(settings), async ct =>
                    {
                        await using var jobScope = _scopeFactory.CreateAsyncScope();
                        var report = await jobScope.ServiceProvider.GetRequiredService<ILogligRowsNightRunner>().RunAsync(ct);
                        var summary = JobRunSummaries.LogligRowsNight(report);
                        _logger.LogInformation("Игроки loglig ночью (фон): {Summary}", summary);
                        return summary;
                    }, _logger, stoppingToken);
                }
                // Служба не запускается по уровню (10.12.2026): на :2053 не ходим, но дни, которых ждёт обход, помечаем «затянуто без
                // :2053» — раз за ночь, только база. Иначе за 3 дня они выпали бы из окна, и очередь этапа 2б их не догнала бы.
                else if (rowsJob.IsEnabled(settings) && LogligLevels.Skips(JobNames.LogligRowsNight, settings)
                         && LogligRowsNightRules.InNightWindow(DateTime.UtcNow)
                         && _level1MarkedNight != IsraelTime.ToLocal(DateTime.UtcNow).Date)
                {
                    await using var markScope = _scopeFactory.CreateAsyncScope();
                    var marked = await markScope.ServiceProvider.GetRequiredService<ILogligRowsNightRunner>().MarkPendingAsync(stoppingToken);
                    _level1MarkedNight = IsraelTime.ToLocal(DateTime.UtcNow).Date;
                    if (marked > 0)
                        _logger.LogInformation("loglig-rows-night: не запускается по уровню — на :2053 не ходим, помечено «без :2053» {Marked}", marked);
                }
            }
            catch (OperationCanceledException)
            {
                // приложение останавливается
            }
            catch (Exception ex)
            {
                // Сюда — только сбой самого журнала/настроек (база лежит): работа ловит свои ошибки сама.
                _logger.LogWarning(ex, "Discovery (фон): тик не удался");
            }

            try
            {
                await Task.Delay(IdleCheck, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break; // остановка сервиса — штатный выход
            }
        }
    }

    /// <summary>
    /// Проход пробы промежуточных (этап 2а, docs/plans/loglig-2a-probe-spec.md §6): число запросов — вид «проба» таблицы на
    /// текущем уровне, 0 — прохода нет. Сбой пробы слот не роняет: хвост в строку итога results-auto («; проба
    /// промежуточных: есть 1, нет 2, не дошли 1»); отмена — наверх.
    /// </summary>
    private async Task<string> RunSplitProbeAsync(ISettingsService settings, CancellationToken ct)
    {
        var level = LogligLevels.Current(settings);
        var quota = Loglig2053Table.From(settings).Quota(Loglig2053Rows.Probe, level);
        if (level < LogligLevels.Level2 || quota <= 0) return "";
        try
        {
            await using var scope = _scopeFactory.CreateAsyncScope();
            if (scope.ServiceProvider.GetService<ICurrentActor>() is Swimm.API.Services.HttpCurrentActor actor)
                actor.BackgroundName = Swimm.API.Services.ResultsAutoImporter.ActorName;
            var report = await scope.ServiceProvider.GetRequiredService<ILogligSplitProbeService>().ProbePendingAsync(quota, ct);
            foreach (var r in report.Results) _logger.LogInformation("{Line}", r.Line);
            return LogligSplitProbeRules.Tail(report.Yes, report.No, report.Unanswered, report.NotReached);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Проба промежуточных (фон): проход не удался");
            return "; проба промежуточных: не удалась";
        }
    }

    /// <summary>
    /// Ворота start-list (loglig-request-levels-plan §2.4): какому-то старту окна пора по правилу уровня или пора суточная
    /// догрузка loglig-id. Без сети: план из базы (<see cref="IStartListScheduleService.GetPlanAsync"/>) и журнал задачи.
    /// </summary>
    private async Task<bool> StartListGateOpenAsync(ISettingsService settings, StartListSweepOptions options, CancellationToken ct)
    {
        await using var scope = _scopeFactory.CreateAsyncScope();
        var previous = await scope.ServiceProvider.GetRequiredService<IJobRunStore>().GetAsync(JobNames.StartList, ct);
        if (StartListSweepRules.DetailsDue(previous.LastSuccessAt, DateTime.UtcNow)) return true;
        var daysAhead = Math.Max(1, settings.GetValue(JobNames.StartListDaysAheadKey, 14));
        var plan = await scope.ServiceProvider.GetRequiredService<IStartListScheduleService>().GetPlanAsync(daysAhead, options, ct);
        return plan.AnyDue;
    }

}
