using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using Swimm.Parsing.Models;
using Swimm.Domain;
using Swimm.Parsing.Helpers;
using Swimm.Application.Mapping;

namespace Swimm.Parsing.Parsers.IsrOrg;

public class IsrOrgParser : IFormatParser
{
    public string FormatName => "IsrOrg";

    public IEnumerable<Result> Parse(ParseRequest request)
    {
        // Бассейн выбирается в UI импорта и имеет приоритет над дефолтом парсера
        // (протокол PDF длину бассейна не указывает — парсер ставит "25m" условно).
        var poolOverride = string.IsNullOrWhiteSpace(request.PoolType) ? null : request.PoolType.Trim();

        // Страна и язык тоже выбираются в UI и имеют приоритет над легаси-конвенцией
        // имени файла «*_{COUNTRY}_{LANG}.pdf» (она остаётся fallback-ом).
        var countryOverride = string.IsNullOrWhiteSpace(request.Country)
            ? null : request.Country.Trim().ToUpperInvariant();
        var langOverride = string.IsNullOrWhiteSpace(request.Language)
            ? null : request.Language.Trim().ToLowerInvariant();

        if (request.SecondaryStream == null || string.IsNullOrWhiteSpace(request.SecondaryFileName))
        {
            return ParseHebrewOnly(request.PrimaryStream, request.PrimaryFileName, request.IsAward,
                poolOverride, countryOverride, langOverride);
        }

        // Двуязычная пара: роли файлов определяет язык основного (из UI);
        // без выбора — легаси-конвенция «основной = HE, дополнительный = EN».
        if (langOverride == "en")
        {
            return ParseBilingual(
                request.PrimaryStream, request.PrimaryFileName,
                request.SecondaryStream, request.SecondaryFileName!,
                request.IsAward, poolOverride, countryOverride,
                englishLang: "en", hebrewLang: "he");
        }

        return ParseBilingual(
            request.SecondaryStream, request.SecondaryFileName!,
            request.PrimaryStream, request.PrimaryFileName,
            request.IsAward, poolOverride, countryOverride,
            englishLang: langOverride != null ? "en" : null,
            hebrewLang: langOverride);
    }

