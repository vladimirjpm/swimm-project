using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Application.Sources;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.Sources;

/// <summary>
/// Заполнение полных дат рождения (Р147): протокол со склада читается той же читалкой, что и при вносе, и
/// строка с датой ищет СВОЙ результат в базе — день, дистанция, стиль, время, год рождения, имя. Дата
/// достаётся карточке результата, а не «пловцу с таким именем»: тёзки уже разведены по карточкам.
/// </summary>
public sealed class BirthDateBackfillService(
    SwimmDbContext db, ISourceDocumentStore store, ISourceProtocolReader reader) : IBirthDateBackfillService
{
    private sealed record Row(int SwimmerId, string Name, int Year);

    public async Task<BirthDateBackfillReport> RunAsync(bool apply, CancellationToken ct = default)
    {
        var docs = await db.Set<SourceDocument>().AsNoTracking()
            .Where(d => d.ImportStatus == SourceImportStatuses.Imported && d.BlobPath != null)
            .Join(db.Set<SourceCompetition>().AsNoTracking(), d => d.SourceCompetitionId, c => c.Id,
                (d, c) => new { d.BlobPath, c.SourceKey, c.ExternalKey, c.Title, c.Country, c.DateStart })
            .OrderBy(x => x.ExternalKey)
            .ToListAsync(ct);

        var lines = new List<string>();
        var dates = new Dictionary<int, HashSet<DateOnly>>();
        var seen = new Dictionary<(int SwimmerId, DateOnly Date), HashSet<string>>();   // где напечатана — для разбора
        foreach (var doc in docs)
        {
            var read = reader.Read(await store.ReadAsync(doc.BlobPath!, ct),
                new SourceProtocolRequest(doc.Title, doc.Country, doc.DateStart, doc.SourceKey, doc.ExternalKey));
            if (read.Json is null) { lines.Add($"{doc.ExternalKey}: не прочитан — {read.Refusal}"); continue; }

            var printed = JsonSerializer.Deserialize<List<ResultJsonItem>>(read.Json)!
                .Where(i => i.BirthDate is not null && i.IsRelay != true).ToList();
            if (printed.Count == 0) { lines.Add($"{doc.ExternalKey}: полных дат нет"); continue; }

            var stored = (await db.Results.AsNoTracking()
                    .Where(r => r.RelayId == null && r.Competition.SourceKey == doc.SourceKey
                                && r.Competition.SourceExternalKey == doc.ExternalKey)
                    .Select(r => new
                    {
                        r.Competition.Date, r.Distance, Style = r.Style.Name, r.TimeOriginal, r.SwimmerId,
                        r.Swimmer.LastName, r.Swimmer.FirstName, r.Swimmer.BirthYear
                    })
                    .ToListAsync(ct))
                .ToLookup(r => Key(r.Date, r.Distance, r.Style, r.TimeOriginal, r.BirthYear),
                    r => new Row(r.SwimmerId, Name(r.LastName, r.FirstName), r.BirthYear));

            var found = 0;
            foreach (var item in printed)
            {
                var candidates = stored[Key(item.Date, item.EventStyleLen,
                    JsonImportService.NormalizeStyleName(item.EventStyleName), item.Time, item.BirthYear)].ToList();
                var byName = candidates.Where(c => c.Name == Name(item.LastName, item.FirstName))
                    .Select(c => c.SwimmerId).Distinct().ToList();
                // Имя карточки отличается от напечатанного (склейка «ё/е») — берём, только если заплыв с этим временем один.
                var id = byName.Count == 1 ? byName[0]
                    : byName.Count == 0 && candidates.Count == 1 && !string.IsNullOrEmpty(item.Time) ? candidates[0].SwimmerId
                    : (int?)null;
                if (id is not int swimmerId) continue;
                found++;
                if (!dates.TryGetValue(swimmerId, out var set)) dates[swimmerId] = set = [];
                set.Add(item.BirthDate!.Value);
                if (!seen.TryGetValue((swimmerId, item.BirthDate.Value), out var where)) seen[(swimmerId, item.BirthDate.Value)] = where = [];
                where.Add($"{doc.ExternalKey[(doc.ExternalKey.IndexOf("20", StringComparison.Ordinal) is >= 0 and var at ? at : 0)..]} «{item.Club}»");
            }
            lines.Add($"{doc.ExternalKey}: строк с датой {printed.Count}, найдено в базе {found}");
        }

        // Даты карточек читаем, только когда пишем: пробный прогон работает и до миграции.
        var single = dates.Where(d => d.Value.Count == 1).ToDictionary(d => d.Key, d => d.Value.Single());
        var filled = single.Count;
        var already = 0;
        var conflicting = new List<int>();
        if (apply)
        {
            filled = 0;
            foreach (var chunk in single.Keys.Chunk(1000))
                foreach (var s in await db.Swimmers.Where(s => chunk.Contains(s.Id)).ToListAsync(ct))
                {
                    var date = single[s.Id];
                    if (s.FullBirthDate == date) already++;
                    else if (s.FullBirthDate is not null || s.BirthYear != date.Year) conflicting.Add(s.Id);
                    else { s.FullBirthDate = date; filled++; }
                }
            await db.SaveChangesAsync(ct);
        }

        var ids = dates.Keys.ToHashSet();
        var names = (await db.Swimmers.AsNoTracking().Where(s => ids.Contains(s.Id))
                .Select(s => new { s.Id, s.LastName, s.FirstName, s.BirthYear }).ToListAsync(ct))
            .ToDictionary(s => s.Id, s => (Key: Name(s.LastName, s.FirstName), Label: $"{s.LastName} {s.FirstName} ({s.BirthYear})"));
        return new BirthDateBackfillReport(lines, filled, already,
            dates.Where(d => d.Value.Count > 1).OrderBy(d => d.Key)
                .Select(d => $"#{d.Key} {names[d.Key].Label}, {Difference(d.Value)}: "
                             + string.Join(" ≠ ", d.Value.Select(x => string.Join(", ", seen[(d.Key, x)])))).ToList(),
            conflicting,
            single.GroupBy(d => (names[d.Key].Key, d.Value)).Where(g => g.Count() > 1)
                .Select(g => $"{names[g.First().Key].Label}: {string.Join(", ", g.Select(x => "#" + x.Key).Order())}").ToList());
    }

    /// <summary>Чем отличаются даты — без самих дат: одна цифра скорее опечатка, всё разное — другой человек.</summary>
    private static string Difference(IReadOnlyCollection<DateOnly> dates)
    {
        var (a, b) = (dates.First(), dates.Skip(1).First());
        if (dates.Count > 2) return $"дат {dates.Count}";
        if (a.Day == b.Month && a.Month == b.Day) return "день и месяц переставлены";
        return (a.Day == b.Day, a.Month == b.Month) switch
        {
            (true, _) => "другой только месяц",
            (_, true) => "другой только день",
            _ => "другие день и месяц",
        };
    }

    private static string Key(string? date, string? distance, string? style, string? time, int? year) =>
        string.Join('|', date, distance, style, (time ?? "").Trim(), (year ?? 0).ToString(CultureInfo.InvariantCulture));

    private static string Name(string? last, string? first) => NameKey.Normalize($"{last} {first}").Replace('ё', 'е');
}
