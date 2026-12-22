using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Domain.Entities;

namespace Swimm.Parsing.RecordSources;

/// <summary>
/// Юношеские рекорды РОССИИ (<c>country/RUS/junior</c>) со страницы Всероссийской федерации
/// плавания <c>russwimming.ru/records/junior/</c> (решение Влада 22.12.2026,
/// docs/plans/rus-age-records-handoff.md).
///
/// Страница — обычный HTML: пять вкладок (<see cref="Tabs"/>), строка таблицы — пять ячеек:
/// дисциплина, держатель, результат, место, дата. Рекорд один на всю полосу, поэтому категория
/// <c>junior</c>, а не <c>age</c>: <c>age</c> — по одному возрасту, его читает страница пловца.
///
/// ⚠ Полос на самой странице НЕТ. «Юноши до 18, девушки до 17» — из архива федерации; для
/// смешанных 0-18 — наше объединение полос, как у <see cref="WaJuniorRecordsSourceProvider"/>.
///
/// Имя держателя — как напечатано, «Фамилия Имя» по-русски (Р142). Эстафета «Команда (A, B, C, D)»
/// ложится как у израильских: команда в <c>Club</c>, состав через запятую в <c>HolderName</c>.
///
/// Пропала вкладка или в ней не разобралось ни строки — ошибка: разметка сменилась, и молчаливый
/// пустой список выглядел бы как «рекорды исчезли». Одиночная непонятая строка — предупреждение в лог.
/// </summary>
public partial class RusJuniorRecordsSourceProvider : IRecordSourceProvider
{
    public const string SourceKey = "rus-junior";

    public const string PageUrl = "https://russwimming.ru/records/junior/";
    private const string AllowedHost = "russwimming.ru";

    public const string FemaleBand = "0-17";
    public const string MaleBand = "0-18";
    /// <summary>Полоса смешанной эстафеты — объединение женской и мужской (наше предположение).</summary>
    public const string MixedBand = "0-18";

    /// <summary>
    /// Вкладки страницы. У смешанных бассейн вкладкой не задан — только пометкой
    /// «(бассейн 25 м)» в дисциплине; без пометки — 50 м.
    /// </summary>
    private static readonly (string Id, string Gender, string? Pool)[] Tabs =
    [
        ("women_50", "female", "50m"), ("women_25", "female", "25m"),
        ("men_50", "male", "50m"), ("men_25", "male", "25m"),
        ("mix", "mixed", null),
    ];

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<RusJuniorRecordsSourceProvider> _logger;

