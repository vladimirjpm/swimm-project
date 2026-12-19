using System.Diagnostics;
using System.Net;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;

namespace Swimm.Infrastructure.Services;

/// <summary>Прочитанное со страниц дисциплин loglig — сырьё сопоставления Р122.</summary>
/// <param name="ReadIds">Дисциплины, страница которых прочиталась (эстафеты тоже — их просто нечем сводить).</param>
/// <param name="NotReachedIds">Дисциплины, до которых чтение не дошло: истёк бюджет времени, кончился лимит запросов, стоп.</param>
/// <param name="Stop">Причина стопа (отказ потолка / 429) — только у ночного чтения; null — не останавливались.</param>
internal sealed record LogligRowPlayerPagesRead(
    List<RowPlayerFromSource> Source, Dictionary<int, (string Name, int? Year)> Players,
    int Events, int Requests, int SourceRows, int NoLink, List<int> Unreadable, int NotReached, TimeSpan Elapsed,
    List<int> ReadIds, List<int> NotReachedIds, string? Stop);

/// <summary>
/// Чтение страниц дисциплин loglig для шага «игрок loglig у строки» (Р122) — общее у полного прогона
/// (<see cref="LogligRowPlayerService.StampAsync"/>, CLI и ручные кнопки) и ночного по плану (этап 2б, П2).
/// Сбой или таймаут ОДНОЙ страницы — «дисциплина не прочитана», чтение идёт дальше; отмена нашего токена — наружу.
/// Ночное чтение (<c>maxRequests</c> задан) дополнительно держит лимит запросов и останавливается на первом отказе
/// потолка / 429; полное — как раньше: отказ = «не прочитана».
/// </summary>
internal sealed class LogligRowPlayerPages(ICompetitionDiscoveryProvider provider, ILogger logger)
{
    /// <param name="eventIds">Дисциплины к чтению, порядок программы.</param>
    /// <param name="requestsBefore">Запросов уже сделано (список дисциплин у полного прогона).</param>
    /// <param name="readBudget">Сколько времени читать; null — без ограничения.</param>
    /// <param name="maxRequests">Ночь: сколько запросов можно сделать здесь; null — без лимита и без стопа.</param>
    public async Task<LogligRowPlayerPagesRead> ReadAsync(IReadOnlyList<int> eventIds, int requestsBefore,
        string singleDayDate, TimeSpan? readBudget, int? maxRequests, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        var night = maxRequests is not null;
        var requests = requestsBefore;
        var spent = 0;
        var source = new List<RowPlayerFromSource>();
        var players = new Dictionary<int, (string Name, int? Year)>();
        var unreadable = new List<int>();
        var readIds = new List<int>();
        var notReachedIds = new List<int>();
        int events = 0, sourceRows = 0, noLink = 0;
        string? stop = null;
        // Полная страница — запасной источник ссылок. Если и она в первый раз вернула ноль
        // ссылок, вёрстка сменилась у обеих — больше в этом прогоне её не дёргаем.
        var fullPageHelps = true;

        for (var i = 0; i < eventIds.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if ((readBudget is { } budget && clock.Elapsed > budget) || (night && spent >= maxRequests) || stop is not null)
            {
                notReachedIds.AddRange(eventIds.Skip(i));
                break;
            }

            var eventId = eventIds[i];
            LogligEventResultsDto ev;
            try
            {
                requests++;
                spent++;
                ev = await provider.FetchEventResultsAsync(eventId, ct);
                if (fullPageHelps && !ev.IsRelay && ev.Rows.Count > 0 && ev.Rows.All(r => r.PlayerId is null))
                {
                    // Ночью запасной запрос — тоже в лимите: нет места — страница остаётся в плане до следующей ночи.
                    if (night && spent >= maxRequests)
                    {
                        notReachedIds.AddRange(eventIds.Skip(i));
                        break;
                    }
                    requests++;
                    spent++;
                    var full = await provider.FetchEventResultsFullPageAsync(eventId, ct);
                    if (full.Rows.Any(r => r.PlayerId is not null)) ev = full;
                    else fullPageHelps = false;
                }
            }
            catch (HttpRequestException ex) when (night && ex.StatusCode == HttpStatusCode.TooManyRequests)
            {
                // Ночь: отказ потолка / 429 — стоп; эта и следующие страницы остаются в плане.
                stop = ex.Message;
                notReachedIds.AddRange(eventIds.Skip(i));
                break;
            }
            // Таймаут HttpClient — TaskCanceledException при НЕотменённом нашем токене.
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException
                                       || (ex is OperationCanceledException && !ct.IsCancellationRequested))
            {
                logger.LogWarning("loglig дисциплина {EventId} не прочитана: {Error}", eventId, ex.Message);
                unreadable.Add(eventId);
                continue;
            }
            readIds.Add(eventId);
            if (ev.IsRelay) continue;

            events++;
            Collect(ev, singleDayDate, source, players, ref sourceRows, ref noLink);
        }

        return new LogligRowPlayerPagesRead(source, players, events, requests, sourceRows, noLink, unreadable,
            notReachedIds.Count, clock.Elapsed, readIds, notReachedIds, stop);
    }

    /// <summary>Строки одной личной дисциплины → сырьё сопоставления.</summary>
    private static void Collect(LogligEventResultsDto ev, string singleDayDate, List<RowPlayerFromSource> source,
        Dictionary<int, (string Name, int? Year)> players, ref int sourceRows, ref int noLink)
    {
        var date = ev.Date.Length > 0 ? ev.Date : singleDayDate;
        foreach (var r in ev.Rows)
        {
            sourceRows++;
            if (r.PlayerId is not int playerId) { noLink++; continue; }
            players[playerId] = (r.FullName, r.BirthYear);
            // «00:00.00» страница печатает, когда времени нет.
            int? timeMs = SwimTime.ParseToMs(r.Time) is int ms and > 0 ? ms : null;
            source.Add(new RowPlayerFromSource(
                date, ev.StyleName, ev.Distance, LogligPlaceMatcher.SectionGender(r.Category, ev.Gender),
                r.Heat, r.Lane, timeMs, playerId));
        }
    }

    /// <summary>Страницы, прочитанные не нами (папка «Входящих»): то же сырьё, ноль запросов.</summary>
    public static LogligRowPlayerPagesRead FromSupplied(IReadOnlyList<LogligSuppliedPage> pages, string singleDayDate)
    {
        var source = new List<RowPlayerFromSource>();
        var players = new Dictionary<int, (string Name, int? Year)>();
        int events = 0, sourceRows = 0, noLink = 0;
        foreach (var p in pages)
        {
            if (p.Page.IsRelay) continue;
            events++;
            Collect(p.Page, singleDayDate, source, players, ref sourceRows, ref noLink);
        }
        return new LogligRowPlayerPagesRead(source, players, events, 0, sourceRows, noLink, [], 0, TimeSpan.Zero,
            pages.Select(p => p.EventId).ToList(), [], null);
    }
}
