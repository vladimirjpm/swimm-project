using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// «Сколько рекордов побьёт файл» для превью импорта (docs/data-integrity.md §12, Б2).
///
/// Считает ТЕМ ЖЕ детектором, что и карточка «New records» соревнования
/// (<see cref="CompetitionRecordsDetector"/>) — иначе превью обещало бы одно, а страница
/// соревнования показывала другое, и доверия к предупреждению не было бы. Разница только
/// во входе: строки берутся из разобранного файла, а не из БД.
/// </summary>
public class ImportRecordPreviewService(SwimmDbContext db, ISettingsService? settings = null)
    : IImportRecordPreviewService
{
    /// <summary>Больше не показываем: человеку нужен сигнал, а не простыня.</summary>
    private const int MaxRows = 20;

    public async Task<ImportRecordPreviewDto> AnalyzeAsync(
        string resultsJson, CancellationToken ct = default, string? poolType = null)
    {
        try
        {
            // Выбранная площадка — открытая вода: бассейновые рекорды ни при чём, как и у файла,
            // названного открытой водой.
            if (WaterKinds.IsOpenWaterCourse(poolType))
                return new ImportRecordPreviewDto { Note = OpenWaterNote };

            var chosenPool = NormalizePool(poolType);
            var rows = ParseRows(resultsJson, out var relayMembers, out var openWaterSkipped);
            // Бассейн предложен превью (регламент / справочник) — он сильнее умолчания парсера.
            if (chosenPool.Length > 0)
                rows = rows.Select(r => r with { PoolType = chosenPool }).ToList();
            var countedPool = chosenPool.Length > 0 ? chosenPool : rows.FirstOrDefault()?.PoolType;
            // Открытая вода с бассейновыми рекордами не сверяется: говорим это строкой, а не
            // молчаливым «0 рекордов» (которое читается как «проверили — чисто»).
            if (rows.Count == 0 && openWaterSkipped > 0)
                return new ImportRecordPreviewDto { Note = OpenWaterNote };
            if (rows.Count == 0)
                return new ImportRecordPreviewDto { Error = "В файле нет личных заплывов с временем" };

            // Рекорды только Израиля: файлы, которые мы затягиваем, — израильские протоколы.
            // Мировые рекорды в этой проверке не нужны, а лишняя ось дала бы ложные срабатывания.
            var records = await db.Records.AsNoTracking()
                .Where(r => r.RegionType == "country" && r.RegionCode == "ISR")
                .ToListAsync(ct);

            if (records.Count == 0)
                return new ImportRecordPreviewDto { Error = "Справочник рекордов пуст — сверять не с чем" };

            // Та же ось, что и на карточке соревнования: превью обязано обещать ровно то,
            // что потом покажет страница (настройка RecordAgeAxis).
            // Записи на заплыв — как в карточке New records (RecordsPerSwim): личный — по одной на
            // класс, эстафета — одна старшего класса (лестница Р130 иначе дала бы пять возрастных).
            var beaten = CompetitionRecordsDetector.RecordsPerSwim(CompetitionRecordsDetector.DetectBest(
                records, rows, RecordAgeAxisSetting.From(settings)));

            return new ImportRecordPreviewDto
            {
                PoolType = countedPool,
                PoolAssumed = chosenPool.Length == 0,
                Count = beaten.Count,
                Swims = beaten.Select(b => b.Row.ResultId).Distinct().Count(),
                Rows = beaten.Take(MaxRows).Select(b => new ImportRecordPreviewRow
                {
                    // ResultId кандидата на превью — это порядковый номер строки в файле
                    // (Id в БД ещё нет), см. ParseRows. Он же адрес для галочки «сомнительный».
                    RowIndex = (int)b.Row.ResultId,
                    Kind = CompetitionRecordsDetector.Kind(b.Rec),
                    SwimmerName = $"{b.Row.FirstName} {b.Row.LastName}".Trim(),
                    Club = b.Row.Club,
                    StyleName = b.Row.StyleName,
                    Distance = b.Row.Distance,
                    Gender = b.Row.Gender,
                    Time = b.Row.TimeOriginal,
                    RecordTime = b.Rec.Time,
                    RecordHolder = b.Rec.HolderName ?? "",
                    BirthYear = b.Row.BirthYear,
                    PoolType = b.Row.PoolType,
                    IsRelay = b.Row.IsRelay,
                    TeamName = b.Row.IsRelay ? b.Row.TeamName : null,
                    RelayMembers = b.Row.IsRelay ? relayMembers.GetValueOrDefault((int)b.Row.ResultId) : null
                }).ToList()
            };
        }
        catch (Exception ex)
        {
            // Прибор не имеет права сорвать превью импорта.
            return new ImportRecordPreviewDto { Error = $"{ex.GetType().Name}: {ex.Message}" };
        }
    }

    /// <summary>
    /// JSON парсера → строки-кандидаты детектора. Эстафеты и незачтённые заплывы отброшены:
    /// у эстафет маппинг стилей неоднозначен (см. RecordCandidateRow), а DQ/DNS рекордов не бьют.
    /// </summary>
    /// <param name="relayMembers">Состав эстафет по номеру строки — для подписи в превью.</param>
    private static List<RecordCandidateRow> ParseRows(
        string resultsJson, out Dictionary<int, string> relayMembers, out int openWaterSkipped)
    {
        openWaterSkipped = 0;
        var items = JsonImportService.DeserializeResultItems(resultsJson);
        var rows = new List<RecordCandidateRow>();
        relayMembers = new Dictionary<int, string>();

        foreach (var (item, index) in items.Select((x, i) => (x, i)))
        {
            if (item.TimeFail == true) continue;
            // Парсер «немой»: бассейн у него условность («25m»), площадку решает импорт — по
            // названию дня (WaterKinds.IsOpenWaterName), тем же правилом, что предложит превью.
            if (WaterKinds.IsOpenWaterName(item.Competition) || WaterKinds.IsOpenWaterCourse(item.PoolType))
            {
                openWaterSkipped++;
                continue;
            }
            var isRelay = item.IsRelay == true;

            var ms = CompetitionRecordsDetector.ParseTimeToMs(item.Time);
            if (ms is null) continue;

            var gender = (item.EventStyleGender ?? "").Trim().ToLowerInvariant();
            // Личный заплыв — только male/female; эстафета — ещё и mixed (Э4б). «none» — пол
            // неизвестен: сверять не с чем. Смешанную по СОСТАВУ импорт выведет позже, по
            // карточкам из базы, — превью файла её пока не видит (честно недосчитает).
            if (gender is not ("male" or "female") && !(isRelay && gender == "mixed")) continue;

            var style = (item.EventStyleName ?? "").Trim();
            var distance = (item.EventStyleLen ?? "").Trim();
            if (style.Length == 0 || distance.Length == 0) continue;

            if (isRelay)
            {
                var legs = item.RelaySwimmers?
                    .OrderBy(l => l.Order)
                    .Select(l => $"{l.FirstName} {l.LastName}".Trim())
                    .Where(n => n.Length > 0)
                    .ToList();
                var members = legs is { Count: > 0 } ? string.Join(", ", legs) : item.RelaySwimmersName?.Trim();
                if (!string.IsNullOrEmpty(members)) relayMembers[index] = members;
            }

            rows.Add(new RecordCandidateRow(
                // Id у строк файла ещё нет — превью не ссылается на результаты, хватает порядкового.
                ResultId: index,
                SwimmerId: 0,
                FirstName: item.FirstName ?? "",
                LastName: item.LastName ?? "",
                Club: item.Club ?? "",
                StyleName: style,
                Distance: distance,
                Gender: gender,
                PoolType: NormalizePool(item.PoolType),
                BirthYear: item.BirthYear,
                CompetitionDate: ParseDate(item.Date),
                TimeMilliseconds: ms.Value,
                TimeOriginal: item.Time ?? "",
                DayNumber: null,
                IsMasters: item.IsMasters == true,
                AgeGroup: item.AgeGroup ?? "",
                IsRelay: isRelay,
                MemberBirthYears: isRelay
                    ? item.RelaySwimmers?.Select(l => l.BirthYear ?? 0).ToList()
                    : null,
                TeamName: isRelay ? item.RelayTeamName : null));
        }

        return rows;
    }

    /// <summary>Текст для превью: файл открытой воды, рекорды не сверялись.</summary>
    public const string OpenWaterNote =
        "открытая вода (по названию) — с бассейновым справочником рекордов не сверяем";

    /// <summary>«25» → «25m»: в Records бассейн хранится с суффиксом.</summary>
    private static string NormalizePool(string? poolType)
    {
        var p = (poolType ?? "").Trim().ToLowerInvariant();
        return p is "25" or "50" ? p + "m" : p;
    }

    /// <summary>
    /// dd/MM/yyyy из протокола. Дата важна целиком, а не только год: детектор считает возраст
    /// В СЕЗОНЕ (SeasonMath.AgeInSeason), а сезон определяется месяцем — октябрьский старт уже
    /// принадлежит новому сезону и даёт возраст на год больше, чем «год заплыва − год рождения».
    /// Мусор → UtcNow, тогда возраст просто не совпадёт ни с одной ступенью и строка выпадет
    /// из age-оси (open-ось при этом продолжит работать).
    /// </summary>
    private static DateTime ParseDate(string? date) =>
        DateTime.TryParseExact(date, "dd/MM/yyyy", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var d) ? d : DateTime.UtcNow;
}
