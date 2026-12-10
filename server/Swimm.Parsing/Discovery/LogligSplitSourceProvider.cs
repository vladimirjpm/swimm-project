using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Parsing.Parsers.IsrOrg;

namespace Swimm.Parsing.Discovery;

/// <summary>
/// Промежуточные loglig для доклейки БЕЗ переимпорта: сетка дисциплин → PDF «זמני ביניים»
/// каждой → разбор → плоские записи источника (<see cref="SplitSource"/>).
///
/// От <see cref="LogligRelaySplitProvider"/> отличается только тем, что НИЧЕГО не дописывает:
/// сопоставлять со строками базы будет <see cref="SplitAttachMatcher"/>. Скачивание, разбор
/// и оба перевода словаря (пол эстафеты из категории, комплекс → individual_medley) общие с
/// ним — переписывать их здесь нельзя, разъедутся.
///
/// «Всё или ничего» по ЭСТАФЕТАМ сохраняем: не скачалась или не разобралась хоть одна
/// эстафетная дисциплина — бросаем, и доклейка не пишет ничего. Полдоклейки хуже, чем
/// ничего: по флагу «есть промежуточные» уже не понять, какие эстафеты остались без них.
/// Личные — часть необязательная: их сбой не роняет эстафеты, а уходит строкой в отчёт.
/// Исключение из «всё или ничего» — дисциплина, у которой loglig PDF промежуточных не отдаёт
/// вовсе (<see cref="LogligSplitPdfMissingException"/>, 6595 / 58140): её пропускаем и называем
/// в отчёте — доклеивать ей нечего, а из-за неё не доклеивалось всё соревнование.
///
/// Ранняя остановка (06.12.2026): первые <see cref="ProbeDisciplines"/> личных дисциплин без
/// отрезков — промежуточных у соревнования нет, остальное не запрашиваем
/// (docs/plans/splits-attach-without-repull-plan.md, «Ранняя остановка»).
/// </summary>
public sealed class LogligSplitSourceProvider : ISplitSourceProvider
{
    /// <summary>
    /// Сколько первых личных дисциплин длиннее 50 м спросить, прежде чем решить «у соревнования
    /// промежуточных нет». Порядок — программа: первые дисциплины проплыты и у идущего соревнования.
    /// </summary>
    internal const int ProbeDisciplines = 3;

    private readonly ICompetitionDiscoveryProvider _loglig;
    private readonly ILogger<LogligSplitSourceProvider> _logger;

    public LogligSplitSourceProvider(
        ICompetitionDiscoveryProvider loglig, ILogger<LogligSplitSourceProvider> logger)
    {
        _loglig = loglig;
        _logger = logger;
    }

    public async Task<SplitSource> FetchAsync(int logligId, CancellationToken ct = default, bool askAll = false)
    {
        var grid = await _loglig.FetchDisciplineGridAsync(logligId, ct);

        // Дисциплины, у которых loglig промежуточных не отдаёт вовсе (пустой ответ вместо PDF).
        var missing = new List<int>();

        var relays = grid.Where(r => r.IsRelay).ToList();

        // У 50 м отрезков нет — лишний запрос к loglig (то же правило, что у пути импорта).
        var individual = grid
            .Where(r => !r.IsRelay && int.TryParse(r.Distance, out var dist) && dist > 50)
            .ToList();

        // Личные идут ПЕРВЫМИ (до 06.12.2026 — после эстафет): по ним решается, есть ли у
        // соревнования промежуточные вообще. Кнопка «זמני ביניים» у loglig есть на каждой странице
        // заплыва, с отрезками или без, поэтому узнать можно только запросом. Решение Влада
        // 06.12.2026: первые ProbeDisciplines личных дисциплин длиннее 50 м пусты — электроники
        // не было, остальные дисциплины и эстафеты не запрашиваем (loglig блокирует за частые
        // запросы, а у соревнования без отрезков таких запросов было по одному на заплыв).
        var swims = new List<SplitSourceSwim>();
        string swimsMessage;
        var incomplete = false;
        var noSplits = false;
        try
        {
            var asked = 0;
            foreach (var d in individual)
            {
                var parsed = await ParseOrSkipAsync(logligId, d.DisciplineId, missing, ct);
                asked++;
                if (parsed != null)
                {
                    swims.AddRange(ParseIndividual(SplitSourceDiscipline.From(d), parsed));
                }

                if (!askAll && asked == ProbeDisciplines && swims.Count == 0)
                {
                    noSplits = true;
                    break;
                }
            }

            swimsMessage = individual.Count == 0
                ? "личных дисциплин длиннее 50 м нет"
                : noSplits
                    ? $"промежуточных нет: первые {ProbeDisciplines} личные дисциплины длиннее 50 м без отрезков — "
                      + $"остальные {individual.Count - ProbeDisciplines} личных и {relays.Count} эстафетных не запрашивались"
                    : $"личных дисциплин {individual.Count}, пловцов {swims.Count}";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Личные промежуточные loglig {LogligId} не прочитаны", logligId);
            swims.Clear();
            swimsMessage = $"личные промежуточные не прочитаны: {ex.Message}";
            incomplete = true;
        }

        // Эстафеты — «всё или ничего»: сбой сети здесь бросает, как и раньше.
        var teams = new List<SplitSourceTeam>();
        foreach (var d in noSplits ? [] : relays)
        {
            var parsed = await ParseOrSkipAsync(logligId, d.DisciplineId, missing, ct);
            if (parsed == null) continue;
            teams.AddRange(ParseRelay(SplitSourceDiscipline.From(d), parsed));
        }

        // Чемпионат спрошен целиком и пуст — говорим прямо: это не «остановились рано».
        if (askAll && !incomplete && teams.Count == 0 && swims.Count == 0)
            swimsMessage = $"чемпионат, спрошены все дисциплины ({individual.Count} личных, {relays.Count} эстафетных): "
                           + "промежуточные не найдены";

        var missingMessage = missing.Count == 0
            ? ""
            : $"; без PDF промежуточных у loglig (пропущены): {string.Join(", ", missing.Order())}";
        return new SplitSource(teams, swims,
            $"источник loglig {logligId}: эстафетных дисциплин {relays.Count}, команд {teams.Count}; "
            + $"{swimsMessage}{missingMessage}") { Incomplete = incomplete };
    }