    /// <summary>Страна: выбор из UI приоритетнее предпоследнего сегмента имени файла.</summary>
    internal static string ResolveCountry(string fileName, string? countryOverride)
    {
        if (!string.IsNullOrWhiteSpace(countryOverride)) return countryOverride.Trim().ToUpperInvariant();
        var parts = Path.GetFileNameWithoutExtension(fileName).Split('_', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts[^2] : string.Empty;
    }

    /// <summary>Язык: выбор из UI приоритетнее последнего сегмента имени файла.</summary>
    internal static string ResolveLanguage(string fileName, string? languageOverride)
    {
        if (!string.IsNullOrWhiteSpace(languageOverride)) return languageOverride.Trim().ToLowerInvariant();
        var parts = Path.GetFileNameWithoutExtension(fileName).Split('_', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 1 ? parts[^1] : string.Empty;
    }

    public string GetDebugLog() => IsrOrgCompetitionParser.GetDebugLog();

    /// <summary>
    /// Категория заплыва из заголовка протокола — то, что нельзя вывести из года рождения
    /// пловца. <c>EventStyleAge</c>/<c>AgeGroup</c> для этого не годятся: они считаются по
    /// возрасту и категорию затирают (у «50m Freestyle - Men Para» оставался возраст 49).
    ///
    /// Нормализация: <c>open</c> — взрослые Men/Women, <c>para</c> — паралимпийская
    /// программа, <c>mix</c> — смешанная, <c>U</c>+число — юниорская («U17»), возраст или
    /// группа — как в ивритских протоколах («12», «25-29»).
    /// </summary>
    internal static string? NormalizeEventCategory(string? raw, string? gender = null)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var v = raw.Trim();

        if (v.Equals("para", StringComparison.OrdinalIgnoreCase)) return "para";

        // Юниорские заголовки приходят как "U17" либо уже как "17" (ParseEnCategory срезает U).
        // Различить «U17 Boys» и ивритский «גיל 17» по одному числу нельзя, и не нужно:
        // в обоих случаях это возрастная категория заплыва с этим числом.
        var age = v.Equals("open", StringComparison.OrdinalIgnoreCase)
            ? "open"
            : v.TrimStart('U', 'u');

        // Смешанные заплывы: пол в них "none" (ParseEnCategory), а возрастная часть остаётся
        // своя — «MIX 18-99» и «MIX U17» это РАЗНЫЕ программы. Поэтому префикс, а не просто
        // "mix": иначе две программы схлопнулись бы в одну категорию.
        bool isMix = v.StartsWith("mix", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(gender, "none", StringComparison.OrdinalIgnoreCase)
                     || (gender?.StartsWith("mix", StringComparison.OrdinalIgnoreCase) ?? false);
        if (isMix)
        {
            var mixAge = v.StartsWith("mix", StringComparison.OrdinalIgnoreCase)
                ? v[3..].Trim().TrimStart('U', 'u')
                : age;
            return string.IsNullOrEmpty(mixAge) || mixAge == "open" ? "mix" : $"mix-{mixAge}";
        }

        return age;
    }

    /// <summary>
    /// Тип заплыва каждого события: <c>prelim</c> / <c>final</c> / null (единственный —
    /// timed final). Слов «מוקדמות/גמר» в loglig-экспорте нет, поэтому признак выводится
    /// из структуры: события идут в документе в порядке сессий (у каждого в заголовке время
    /// старта), и если ОДНА дисциплина (дата × стиль × дистанция × пол × категория)
    /// встречается за день дважды — раннее событие предварительные, позднее финал.
    ///
    /// Больше двух событий на ключ (прелимы + финалы B/A отдельными событиями) — финалом
    /// считается только ОДНО, остальные prelim: для FinalsOnly-зачёта полуфиналы и B-финалы
    /// очков не приносят, а правило «дубль дисциплины» различает сессии и так.
    ///
    /// ⚠ Финал — не обязательно ПОСЛЕДНЯЯ серия. На אליפות הרצליה (01/11/2025) после финала
    /// 50 вольным шли призовые заплывы на выбывание (skins): 8 → 4 у женщин, 8 → 2 у мужчин.
    /// Правило «последняя = финал» объявляло финалом заплыв двух человек, а настоящий финал
    /// с восемью уезжал в prelim — вместе с местами, которые на выдаче гасятся у прелимов.
    /// Поэтому хвост убывающих мини-серий отбрасывается (см. PickFinal).
    /// </summary>
    internal static IReadOnlyList<string?> AssignHeatTypes(IReadOnlyList<IsrOrgCompetitionResult> comps)
    {
        var types = new string?[comps.Count];

        // Участники эстафеты — ЛЮДИ её ног, как у индивидуальных, а не «клуб+имя команды»:
        // имя команды у Маккаби равно клубу, и возрастные полосы одной дисциплины (после
        // RelayBandReconstructor) состоят из одних и тех же клубов — по клубам полосы
        // склеивались в ложные prelim/final пары (33 эстафеты Маккаби-2026 теряли очки
        // зачёта). Составы полос не пересекаются людьми; «клуб+команда» остаётся только
        // фолбэком для эстафет без разобранного состава.
        var participants = comps.Select(c => c.Results
                .SelectMany(r => r.IsRelay == true
                    ? r.RelaySwimmers is { Count: > 0 }
                        ? r.RelaySwimmers.Select(s => $"{s.LastName}|{s.FirstName}|{s.BirthYear}")
                        : [$"relay|{r.Club}|{r.RelayTeamName}"]
                    : [$"{r.LastName}|{r.FirstName}|{r.BirthYear}"])
                .ToHashSet())
            .ToList();

        // Перепроплыв (swim-off) — всегда extra и в пары не входит: его «дисциплина» без пола
        // и возраста, и с другим таким же заплывом дня проход 2 склеил бы их в «прелимы + финал».
        var regular = Enumerable.Range(0, comps.Count).Where(i => !comps[i].IsSwimOff).ToList();
        foreach (var i in Enumerable.Range(0, comps.Count).Where(i => comps[i].IsSwimOff))
            types[i] = HeatTypes.Extra;

        // Проход 1: точный ключ (с категорией). Дважды за день одна и та же категория —
        // раннее событие prelim, позднее final.
        var byKey = regular.GroupBy(i =>
            (comps[i].Date, comps[i].EventStyleName, comps[i].EventStyleLen,
             comps[i].EventStyleGender, comps[i].EventStyleAge));
        foreach (var g in byKey)
        {
            var idxs = g.ToList();
            if (idxs.Count < 2) continue;

            var finalAt = PickFinal(idxs, participants);
            for (int k = 0; k < idxs.Count; k++)
            {
                // До финала — предварительные, после — призовые серии (skins). Второе
                // отдельным типом: иначе они сливаются с утренними заплывами в одну
                // «сессию», и проверка качества ловит ложный «повтор дисциплины».
                types[idxs[k]] = idxs[k] == finalAt
                    ? HeatTypes.Final
                    : (k > idxs.IndexOf(finalAt) ? HeatTypes.Extra : HeatTypes.Prelim);
            }
        }

        // Проход 2: категории сессий напечатаны по-разному (реальный кейс бугрим 25/05/2026:
        // прелимы «13-99», финал «14-99» — планка возраста у финала своя), точный ключ их
        // не парит. Финал опознаём по СОСТАВУ: участники позднего события — подмножество
        // раннего (финалисты ⊂ пловцы прелимов). Настоящие разные категории (U17 vs open
        // Маккабиады) так не склеятся: их составы не пересекаются — пловец заявлен в одной.
        //
        var byLooseKey = regular.GroupBy(i =>
            (comps[i].Date, comps[i].EventStyleName, comps[i].EventStyleLen, comps[i].EventStyleGender));
        foreach (var g in byLooseKey)
        {
            var idxs = g.ToList();
            for (int jj = 1; jj < idxs.Count; jj++)
            {
                int j = idxs[jj];
                if (types[j] is not null) continue;
                for (int ii = 0; ii < jj; ii++)
                {
                    int i = idxs[ii];
                    if (types[i] == "final") continue;
                    var pj = participants[j];
                    var pi = participants[i];
                    if (pj.Count == 0 || pj.Count >= pi.Count) continue;
                    var overlap = pj.Count(pi.Contains) / (double)pj.Count;
                    if (overlap < 0.9) continue;
                    types[j] = "final";
                    types[i] ??= "prelim";
                    break;
                }
            }
        }

        // Проход 3: прелимы РАЗБИТЫ ПО ВОЗРАСТНЫМ ПОЛОСАМ, а финал у них ОДИН общий —
        // формат зимнего чемпионата נוער ובוגרים (26/12/2025): утром «גברים 19-99»,
        // «גברים 17-18», «בנים 16», «בנים 15» отдельными событиями, вечером один
        // «גברים 14-99» на 30 человек (финалы А/Б/В). Ни точный ключ (полосы разные),
        // ни попарный проход 2 (финал крупнее любой отдельной полосы) их не парят,
        // поэтому все пять событий оставались без типа: пловец, попавший в финал,
        // показывался ДВАЖДЫ — своим утренним заплывом и вечерним, и оба с местом 1.
        //
        // Признак пары — полоса заголовка, а не только состав: возрастная полоса позднего
        // события ПОКРЫВАЕТ полосы нескольких ранних, те между собой не пересекаются
        // (настоящее разбиение отбора), а состав позднего лежит в их объединении.
        // Программы Маккабиады («open», «para», «U17») так не склеятся: их «возраст» —
        // не числовая полоса, и до проверки состава дело не доходит.
        foreach (var g in regular.GroupBy(i =>
                     (comps[i].Date, comps[i].EventStyleName, comps[i].EventStyleLen, comps[i].EventStyleGender)))
        {
            var idxs = g.ToList();
            if (idxs.Count < 3) continue;

            for (int jj = 1; jj < idxs.Count; jj++)
            {
                int j = idxs[jj];
                if (types[j] is not null) continue;
                if (ParseAgeBand(comps[j].EventStyleAge) is not { } wide) continue;
                if (participants[j].Count == 0) continue;

                // Полосы-кандидаты: раньше по документу, без типа, строго уже общей.
                var bands = new List<int>();
                for (int ii = 0; ii < jj; ii++)
                {
                    int i = idxs[ii];
                    if (types[i] is not null) continue;
                    if (ParseAgeBand(comps[i].EventStyleAge) is not { } band) continue;
                    if (band.Min < wide.Min || band.Max > wide.Max) continue;
                    if (band.Min == wide.Min && band.Max == wide.Max) continue;
                    bands.Add(i);
                }
                if (bands.Count < 2) continue;

                // Полосы отбора не пересекаются; пересечение означало бы разные ПРОГРАММЫ
                // («17» внутри «open»), а не разбиение одного отбора.
                var ranges = bands.Select(i => ParseAgeBand(comps[i].EventStyleAge)!.Value).ToList();
                bool overlapping = false;
                for (int a = 0; a < ranges.Count && !overlapping; a++)
                    for (int b = a + 1; b < ranges.Count && !overlapping; b++)
                        overlapping = ranges[a].Min <= ranges[b].Max && ranges[b].Min <= ranges[a].Max;
                if (overlapping) continue;

                var union = new HashSet<string>();
                foreach (var i in bands) union.UnionWith(participants[i]);
                if (participants[j].Count >= union.Count) continue;
                if (participants[j].Count(union.Contains) / (double)participants[j].Count < 0.9) continue;

                types[j] = HeatTypes.Final;
                foreach (var i in bands) types[i] = HeatTypes.Prelim;
            }
        }

        return types;
    }

    /// <summary>
    /// Возрастная полоса из заголовка события: «15» → 15–15, «17-18» → 17–18, «14-99» → 14–99.
    /// Нечисловые категории («open», «para», «shabbat», пусто) полосой не являются — null.
    /// Двузначным ограничением отсекаются суммарные полосы masters-эстафет («120-159»):
    /// это не возраст пловца, и складывать их с возрастными нельзя.
    /// </summary>
    private static (int Min, int Max)? ParseAgeBand(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var v = raw.Trim();

        var m = AgeBandRx.Match(v);
        if (m.Success)
        {
            var min = int.Parse(m.Groups[1].Value);
            var max = int.Parse(m.Groups[2].Value);
            return min <= max ? (min, max) : null;
        }

        return int.TryParse(v, out var single) && single is > 0 and < 100 ? (single, single) : null;
    }

    /// <summary>
    /// Финал среди серий одной дисциплины: последняя ПОЛНОЦЕННАЯ, а не хвост призовых
    /// заплывов после неё.
    ///
    /// Идём с конца и пропускаем серию, пока она мала (меньше <see cref="MinFinalHeat"/>
    /// участников) И заметно меньше предыдущей — это признак skins-раунда (8 → 4 → 2), а не
    /// финала. Обычный финал — это заплыв на все дорожки, он под условие не подпадает.
    ///
    /// Если пропустить нечего (две серии, вторая нормального размера) — поведение прежнее:
    /// финал = последняя.
    /// </summary>
    private static int PickFinal(IReadOnlyList<int> idxs, IReadOnlyList<HashSet<string>> participants)
    {
        for (int k = idxs.Count - 1; k > 0; k--)
        {
            var current = participants[idxs[k]].Count;
            var previous = participants[idxs[k - 1]].Count;

            var looksLikeSkins = current > 0 && current < MinFinalHeat && current < previous;
            if (!looksLikeSkins) return idxs[k];
        }

        return idxs[0];
    }

    /// <summary>
    /// Меньше стольких участников — это уже не финал, а призовой заплыв. Финал плывут на
    /// все дорожки (обычно 8); 6 — запас на снятия и на бассейны с шестью дорожками.
    /// </summary>
    private const int MinFinalHeat = 6;

    /// <summary>
    /// Возраст пловца для строки результата. <paramref name="seasonYear"/> — год ОКОНЧАНИЯ
    /// сезона (см. <see cref="AgeGroupHelper.SeasonEndYearFromDateString"/>), поэтому возраст
    /// один на все старты сезона и совпадает с полосами протокола.
    /// </summary>
    private static int DetermineAge(int seasonYear, int birthYear, string? eventStyleAge)
    {
        if (birthYear > 0 && seasonYear > 0)
        {
            return seasonYear - birthYear;
        }

        if (!string.IsNullOrWhiteSpace(eventStyleAge))
        {
            var agePart = eventStyleAge.Split('-')[0];
            if (int.TryParse(agePart, out int parsedAge) && parsedAge > 0)
            {
                return parsedAge;
            }
        }

        return 0;
    }

    private static IEnumerable<Result> ParseHebrewOnly(Stream hebrewPdfStream, string hebrewFileName, bool isAward,
        string? poolOverride, string? countryOverride, string? langOverride)
    {
        var country = ResolveCountry(hebrewFileName, countryOverride);
        var langHe = ResolveLanguage(hebrewFileName, langOverride);

        var comps = IsrOrgCompetitionParser.ParseCompetitions(hebrewPdfStream, langHe).ToList();
        var isMastersFile = IsMastersFile(hebrewFileName, comps);
        return MapHebrewOnly(comps, country, isMastersFile, isAward, poolOverride);
    }

    /// <summary>
    /// Маппинг распарсенных соревнований (HE-only) в результаты импорта. Вынесено из
    /// <see cref="ParseHebrewOnly"/>, чтобы тестировать без PDF. <paramref name="poolOverride"/>
    /// (бассейн из UI) имеет приоритет над дефолтом парсера <c>comp.PoolType</c>.
    /// </summary>
    internal static IEnumerable<Result> MapHebrewOnly(
        IEnumerable<IsrOrgCompetitionResult> comps, string country, bool isMastersFile,
        bool isAward, string? poolOverride)
    {
        var compList = comps as IReadOnlyList<IsrOrgCompetitionResult> ?? comps.ToList();
        // Эстафеты «без категории» (Маккаби) разбиваются на зачётные полосы по составам —
        // детерминированно от файла, см. RelayBandReconstructor. В bilingual-ветке
        // (MergeBilingual) реконструкции нет: там полосы пришлось бы синхронизировать
        // между EN- и HE-стороной пары; подключим, когда встретится такой экспорт.
        compList = RelayBandReconstructor.Reconstruct(compList);
        var heatTypes = AssignHeatTypes(compList);
        for (int ci = 0; ci < compList.Count; ci++)
        {
            var comp = compList[ci];
            var heatType = heatTypes[ci];
            foreach (var rHe in comp.Results)
            {
                int eventYear = AgeGroupHelper.SeasonEndYearFromDateString(comp.Date);

                if (rHe.IsRelay == true && rHe.RelaySwimmers?.Count > 0)
                {
                    yield return CreateRelayResult(rHe, comp, country, eventYear, isMastersFile, isAward,
                        lastNameEn: string.Empty, firstNameEn: string.Empty, clubEn: string.Empty, poolOverride, heatType);
                    continue;
                }

                var age = DetermineAge(eventYear, rHe.BirthYear, comp.EventStyleAge);
                var ageGroup = AgeGroupHelper.GetAgeGroup(age);

                yield return new Result(
                    Country: country,
                    Competition: comp.Competition,
                    IsMasters: (isMastersFile && age >= 25) ? "true" : "false",
                    IsAward: isAward,
                    AgeGroup: ageGroup,
                    Date: comp.Date,
                    Event: comp.Event,
                    EventStyleName: comp.EventStyleName,
                    EventStyleLen: comp.EventStyleLen,
                    EventStyleGender: comp.EventStyleGender,
                    EventStyleAge: age.ToString(),
                    PoolType: poolOverride ?? comp.PoolType,
                    Position: rHe.Position is int pi ? pi : null,
                    Heat: rHe.Heat,
                    Lane: rHe.Lane,
                    LastName: rHe.LastName,
                    FirstName: rHe.FirstName,
                    LastNameEn: string.Empty,
                    FirstNameEn: string.Empty,
                    BirthYear: rHe.BirthYear,
                    Club: rHe.Club,
                    ClubEn: string.Empty,
                    Time: rHe.Time ?? string.Empty,
                    TimeFail: rHe.Time == null,
                    TimeFailNote: rHe.TimeFailNote,
                    InternationalPoints: rHe.InternationalPoints,
                    Note: null,
                    IsRelay: rHe.IsRelay ?? false,
                    RelayTeamName: rHe.RelayTeamName,
                    RelaySwimmersName: null,
                    RelaySwimmers: rHe.RelaySwimmers,
                    EventCategory: NormalizeEventCategory(comp.EventStyleAge, comp.EventStyleGender),
                    HeatType: heatType
                );
            }
        }
    }

    /// <summary>
    /// Мастерский ли протокол. Раньше — только по ИМЕНИ ФАЙЛА («…masters…»): у загруженного
    /// руками файла так и было, а у затянутого с loglig имя — номер протокола, и мастерс-
    /// чемпионат приезжал обычным (comp 6595, зима 2025: флаг Masters в превью не вставал).
    /// Теперь ещё и по НАЗВАНИЮ соревнования из шапки PDF: «…למאסטרס…» / «…Masters…».
    /// Строки полос «מאסטרס נ 60-64» внутри файла признаком НЕ считаются: мастерская секция
    /// бывает и в открытом турнире (Маккабиада), и весь файл мастерским от неё не становится.
    /// </summary>
    internal static bool IsMastersFile(string fileName, IEnumerable<IsrOrgCompetitionResult> comps) =>
        Path.GetFileNameWithoutExtension(fileName).Contains("masters", StringComparison.OrdinalIgnoreCase)
        || comps.Any(c => IsMastersTitle(c.Competition));

    /// <summary>
    /// Название соревнования мастерское — общее правило с подбором категорий превью
    /// (<see cref="Swimm.Application.Validation.MastersTitle"/>): «מאסטר…» (в т.ч. «למאסטרס») или «masters».
    /// </summary>
    internal static bool IsMastersTitle(string? title) => Swimm.Application.Validation.MastersTitle.Is(title);

    private static IEnumerable<Result> ParseBilingual(
        Stream englishPdfStream, string englishFileName,
        Stream hebrewPdfStream, string hebrewFileName,
        bool isAward, string? poolOverride, string? countryOverride = null,
        string? englishLang = null, string? hebrewLang = null)
    {
        var countryEn = ResolveCountry(englishFileName, countryOverride);
        var langEn = ResolveLanguage(englishFileName, englishLang);
        var langHeSync = ResolveLanguage(hebrewFileName, hebrewLang);

        var compsEn = IsrOrgCompetitionParser.ParseCompetitions(englishPdfStream, langEn).ToList();
        var compsHe = IsrOrgCompetitionParser.ParseCompetitions(hebrewPdfStream, langHeSync).ToList();
        var isMastersFile = IsMastersFile(hebrewFileName, compsHe.Concat(compsEn));

        return MergeBilingual(compsEn, compsHe, countryEn, isMastersFile, isAward, poolOverride);
    }

    /// <summary>
    /// Склейка распарсенных EN- и HE-версий одного протокола. Вынесена из
    /// <see cref="ParseBilingual"/>, чтобы тестировать ресинк без PDF-фикстур.
    /// </summary>
    internal static IEnumerable<Result> MergeBilingual(
        IReadOnlyList<IsrOrgCompetitionResult> compsEn,
        IReadOnlyList<IsrOrgCompetitionResult> compsHe,
        string countryEn, bool isMastersFile, bool isAward, string? poolOverride)
    {
        var heatTypesEn = AssignHeatTypes(compsEn);
        for (int i = 0; i < compsEn.Count; i++)
        {
            var compEn = compsEn[i];
            var heatType = heatTypesEn[i];
            var compHe = i < compsHe.Count
                ? compsHe[i]
                : throw new InvalidOperationException($"No matching HE event for '{compEn.Event}'");

            // Толерантный merge вместо жёсткой склейки по индексу: loglig иногда ТЕРЯЕТ
            // строку в одном из языковых рендеров того же протокола (реальный кейс —
            // безвременной результат, выпавший только из EN-версии). Пара строк
            // опознаётся по (Heat, Lane) — уникальны внутри события; при рассинхроне
            // одна сторона пропускается вперёд (осиротевшая строка идёт одноязычной),
            // и только если ресинк на соседней строке не находится — это настоящий
            // рассинхрон файлов, кидаем ошибку как раньше.
            static bool SameSlot(IsrOrgResult a, IsrOrgResult b) => a.Heat == b.Heat && a.Lane == b.Lane;

            var listEn = compEn.Results;
            var listHe = compHe.Results;
            int ie = 0, ih = 0;
            while (ie < listEn.Count || ih < listHe.Count)
            {
                bool hasEn = ie < listEn.Count;
                bool hasHe = ih < listHe.Count;
                IsrOrgResult rEn, rHe;

                if (hasEn && hasHe && SameSlot(listEn[ie], listHe[ih]))
                {
                    rEn = listEn[ie++];
                    rHe = listHe[ih++];
                }
                else if (hasHe && (!hasEn || (ih + 1 < listHe.Count && SameSlot(listEn[ie], listHe[ih + 1]))))
                {
                    // Строка есть только в HE-версии — берём её за обе стороны
                    // (EN-имена сфоллбечатся на ивритские ниже).
                    rEn = rHe = listHe[ih++];
                }
                else if (hasEn && (!hasHe || (ie + 1 < listEn.Count && SameSlot(listEn[ie + 1], listHe[ih]))))
                {
                    // Строка есть только в EN-версии.
                    rEn = rHe = listEn[ie++];
                }
                else
                {
                    throw new InvalidOperationException(
                        $"Results diverged in '{compEn.Event}': EN heat={listEn[ie].Heat} lane={listEn[ie].Lane} " +
                        $"vs HE heat={listHe[ih].Heat} lane={listHe[ih].Lane} — файлы не совпадают, ресинк не найден.");
                }

                if (!string.IsNullOrEmpty(rEn.Time) && !string.IsNullOrEmpty(rHe.Time) && rEn.Time != rHe.Time)
                {
                    throw new InvalidOperationException($"Time mismatch EN='{rEn.Time}', HE='{rHe.Time}'");
                }

                int eventYear = AgeGroupHelper.SeasonEndYearFromDateString(compEn.Date);

                bool isRelay = rHe.IsRelay == true || rEn.IsRelay == true;
                var relaySwimmers = rHe.RelaySwimmers ?? rEn.RelaySwimmers;

                if (isRelay && relaySwimmers?.Count > 0)
                {
                    yield return CreateRelayResultBilingual(rEn, rHe, compEn, compHe, countryEn, eventYear, isMastersFile, isAward, relaySwimmers, poolOverride, heatType);
                    continue;
                }

                var age = DetermineAge(eventYear, rEn.BirthYear, compEn.EventStyleAge);
                var ageGroup = AgeGroupHelper.GetAgeGroup(age);
                var (lastNameEn, firstNameEn) = ReferenceEquals(rEn, rHe)
                    ? (rEn.LastName, rEn.FirstName)
                    : ResolveWrappedEnName(rEn, rHe);

                yield return new Result(
                    Country: countryEn,
                    Competition: compHe.Competition,
                    IsMasters: (isMastersFile && age >= 25) ? "true" : "false",
                    IsAward: isAward,
                    AgeGroup: ageGroup,
                    Date: compEn.Date,
                    Event: compEn.Event,
                    EventStyleName: compEn.EventStyleName,
                    EventStyleLen: compEn.EventStyleLen,
                    EventStyleGender: compEn.EventStyleGender,
                    EventStyleAge: age.ToString(),
                    PoolType: poolOverride ?? compEn.PoolType,
                    Position: rEn.Position is int pi ? pi : null,
                    Heat: rEn.Heat,
                    Lane: rEn.Lane,
                    LastName: rHe.LastName,
                    FirstName: rHe.FirstName,
                    LastNameEn: !string.IsNullOrWhiteSpace(lastNameEn) ? lastNameEn : rHe.LastName,
                    FirstNameEn: !string.IsNullOrWhiteSpace(firstNameEn) ? firstNameEn : rHe.FirstName,
                    BirthYear: rEn.BirthYear,
                    Club: rHe.Club,
                    ClubEn: !string.IsNullOrWhiteSpace(rEn.Club) ? rEn.Club : rHe.Club,
                    Time: rEn.Time ?? string.Empty,
                    TimeFail: string.IsNullOrEmpty(rEn.Time),
                    TimeFailNote: rEn.TimeFailNote ?? rHe.TimeFailNote,
                    InternationalPoints: rEn.InternationalPoints,
                    Note: null,
                    IsRelay: rHe.IsRelay ?? rEn.IsRelay ?? false,
                    RelayTeamName: rHe.RelayTeamName ?? rEn.RelayTeamName,
                    RelaySwimmersName: null,
                    RelaySwimmers: rHe.RelaySwimmers ?? rEn.RelaySwimmers,
                    EventCategory: NormalizeEventCategory(compEn.EventStyleAge, compEn.EventStyleGender),
                    HeatType: heatType
                );
            }
        }
    }

    /// <summary>
    /// EN-имя строки, у которой имя перенесено в ячейке на две строки (И-48). Парсер EN-файла
    /// колонку переноса не видит: перенос всегда ложится в фамилию, а единственное имя строки
    /// данных — в имя. Когда перенесено ИМЯ («OLEKSAND» / «R» над и под «MYKHALKIN»), EN-поля
    /// выходят переставленными — так в базе появилось 34 карточки с «YEHONATAN» в фамилии.
    ///
    /// Здесь поле выбирает ивритская строка той же пары: какой вариант (перенос = фамилия или
    /// перенос = имя) лучше сходится с ивритскими полями по скелету согласных
    /// (<see cref="NameTransliteration"/>); без явного перевеса — как разобрал парсер. Склейку
    /// частей решает парсер (<see cref="IsrOrgCompetitionParser.JoinWrappedName"/>), а ивритское
    /// поле из двух и больше слов («ששון טשקנט») всегда даёт пробел — даже если первая часть
    /// длинная, а вторая короткая.
    /// </summary>
    internal static (string LastName, string FirstName) ResolveWrappedEnName(IsrOrgResult en, IsrOrgResult he)
    {
        if (en.NameWrap is not { } wrap) return (en.LastName, en.FirstName);

        // Иврит только ДОБАВЛЯЕТ пробел: одно ивритское слово не значит, что английских тоже одно
        // («יהונתן» ↔ «YONATHAN SHLOMO», «בן» ↔ «BEN BENJAMIN» — второе имя есть только в EN).
        // Но и два ивритских слова не значат, что перенос пришёлся МЕЖДУ словами: «קנטרביץ ארליך» ↔
        // «KANTAREVI» / «CH» — перенос посреди слова, а второй фамилии в EN нет вовсе (Маккабиада-
        // мастерс 15155, 10.10.2026: записалось «KANTAREVI CH»). Пробел — только если хвост сам
        // похож на ивритское слово; не похож, а склейка ложится на слово — склеиваем.
        string JoinFor(string heField)
        {
            if (HebrewWordCount(heField) < 2) return en.LastName;
            var heWords = heField.Split([' ', '-', '־'], StringSplitOptions.RemoveEmptyEntries);
            bool Fits(string latin) => heWords.Any(w => NameTransliteration.Similarity(w, latin) >= 0.6);
            return !Fits(wrap.After) && Fits(wrap.Before + wrap.After)
                ? wrap.Before + wrap.After
                : $"{wrap.Before} {wrap.After}";
        }

        var single = en.FirstName;
        var asLast = (Last: JoinFor(he.LastName), First: single);
        var asFirst = (Last: single, First: JoinFor(he.FirstName));

        double Score((string Last, string First) v) =>
            NameTransliteration.Similarity(he.LastName, v.Last) + NameTransliteration.Similarity(he.FirstName, v.First);

        return Score(asFirst) > Score(asLast) + 0.2 ? asFirst : asLast;
    }

    private static int HebrewWordCount(string s) =>
        s.Split([' ', '-', '־'], StringSplitOptions.RemoveEmptyEntries).Length;

    private static readonly Regex AgeBandRx = new(@"^\s*(\d{1,2})\s*-\s*(\d{1,2})\s*$", RegexOptions.Compiled);

    /// <summary>
    /// Возраст ЭСТАФЕТНОЙ строки — это возрастная полоса заплыва из заголовка протокола
    /// («11-12»), а НЕ возраст первой ноги.
    ///
    /// Зачем: команда стартует в категории целиком, а <c>RelaySwimmers.First()</c> — просто
    /// тот, кого протокол напечатал первым. До 2026-07-31 отсюда бралcя возраст, поэтому
    /// строки ОДНОГО заплыва «בנות 11-12» получали то 11, то 12 — в зависимости от порядка
    /// ног. Клиентский <c>isRecordTime</c> сравнивал «11» с рекордом возраста 11 (02:15.73)
    /// вместо возраста 12 (01:58.55) и вешал «NEW RECORD» на четвёртое место, пока победитель
    /// заплыва оставался без бейджа. Тот же разнобой дробил один заплыв на два ключа
    /// объединённого зачёта (<c>CombinedPlaceCalculator.EventKeyOf</c> включает EventStyleAge).
    ///
    /// Только ДЕТСКИЕ полосы (верхняя граница ≤ 18): у masters возраст обязан остаться числом —
    /// на нём держится masters-логика (<c>isResultMasters</c>, диапазонные ключи рекордов),
    /// а полосу «25-29» она бы прочитала как NaN.
    /// </summary>
    internal static string RelayEventAge(string? headerAge, int firstSwimmerAge)
    {
        if (!string.IsNullOrWhiteSpace(headerAge))
        {
            var m = AgeBandRx.Match(headerAge);
            if (m.Success && int.TryParse(m.Groups[2].Value, out var upper) && upper <= 18)
                return headerAge.Trim();
        }

        return firstSwimmerAge.ToString();
    }

    private static Result CreateRelayResult(
        IsrOrgResult rHe, IsrOrgCompetitionResult comp, string country,
        int eventYear, bool isMastersFile, bool isAward,
        string lastNameEn, string firstNameEn, string clubEn, string? poolOverride, string? heatType)
    {
        var firstSwimmer = rHe.RelaySwimmers!.First();

        var swimmerAge = DetermineAge(eventYear, firstSwimmer.BirthYear ?? 0, comp.EventStyleAge);
        var swimmerAgeGroup = AgeGroupHelper.GetAgeGroup(swimmerAge);
        var swimmerNames = string.Join(", ", rHe.RelaySwimmers!.Select(s => $"{s.FirstName} {s.LastName}".Trim()));

        return new Result(
            Country: country,
            Competition: comp.Competition,
            IsMasters: (isMastersFile && swimmerAge >= 25) ? "true" : "false",
            IsAward: isAward,
            AgeGroup: swimmerAgeGroup,
            Date: comp.Date,
            Event: comp.Event,
            EventStyleName: comp.EventStyleName,
            EventStyleLen: comp.EventStyleLen,
            EventStyleGender: comp.EventStyleGender,
            EventStyleAge: RelayEventAge(comp.EventStyleAge, swimmerAge),
            PoolType: poolOverride ?? comp.PoolType,
            Position: rHe.Position is int pi ? pi : null,
            Heat: rHe.Heat,
            Lane: rHe.Lane,
            LastName: firstSwimmer.LastName,
            FirstName: firstSwimmer.FirstName,
            LastNameEn: lastNameEn,
            FirstNameEn: firstNameEn,
            BirthYear: firstSwimmer.BirthYear ?? 0,
            Club: firstSwimmer.Club ?? rHe.Club,
            ClubEn: clubEn,
            Time: rHe.Time ?? string.Empty,
            TimeFail: rHe.Time == null,
            TimeFailNote: rHe.TimeFailNote,
            InternationalPoints: rHe.InternationalPoints,
            Note: null,
            IsRelay: true,
            RelayTeamName: rHe.RelayTeamName ?? rHe.Club,
            RelaySwimmersName: swimmerNames,
            RelaySwimmers: rHe.RelaySwimmers,
            EventCategory: NormalizeEventCategory(comp.EventStyleAge, comp.EventStyleGender),
            HeatType: heatType
        );
    }

    private static Result CreateRelayResultBilingual(
        IsrOrgResult rEn, IsrOrgResult rHe,
        IsrOrgCompetitionResult compEn, IsrOrgCompetitionResult compHe,
        string country, int eventYear, bool isMastersFile,
        bool isAward,
        List<RelaySwimmer> relaySwimmers, string? poolOverride, string? heatType)
    {
        var firstSwimmer = relaySwimmers.First();

        var swimmerAge = DetermineAge(eventYear, firstSwimmer.BirthYear ?? 0, compEn.EventStyleAge);
        var swimmerAgeGroup = AgeGroupHelper.GetAgeGroup(swimmerAge);
        var swimmerNames = string.Join(", ", relaySwimmers.Select(s => $"{s.FirstName} {s.LastName}".Trim()));

        return new Result(
            Country: country,
            Competition: compHe.Competition,
            IsMasters: (isMastersFile && swimmerAge >= 25) ? "true" : "false",
            IsAward: isAward,
            AgeGroup: swimmerAgeGroup,
            Date: compEn.Date,
            Event: compEn.Event,
            EventStyleName: compEn.EventStyleName,
            EventStyleLen: compEn.EventStyleLen,
            EventStyleGender: compEn.EventStyleGender,
            EventStyleAge: RelayEventAge(compEn.EventStyleAge, swimmerAge),
            PoolType: poolOverride ?? compEn.PoolType,
            Position: rEn.Position is int pi ? pi : null,
            Heat: rEn.Heat,
            Lane: rEn.Lane,
            LastName: firstSwimmer.LastName,
            FirstName: firstSwimmer.FirstName,
            LastNameEn: string.Empty,
            FirstNameEn: string.Empty,
            BirthYear: firstSwimmer.BirthYear ?? 0,
            Club: firstSwimmer.Club ?? rHe.Club,
            ClubEn: !string.IsNullOrWhiteSpace(rEn.Club) ? rEn.Club : rHe.Club,
            Time: rEn.Time ?? string.Empty,
            TimeFail: string.IsNullOrEmpty(rEn.Time),
            TimeFailNote: rEn.TimeFailNote ?? rHe.TimeFailNote,
            InternationalPoints: rEn.InternationalPoints,
            Note: null,
            IsRelay: true,
            RelayTeamName: rHe.RelayTeamName ?? rEn.RelayTeamName ?? rHe.Club,
            RelaySwimmersName: swimmerNames,
            RelaySwimmers: relaySwimmers,
            EventCategory: NormalizeEventCategory(compEn.EventStyleAge, compEn.EventStyleGender),
            HeatType: heatType
        );
    }
}
