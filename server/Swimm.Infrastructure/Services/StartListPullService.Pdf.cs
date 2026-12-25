using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Стартовый протокол из PDF общего листа дня («SL»), загруженного руками (09.12.2026: страницы
/// <c>loglig.com:2053</c> отвечают нашему клиенту 429, а браузеру — 200). Сеть не трогаем: файл уже
/// разобран <c>IStartListPdfParser</c>, дальше — те же фазы B и C, что у забора со страниц.
///
/// Чего в PDF нет и как без этого обходимся:
/// <list type="bullet">
/// <item><b>id заплыва loglig</b> (ключ заявки <c>OrgDisciplineId</c>) — берём из прошлого забора по
///   номеру события. Не было забора — временный отрицательный <see cref="ProvisionalDisciplineId"/>;
///   первый удачный забор со страниц такие заявки убирает и кладёт настоящие.</item>
/// <item><b>loglig-id пловца</b> — пловец ищется по имени и году (<c>LogligSwimmerNameResolver</c>),
///   как у строки протокола без ссылки. Не нашёлся — заводится новичок (решение В5).</item>
/// <item><b>эстафеты</b> — не грузим: строки там — команды, а не пловцы.</item>
/// </list>
/// </summary>
public sealed partial class StartListPullService
{
    /// <summary>Номер события в листе — меньше этого (у loglig их десятки, до двух сотен на многодневке).</summary>
    private const int MaxEventNumber = 1000;

    /// <summary>
    /// Временный номер заплыва для заявки из PDF без прошлого забора. Уникальный индекс заявок не
    /// включает соревнование, поэтому номер несёт и его: −(compID·1000 + № события).
    /// </summary>
    internal static int ProvisionalDisciplineId(int orgCompId, int eventNumber) =>
        -(orgCompId * MaxEventNumber + eventNumber);

    public async Task<StartListPullReport> ImportSheetPdfAsync(
        int orgCompId, LogligStartListPdfDto sheet, CancellationToken ct = default)
    {
        var discovered = await _db.DiscoveredCompetitions.FirstOrDefaultAsync(d => d.OrgCompId == orgCompId, ct);
        if (discovered is null)
            return await FinishAsync(Fail(orgCompId, null,
                $"Соревнование {orgCompId} не значится во «Входящих» — сначала синхронизируйте список."), ct);

        // Чужой файл — частая ошибка при ручной загрузке. Дата листа обязана лежать в днях соревнования.
        var firstDay = DateOnly.FromDateTime(discovered.DateStart);
        var lastDay = DateOnly.FromDateTime(discovered.DateEnd).AddDays(ExtraDaysAfterEnd);
        var sheetDay = sheet.Day ?? firstDay;
        string? dayNote = null;
        // Общий лист многодневки: у первого события бывает дата-опечатка (16718: март вместо февраля у трёх
        // событий) — файл свой, если хоть одно событие лежит в днях соревнования.
        var anyEventInRange = sheet.Events.Any(e => e.Day is DateOnly d && d >= firstDay && d <= lastDay);
        if (sheet.Day is DateOnly day && (day < firstDay || day > lastDay) && !anyEventInRange)
        {
            // Дата программы у loglig бывает не та, что у федерации: compID 16929 «גביע קרן טנדלר - 10/12/2026»
            // у loglig стоит на 09.12 (09.12.2026). Название в листе то же, старт однодневный — верим федерации:
            // день — её, время заплывов — из файла. Название другое — файл чужой.
            var singleDay = discovered.DateStart.Date == discovered.DateEnd.Date;
            if (!singleDay || !SameCompetitionName(sheet.CompetitionName, discovered.Name))
                return await FinishAsync(Fail(orgCompId, discovered.LogligId,
                    $"Лист за {day:dd.MM.yyyy}" +
                    (sheet.CompetitionName.Length > 0 ? $" («{sheet.CompetitionName}»)" : string.Empty) +
                    $", а соревнование «{discovered.Name}» идёт " +
                    (singleDay ? $"{firstDay:dd.MM.yyyy}" : $"{discovered.DateStart:dd.MM.yyyy}–{discovered.DateEnd:dd.MM.yyyy}") +
                    " — это файл другого соревнования?"), ct);

            sheetDay = firstDay;
            dayNote = $"у loglig лист датирован {day:dd.MM.yyyy}, взята дата федерации {firstDay:dd.MM.yyyy}";
        }

        var tooBig = sheet.Events.FirstOrDefault(e => e.EventNumber is <= 0 or >= MaxEventNumber);
        if (tooBig is not null)
            return await FinishAsync(Fail(orgCompId, discovered.LogligId,
                $"Номер события {tooBig.EventNumber} вне 1–{MaxEventNumber - 1} — файл разобрался неверно."), ct);

        var known = await KnownDisciplinesAsync(orgCompId, ct);

        var raw = new List<(LogligDisciplineGridRowDto Event, LogligStartListRowDto Row)>();
        var scope = new List<int>();
        if (sheetDay < firstDay || sheetDay > lastDay) sheetDay = firstDay;
        var relays = SheetRows(orgCompId, sheet, sheetDay, firstDay, lastDay, known, raw, scope);

        if (raw.Count == 0)
            return await FinishAsync(Empty(orgCompId, discovered.LogligId,
                $"В листе {sheet.Events.Count} событий, но ни одной личной заявки" +
                (relays > 0 ? $" (эстафет {relays} — их из PDF не грузим)." : ".")), ct);

        var applied = await ApplyAsync(raw, discovered, scope, dropProvisional: false, ct);

        _logger.LogInformation(
            "Стартовый протокол {OrgCompId}: загружен из PDF «SL» за {Day} — событий {Events}, строк {Rows}, " +
            "временных номеров заплыва {Provisional}, эстафет пропущено {Relays}",
            orgCompId, sheetDay, scope.Count, applied.Drafts, scope.Count(id => id < 0), relays);

        var note = $"Из PDF «SL» за {sheetDay:dd.MM.yyyy}, загружен вручную" +
                   (dayNote is null ? string.Empty : $"; {dayNote}") +
                   (relays > 0 ? $"; эстафет {relays} — из PDF не грузим" : string.Empty) + ".";
        return await FinishAsync(new StartListPullReport(
            orgCompId, discovered.LogligId, StartListPullStatus.Ok, note,
            scope.Count, scope.Count, applied.Drafts,
            applied.Added, applied.Moved, applied.Removed, applied.Matched,
            applied.SwimmersCreated, applied.SwimmersStamped, applied.ClubsUnmatched,
            applied.PulledAt), ct);
    }

    /// <summary>
    /// Личные заявки листа → сырые строки фаз B и C. Номер заплыва — из прошлого забора по номеру события,
    /// иначе временный; время события — первый заплыв (программы дня с временем события в PDF нет).
    /// День события — из самого листа (<c>LogligStartListPdfEventDto.Day</c>): общий лист многодневки несёт все
    /// дни. Дня нет или он вне дней соревнования (опечатка loglig) — день предыдущего события: файл идёт по
    /// порядку программы; у первого — <paramref name="sheetDay"/>.
    /// Возвращает, сколько эстафет пропущено.
    /// </summary>
    private static int SheetRows(
        int orgCompId, LogligStartListPdfDto sheet, DateOnly sheetDay, DateOnly firstDay, DateOnly lastDay,
        IReadOnlyDictionary<int, int> known,
        List<(LogligDisciplineGridRowDto Event, LogligStartListRowDto Row)> raw, List<int> scope)
    {
        var relays = 0;
        var day = sheetDay;
        foreach (var ev in sheet.Events)
        {
            // До пропуска эстафет: день эстафеты наследуют следующие за ней события с опечаткой.
            if (ev.Day is DateOnly d && d >= firstDay && d <= lastDay) day = d;
            if (ev.IsRelay) { relays++; continue; }

            var disciplineId = known.GetValueOrDefault(ev.EventNumber, ProvisionalDisciplineId(orgCompId, ev.EventNumber));
            scope.Add(disciplineId);

            var firstHeat = ev.Rows
                .Select(r => ParseHeatTime(r.HeatStartAt))
                .Where(t => t is not null)
                .Min();
            DateTime? startAt = firstHeat is TimeOnly t ? day.ToDateTime(t) : null;

            var grid = new LogligDisciplineGridRowDto(
                disciplineId, ev.EventNumber, ev.DisciplineRaw, ev.Category, ev.StyleName, ev.Distance,
                ev.Gender, ev.AgeBand, IsRelay: false, MinTime: null, startAt, Registered: 0, Participants: 0, Day: day);
            foreach (var row in ev.Rows) raw.Add((grid, row));
        }
        return relays;
    }

    /// <summary>
    /// Забор фонового обхода из самого листа (решение Влада 09.12.2026): посев
    /// изменился — заявки из уже скачанных листов дней, страницы заплывов не спрашиваются. Тот же путь, что
    /// ручная загрузка PDF: пловец по имени и году, заплыв по номеру события, эстафеты не грузим. День —
    /// из самого листа, у каждого события свой (<see cref="SheetRows"/>). Лист не разобрался — забор ошибкой, повтор по расписанию.
    /// </summary>
    private async Task<StartListPullReport> ImportFetchedSheetsAsync(
        DiscoveredCompetition discovered, int logligId, int gridEvents,
        IReadOnlyList<LogligStartListSheetDto> sheets, string hash, CancellationToken ct)
    {
        var orgCompId = discovered.OrgCompId;
        var firstDay = DateOnly.FromDateTime(discovered.DateStart);
        var lastDay = DateOnly.FromDateTime(discovered.DateEnd).AddDays(ExtraDaysAfterEnd);
        var known = await KnownDisciplinesAsync(orgCompId, ct);
        var raw = new List<(LogligDisciplineGridRowDto Event, LogligStartListRowDto Row)>();
        var scope = new List<int>();
        var relays = 0;
        foreach (var day in sheets.Where(x => !x.Empty && x.Pdf is { Length: > 0 }))
        {
            LogligStartListPdfDto parsed;
            try
            {
                parsed = _sheetParser!.Parse(day.Pdf!);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Стартовый протокол {OrgCompId}: лист «SL» за {Day} не разобрался", orgCompId, day.Day);
                return await FinishAsync(Fail(orgCompId, logligId, $"Лист «SL» за {day.Day:dd.MM.yyyy} не разобрался: {ex.Message}")
                    with { Events = gridEvents, Sheet = StartListSheetOutcome.Changed }, ct);
            }
            var tooBig = parsed.Events.FirstOrDefault(e => e.EventNumber is <= 0 or >= MaxEventNumber);
            if (tooBig is not null)
                return await FinishAsync(Fail(orgCompId, logligId,
                    $"Лист «SL» за {day.Day:dd.MM.yyyy}: номер события {tooBig.EventNumber} вне 1–{MaxEventNumber - 1} — файл разобрался неверно.")
                    with { Events = gridEvents, Sheet = StartListSheetOutcome.Changed }, ct);
            relays += SheetRows(orgCompId, parsed, day.Day, firstDay, lastDay, known, raw, scope);
        }

        if (raw.Count == 0)
            return await FinishAsync(Empty(orgCompId, logligId,
                $"One SL: в листах ни одной личной заявки" + (relays > 0 ? $" (эстафет {relays} — из листа не грузим)." : "."))
                with { Events = gridEvents, Sheet = StartListSheetOutcome.Changed }, ct);

        var applied = await ApplyAsync(raw, discovered, scope, dropProvisional: false, ct);
        _logger.LogInformation(
            "Стартовый протокол {OrgCompId}: One SL — событий {Events}, строк {Rows}, временных номеров заплыва {Provisional}, эстафет пропущено {Relays}",
            orgCompId, scope.Count, applied.Drafts, scope.Count(id => id < 0), relays);

        var note = "One SL: заявки из общего листа, страницы заплывов не спрашивали" +
                   (relays > 0 ? $"; эстафет {relays} — из листа не грузим" : string.Empty) + ".";
        return await FinishAsync(new StartListPullReport(
            orgCompId, logligId, StartListPullStatus.Ok, note,
            gridEvents, 0, applied.Drafts,
            applied.Added, applied.Moved, applied.Removed, applied.Matched,
            applied.SwimmersCreated, applied.SwimmersStamped, applied.ClubsUnmatched,
            applied.PulledAt, hash, StartListSheetOutcome.Changed), ct);
    }

    /// <summary>
    /// То же ли соревнование: названия без дат и знаков совпадают или одно содержит другое.
    /// «גביע קרן טנדלר - 10/12/2026» во «Входящих» и в листе — одно и то же, сколько бы дат ни дописали.
    /// </summary>
    internal static bool SameCompetitionName(string fromSheet, string fromFederation)
    {
        var a = NameCore(fromSheet);
        var b = NameCore(fromFederation);
        return a.Length >= 4 && b.Length >= 4 && (a == b || a.Contains(b, StringComparison.Ordinal) || b.Contains(a, StringComparison.Ordinal));
    }

    private static string NameCore(string name) =>
        new(System.Text.RegularExpressions.Regex.Replace(name, @"\d{1,2}/\d{1,2}/\d{4}", " ")
            .Where(char.IsLetterOrDigit).ToArray());

    /// <summary>
    /// Номер события → id заплыва loglig из прошлых заявок этого соревнования. Настоящий id важнее
    /// временного: у события, где лежат оба, берём положительный.
    /// </summary>
    private async Task<Dictionary<int, int>> KnownDisciplinesAsync(int orgCompId, CancellationToken ct)
    {
        var pairs = await _db.CompetitionEntries.AsNoTracking()
            .Where(e => e.OrgCompId == orgCompId && e.OrgEventNumber != null)
            .Select(e => new { Number = e.OrgEventNumber!.Value, e.OrgDisciplineId })
            .Distinct()
            .ToListAsync(ct);

        return pairs
            .GroupBy(p => p.Number)
            .ToDictionary(g => g.Key, g => g.Max(p => p.OrgDisciplineId));
    }
}