    /// <summary>Разбор PDF личной дисциплины — общий для <see cref="FetchAsync"/> и порций.</summary>
    private static List<SplitSourceSwim> ParseIndividual(SplitSourceDiscipline d, Stream pdf)
    {
        var gender = LogligRelaySplitProvider.RelayGender(d.Category, d.Gender);
        return LogligIndividualSplitParser.Parse(pdf)
            .Select(s => new SplitSourceSwim(d.StyleName, d.Distance, gender, s.Time, s.BirthYear, s.Laps)).ToList();
    }

    /// <summary>Разбор PDF эстафетной дисциплины — общий для <see cref="FetchAsync"/> и порций.</summary>
    private static List<SplitSourceTeam> ParseRelay(SplitSourceDiscipline d, Stream pdf)
    {
        var style = LogligRelaySplitProvider.ParserStyleOf(d.StyleName);
        return LogligRelaySplitParser.Parse(pdf)
            .Select(t => new SplitSourceTeam(style, d.Distance, t.Heat, t.Lane, t.Time,
                t.Legs.Select(l => new SplitSourceLeg(l.Order, l.BirthYear, l.SplitTime)).ToList())).ToList();
    }

    public async Task<IReadOnlyList<SplitSourceDiscipline>> PlanAsync(int logligId, CancellationToken ct = default) =>
        LogligSplitsNightRules.Plan(await _loglig.FetchDisciplineGridAsync(logligId, ct));

    public async Task<SplitSourcePortion> FetchPortionAsync(
        int logligId, IReadOnlyList<SplitSourceDiscipline> disciplines, int max, CancellationToken ct = default)
    {
        var read = new List<int>();
        var missing = new List<int>();
        var swims = new List<SplitSourceSwim>();
        var teams = new List<SplitSourceTeam>();
        var stopped = false;
        string? error = null;
        foreach (var d in disciplines.Take(Math.Max(0, max)))
        {
            try
            {
                using var parsed = await ParseOrSkipAsync(logligId, d.DisciplineId, missing, ct);
                if (parsed is not null)
                {
                    if (d.IsRelay) teams.AddRange(ParseRelay(d, parsed));
                    else swims.AddRange(ParseIndividual(d, parsed));
                }
                read.Add(d.DisciplineId);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                // Отказ потолка / 429 — стоп ночи; прочее (сеть, разбор) — тоже стоп порции, дисциплина остаётся в плане.
                if (Loglig2053Stop.Requested || ex is HttpRequestException { StatusCode: System.Net.HttpStatusCode.TooManyRequests })
                    stopped = true;
                else
                {
                    _logger.LogWarning(ex, "loglig {LogligId}: дисциплина {DisciplineId} не прочиталась", logligId, d.DisciplineId);
                    error = $"дисциплина {d.DisciplineId}: {ex.Message}";
                }
                break;
            }
        }

        var source = new SplitSource(teams, swims,
            $"порция loglig {logligId}: дисциплин {read.Count}, команд {teams.Count}, пловцов {swims.Count}"
            + (missing.Count > 0 ? $", без PDF {missing.Count}" : ""));
        return new SplitSourcePortion(source, read, missing, stopped) { Error = error };
    }

    /// <summary>
    /// PDF промежуточных дисциплины; null — у loglig его нет (<see cref="LogligSplitPdfMissingException"/>),
    /// номер дисциплины уходит в <paramref name="missing"/>. Пропуск — не «полдоклейки»: этой
    /// дисциплине доклеивать нечего и повтор ничего не даст. Сеть и разбор по-прежнему бросают.
    /// </summary>
    private async Task<MemoryStream?> ParseOrSkipAsync(
        int logligId, int disciplineId, List<int> missing, CancellationToken ct)
    {
        try
        {
            var pdf = await _loglig.FetchDisciplineSplitPdfAsync(logligId, disciplineId, ct);
            return new MemoryStream(pdf);
        }
        catch (LogligSplitPdfMissingException ex)
        {
            _logger.LogWarning("loglig {LogligId}: промежуточных дисциплины {DisciplineId} нет — пропущена",
                logligId, ex.DisciplineId);
            missing.Add(disciplineId);
            return null;
        }
    }
}