    public RusJuniorRecordsSourceProvider(
        IHttpClientFactory httpClientFactory, ILogger<RusJuniorRecordsSourceProvider>? logger = null)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger ?? NullLogger<RusJuniorRecordsSourceProvider>.Instance;
    }

    public string Source => SourceKey;

    public async Task<IReadOnlyList<ParsedRecordDto>> FetchAsync(
        RecordSourceRequest request, CancellationToken ct = default)
    {
        string html;
        if (request.PrimaryStream != null)
        {
            // Ручная загрузка: сохранённая страница целиком, все вкладки в одном файле.
            using var reader = new StreamReader(request.PrimaryStream, Encoding.UTF8, true, 1024, leaveOpen: true);
            html = await reader.ReadToEndAsync(ct);
        }
        else
        {
            var client = _httpClientFactory.CreateClient();
            client.Timeout = TimeSpan.FromSeconds(60);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("SwimmBot/1.0");

            using var response = await client.GetAsync(EnsureWhitelisted(PageUrl), ct);
            if (!response.IsSuccessStatusCode)
                throw new InvalidOperationException(
                    $"{SourceKey}: страница рекордов ответила {(int)response.StatusCode} — " +
                    "повторите позже или загрузите сохранённую страницу файлом.");
            html = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(ct));
        }

        var result = Parse(html);
        foreach (var row in result.Unparsed)
            _logger.LogWarning("{Source}: строка не разобрана — {Row}", SourceKey, row);

        return result.Records;
    }

    /// <summary>Домен источника — предикат безопасности (SSRF), как у остальных источников рекордов.</summary>
    public static Uri EnsureWhitelisted(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException($"Некорректный URL источника рекордов: '{url}'.");

        if (!string.Equals(uri.Host, AllowedHost, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Домен '{uri.Host}' не в whitelist источников рекордов.");

        return uri;
    }

    /// <param name="Unparsed">Строки, не легшие в оси справочника, — «вкладка: ячейки».</param>
    public sealed record ParseResult(IReadOnlyList<ParsedRecordDto> Records, IReadOnlyList<string> Unparsed);

    public static ParseResult Parse(string html)
    {
        var records = new List<ParsedRecordDto>();
        var unparsed = new List<string>();

        // Содержимое вкладки — от её div до следующего такого же (или до конца страницы).
        var starts = TabRegex().Matches(html);

        foreach (var (id, gender, pool) in Tabs)
        {
            var index = -1;
            for (var i = 0; i < starts.Count && index < 0; i++)
                if (starts[i].Groups["id"].Value == id) index = i;
            if (index < 0)
                throw new InvalidOperationException(
                    $"{SourceKey}: на странице нет вкладки «{id}» — разметка сменилась, разбор остановлен.");

            var from = starts[index].Index;
            var to = index + 1 < starts.Count ? starts[index + 1].Index : html.Length;

            var before = records.Count;
            foreach (Match row in RowRegex().Matches(html[from..to]))
            {
                var cells = CellRegex().Matches(row.Groups["body"].Value)
                    .Select(m => CleanText(m.Groups["text"].Value)).ToList();

                if (ParseRow(cells, gender, pool) is { } record) records.Add(record);
                else unparsed.Add($"{id}: {string.Join(" | ", cells)}");
            }

            if (records.Count == before)
                throw new InvalidOperationException(
                    $"{SourceKey}: во вкладке «{id}» не разобрано ни одной строки — разметка сменилась.");
        }

        return new ParseResult(records, unparsed);
    }

    private static ParsedRecordDto? ParseRow(IReadOnlyList<string> cells, string gender, string? tabPool)
    {
        if (cells.Count != 5) return null;

        var discipline = cells[0].ToLowerInvariant();
        var marked25 = Pool25Regex().IsMatch(discipline);
        discipline = Pool25Regex().Replace(discipline, "").Trim();
        // Пометка спорит с вкладкой — не угадываем, что из двух правда.
        if (marked25 && tabPool == "50m") return null;
        var pool = tabPool ?? (marked25 ? "25m" : "50m");

        if (ParseDiscipline(discipline) is not var (style, distance)
            || Record.ValidateGender(gender, distance) is not null
            || ParseTime(cells[2]) is not { } time
            || !DateTime.TryParseExact(cells[4], "dd.MM.yyyy", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var date))
            return null;

        var holder = cells[1];
        if (holder.Length == 0) return null;

        string? club = null;
        var holderIsTeam = false;
        if (Record.IsRelayDistance(distance))
        {
            var team = TeamRegex().Match(holder);
            club = team.Success ? team.Groups["team"].Value : holder;
            holderIsTeam = !team.Success; // состава нет — держателем остаётся сама команда
            if (team.Success)
                holder = string.Join(", ", team.Groups["roster"].Value
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        return new ParsedRecordDto(
            RegionType: "country",
            RegionCode: "RUS",
            Category: "junior",
            AgeKey: gender switch { "female" => FemaleBand, "male" => MaleBand, _ => MixedBand },
            Gender: gender,
            PoolType: pool,
            Style: style,
            Distance: distance,
            Time: time,
            HolderName: holder,
            Club: club,
            HolderCountry: "RUS",
            RecordDate: date.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture),
            HolderIsTeam: holderIsTeam);
    }

    /// <summary>«на спине 50 м» → backstroke, 50m; «4 х 100 м комбинированная» → individual_medley, 4X100m.</summary>
    private static (string Style, string Distance)? ParseDiscipline(string text)
    {
        var relay = RelayRegex().Match(text);
        if (relay.Success)
            return (relay.Groups["style"].Value == "комбинированная" ? "individual_medley" : "freestyle",
                $"4X{relay.Groups["len"].Value}m");

        var single = SingleRegex().Match(text);
        if (!single.Success) return null;

        var style = single.Groups["style"].Value switch
        {
            "вольный стиль" => "freestyle",
            "на спине" => "backstroke",
            "брасс" => "breaststroke",
            "баттерфляй" => "butterfly",
            _ => "individual_medley", // «комплексное плавание» — остальное регекс не пропустит
        };
        return (style, $"{single.Groups["len"].Value}m");
    }

    /// <summary>«24.87» → «24.87», «1:57.10» → «01:57.10» — форма справочника.</summary>
    private static string? ParseTime(string text)
    {
        var m = TimeRegex().Match(text);
        if (!m.Success) return null;
        return m.Groups["min"].Success
            ? $"{m.Groups["min"].Value.PadLeft(2, '0')}:{m.Groups["sec"].Value}"
            : m.Groups["sec"].Value;
    }

    /// <summary>Текст ячейки: без тегов и сущностей, пробелы (и неразрывные) схлопнуты.</summary>
    private static string CleanText(string html) =>
        SpaceRegex().Replace(WebUtility.HtmlDecode(TagRegex().Replace(html, " ")), " ").Trim();

    [GeneratedRegex("""<div\b(?=[^>]*\bclass="[^"]*\bjs-tab-cont\b)[^>]*\bid="(?<id>[^"]+)"[^>]*>""")]
    private static partial Regex TabRegex();

    [GeneratedRegex("""<tr\b[^>]*\bclass="[^"]*\btable__row\b[^"]*"[^>]*>(?<body>.*?)</tr>""", RegexOptions.Singleline)]
    private static partial Regex RowRegex();

    [GeneratedRegex("""<div\b[^>]*\bclass="[^"]*\btable__text\b[^"]*"[^>]*>(?<text>.*?)</div>""", RegexOptions.Singleline)]
    private static partial Regex CellRegex();

    [GeneratedRegex(@"\(\s*бассейн 25 м\s*\)")]
    private static partial Regex Pool25Regex();

    [GeneratedRegex(@"^(?<style>вольный стиль|на спине|брасс|баттерфляй|комплексное плавание) (?<len>50|100|200|400|800|1500) м$")]
    private static partial Regex SingleRegex();

    // «х» на странице — кириллица; латинскую и знак умножения принимаем на случай правки руками.
    [GeneratedRegex(@"^4\s*[хx×]\s*(?<len>50|100|200) м (?<style>вольный стиль|комбинированная)$")]
    private static partial Regex RelayRegex();

    [GeneratedRegex(@"^(?:(?<min>[0-9]{1,2}):)?(?<sec>[0-5][0-9]\.[0-9]{2})$")]
    private static partial Regex TimeRegex();

    [GeneratedRegex(@"^(?<team>[^(]+?)\s*\((?<roster>[^)]+)\)$")]
    private static partial Regex TeamRegex();

    [GeneratedRegex("<[^>]+>")]
    private static partial Regex TagRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex SpaceRegex();
}
