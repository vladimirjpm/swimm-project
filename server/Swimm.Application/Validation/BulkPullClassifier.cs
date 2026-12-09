using Swimm.Application.Dtos;

namespace Swimm.Application.Validation;

/// <summary>
/// «Беспроблемная или нет» — единственное место, где это решается (docs/plans/bulk-pull-plan.md §4).
///
/// Чистая функция от уже полученных данных: ни сети, ни БД. Так её можно накрыть тестами по
/// кейсу на каждое правило — а правила здесь ровно те, что в одиночном превью требуют решения
/// ЧЕЛОВЕКА. Если в превью появится новый вопрос к админу, он должен появиться и здесь, иначе
/// пачка молча ответит за него.
/// </summary>
public static class BulkPullClassifier
{
    /// <param name="preview">Итог затягивания; <c>Error</c> — забор/разбор не удался.</param>
    /// <param name="regulation">Забор регламента; null — не проверяли (нет loglig-id).</param>
    /// <param name="isChampionshipByName">Имя выглядит как чемпионат Израиля.</param>
    public static (BulkPullVerdict Verdict, IReadOnlyList<string> Reasons) Classify(
        DiscoveryPreviewResult preview,
        RegulationFetchDto? regulation,
        bool isChampionshipByName)
    {
        var reasons = new List<string>();

        if (preview.Error != null)
        {
            // «Протокола нет» — это факт «тянуть нечего», а не сбой, который стоит повторять.
            var verdict = LooksLikeEmptySource(preview.Error) ? BulkPullVerdict.Empty : BulkPullVerdict.Failed;
            reasons.Add(preview.Error);
            return (verdict, reasons);
        }

        // Р119: свёрнутый в одну дату протокол поверх уже затянутых дней — импорт дал бы дубль.
        // Первой причиной: из всех вопросов этот главный, остальные без него не важны.
        if (preview.CollapsedProtocol is { } collapsed)
            reasons.Add($"{collapsed.Message} — нужна ручная проверка");

        // Рекорды — всегда руками. Порога нет намеренно: настоящий рекорд редок, а пачка
        // не тот режим, в котором его стоит проглядеть (решение Влада 2026-08-23).
        var records = preview.RecordPreview?.Count ?? 0;
        if (records > 0)
            reasons.Add($"бьёт рекордов: {records}{(preview.RecordPreview!.Swims < records ? InSwims(preview.RecordPreview.Swims) : "")} — нужна ручная проверка");

        if (preview.ExistingCompetitionId is int existing)
            reasons.Add($"соревнование уже в БД (#{existing}) — нужно решение о перезаписи");

        var days = preview.Parsed?.Competitions.Count ?? 0;
        if (days > 1)
            reasons.Add($"дней в файле: {days} — нужно решение по событию");

        // Зачёт есть, а правила под его шкалу нет: автоподбор по дате даст ЧУЖУЮ шкалу
        // (так зимний чемпионат 2025 получил не своё правило).
        var standing = preview.ClubStanding;
        if (standing is { HasStanding: true, MatchedRuleId: null })
            reasons.Add("официальный клубный зачёт есть, а правила под его шкалу нет");

        // Бассейн: протокол его не пишет, «25m» парсера — умолчание (И-30: летний чемпионат лёг
        // 25-метровым). У чемпионата это вопрос к человеку; у лиг умолчание 25 м честно.
        // Справочник бассейнов (П4) закрывает и чемпионат, если место однозначно; двусмысленное
        // место (Вингейт) — вопрос к человеку у любого старта: умолчание 25 м там врёт почти в половине.
        var isChampionship = isChampionshipByName || regulation?.Analysis?.IsChampionship == true;
        var venue = preview.Flags?.VenuePool;
        var poolKnown = regulation?.Analysis?.PoolType is not null || venue is { IsFound: true };
        // Открытая вода в пачку не идёт НИКОГДА (решение 04.12.2026): площадку превью предложило
        // по названию, это догадка, и подтверждает её человек в одиночном превью. Длину бассейна у
        // такой строки не спрашиваем и умолчание «лиги — 25 м» к ней не применяем.
        if (Swimm.Application.Constants.WaterKinds.IsOpenWaterCourse(preview.Flags?.PoolType))
            reasons.Add(OpenWaterReason);
        else if (!poolKnown && venue?.Status == VenuePoolLookupStatus.Ambiguous)
            reasons.Add(venue.Describe());
        else if (isChampionship && !poolKnown)
            reasons.Add("чемпионат, а длины бассейна нет ни в регламенте, ни в справочнике бассейнов — выбери 25/50 вручную");

        var warnings = preview.Parsed?.Warnings ?? [];
        foreach (var w in warnings.Take(3))
            reasons.Add($"предупреждение парсера: {w}");
        // Справки разбора (состав эстафет из loglig, даты из сетки) в превью больше не красные,
        // но пачке и results-auto это тот же повод показать старт человеку, что и раньше.
        foreach (var n in (preview.Parsed?.Notes ?? []).Take(3))
            reasons.Add($"разбор сделал сам: {n}");

        // Не проверили — не значит «нет» (09.12.2026): регламент и клубный зачёт живут на loglig.com:2053;
        // закрыт выключателем или не ответил — без человека не импортируем (медали, бассейн, правило очков).
        if (regulation is { Skipped: true })
            reasons.Add(regulation.Error ?? "регламент не проверен — loglig.com:2053 закрыт");
        // Регламент прочитан и зачёта в нём нет — проба зачёта и не нужна.
        if (standing is { Unavailable: true } && regulation?.Analysis?.HasClubStanding != false)
            reasons.Add(standing.Message);

        if (reasons.Count > 0)
            return (BulkPullVerdict.NeedsReview, reasons);

        // Чемпионат в пачку попадает только по явной галочке «включая чемпионаты», но
        // отметить его стоит: у чемпионатов медали и зачёт решаются штучно.
        if (isChampionship)
            reasons.Add("чемпионат Израиля");

        if (regulation is null || !regulation.Found)
        {
            reasons.Add(regulation?.Error ?? "регламент (תקנון) не найден — медали и зачёт не проставлены");
            return (BulkPullVerdict.NoRegulation, reasons);
        }

        return (BulkPullVerdict.Clean, reasons);
    }

    /// <summary>
    /// « в 1 заплыве» — только когда заплывов МЕНЬШЕ, чем рекордов: один заплыв бьёт open и
    /// возрастной сразу, и без уточнения «рекордов: 2» читается как две проблемы (16917, 20.11.2026).
    /// </summary>
    /// <summary>Причина «нужен просмотр» у открытой воды — общая для пачки и results-auto.</summary>
    public const string OpenWaterReason =
        "открытая вода (по названию) — площадку подтверждает человек, импортируй по одной";

    private static string InSwims(int swims)
        => swims <= 0 ? "" : $" в {swims} {(swims % 10 == 1 && swims % 100 != 11 ? "заплыве" : "заплывах")}";

    /// <summary>
    /// Ровно те же формулировки, по которым одиночное превью ставит «∅ нет протокола».
    /// Списком, а не подстрокой «not found»: иначе сетевые сбои считались бы пустым файлом.
    /// «Парсер не распознал ни одного результата (B4)» сюда НЕ входит: это сбой разбора (23.11.2026).
    /// </summary>
    private static bool LooksLikeEmptySource(string message) =>
        message.Contains("No competitions found", StringComparison.OrdinalIgnoreCase)
        || message.Contains("0 lines extracted", StringComparison.OrdinalIgnoreCase)
        || message.Contains(NoStartProtocol.Marker, StringComparison.OrdinalIgnoreCase);
}
