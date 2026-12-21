using Swimm.Domain;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Dtos;
using Swimm.Application.Mapping;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.DataChecks;

/// <summary>
/// Проверки по результатам (docs/data-integrity.md, фаза Д3). Тонкие адаптеры поверх
/// <see cref="IDataQualityService"/> — сама логика выборок остаётся там, в одном месте.
/// </summary>
public sealed class ExactDuplicateCheck(IDataQualityService quality) : IDataCheck
{
    public string Id => "results.exact-duplicate";
    public string Title => "Точные дубликаты результатов";
    public string Description =>
        "Совпадает всё: соревнование, пловец, дисциплина, заплыв, дорожка, время. " +
        "Так не бывает — дорожку в заплыве занимает один пловец один раз. Лечится переимпортом с «удалять лишние».";
    public DataCheckSeverity Severity => DataCheckSeverity.Error;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var res = (await quality.GetResultAnomaliesAsync(ct)).ExactDuplicates;
        return new DataCheckOutcome(res.Total, res.Items
            .Select(r => new DataCheckItem(
                "Result", (int)r.ResultId,
                $"{r.SwimmerName} · {r.Distance} {r.StyleName} · {r.Time} — копий {r.Copies}",
                $"{r.CompetitionName} (#{r.CompetitionId}), заплыв {r.Heat}, дорожка {r.Lane}",
                $"/Admin/Results/Edit?id={r.ResultId}",
                PublicRoutes.Competition(r.CompetitionId)))
            .ToList());
    }
}

/// <summary>
/// Инвариант И4: дистанция вида <c>4X50</c> бывает только у строк с <c>RelayId</c>.
/// Нарушение = личные результаты уехали в эстафетный заплыв (инцидент И-1).
/// </summary>
public sealed class RelayDistanceWithoutRelayCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "results.relay-distance-without-relay";
    public string Title => "Эстафетная дистанция у личного результата";
    public string Description =>
        "У строки дистанция вида 4X50, но она не привязана к эстафете. Обычно это личные " +
        "результаты, уехавшие в чужой заплыв из-за нераспознанного заголовка (инцидент И-1).";
    public DataCheckSeverity Severity => DataCheckSeverity.Error;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var q = db.Results.AsNoTracking()
            .Where(r => r.RelayId == null && r.Distance.ToUpper().Contains("X"));

        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(r => r.Id).Take(50)
            .Select(r => new
            {
                r.Id, r.Distance, r.CompetitionId,
                CompetitionName = r.Competition != null ? r.Competition.Name : "",
                SwimmerName = r.Swimmer != null ? (r.Swimmer.LastName + " " + r.Swimmer.FirstName).Trim() : ""
            })
            .ToListAsync(ct);

        return new DataCheckOutcome(total, items
            .Select(r => new DataCheckItem(
                "Result", (int)r.Id,
                $"{r.SwimmerName} · дистанция {r.Distance} без эстафеты",
                $"{r.CompetitionName} (#{r.CompetitionId})",
                $"/Admin/Results/Edit?id={r.Id}",
                PublicRoutes.Competition(r.CompetitionId)))
            .ToList());
    }
}

/// <summary>Личные результаты без пола (И2): в шапке протокола его не было, у пловца тоже.</summary>
public sealed class NoGenderCheck(IDataQualityService quality) : IDataCheck
{
    public string Id => "results.no-gender";
    public string Title => "Результаты без пола";
    public string Description =>
        "Смешанный заплыв («שומרי שבת») не даёт пола в шапке, а у пловца он неизвестен. " +
        "Кнопка «взять пол с карточек loglig» ставит его сама тем, у кого loglig-id подтверждён " +
        "(после импорта это происходит автоматически, Р125); остальным — кнопками ♂/♀.";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var res = (await quality.GetResultAnomaliesAsync(ct)).NoGender;
        return new DataCheckOutcome(res.Total, res.Items
            .Select(r => new DataCheckItem(
                "Result", (int)r.ResultId,
                $"{r.SwimmerName} · {r.Distance} {r.StyleName}",
                $"{r.CompetitionName} (#{r.CompetitionId})",
                $"/Admin/Swimmers?club={r.SwimmerId}",
                PublicRoutes.Competition(r.CompetitionId),
                // Имя отдельно — его копируют, чтобы найти пловца в интернете; плюс якорь
                // для кнопки «поставить пол» прямо из списка находок.
                SubjectName: r.SwimmerName,
                FixKind: DataCheckFixKinds.SwimmerGender,
                FixEntityId: r.SwimmerId))
            .ToList());
    }
}

/// <summary>
/// Пол личной строки против пола в карточке пловца. Пол человека обязан жить в ОДНОМ месте —
/// в карточке; в строке результата он законен только у эстафет (там это пол команды) и как
/// пол зачёта смешанного заплыва.
///
/// На живой базе 2026-08-23 копии разошлись у 64 пловцов (357 строк), причём в обе стороны:
/// у 46 расходятся ВСЕ строки (карточка досталась по ошибке — женские имена с полом male),
/// у 18 — единичные строки (ошибка в шапке одного протокола, comp 1580). Поэтому находка
/// показывает расклад «мужских/женских строк» и даёт выбрать верный пол: автоматика тут
/// гадать не должна — при 2:2 правды в данных нет.
/// </summary>
public sealed class GenderVsCardCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "results.gender-vs-card";
    public string Title => "Пол результата против карточки пловца";
    public string Description =>
        "У личных строк пловца пол не совпадает с полом в его карточке. Либо в шапке одного " +
        "протокола ошибка, либо пол в карточке проставлен неверно — кнопка выравнивает и то, и другое.";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        // Пол в БД живёт и как male/female, и как M/F — сводим в SQL, иначе половина
        // расхождений окажется мнимой.
        var rows = await db.Results.AsNoTracking()
            .Where(r => r.RelayId == null
                        && (r.Gender == "male" || r.Gender == "female")
                        && (r.Swimmer.Gender == "male" || r.Swimmer.Gender == "female"
                            || r.Swimmer.Gender == "M" || r.Swimmer.Gender == "F"))
            .Select(r => new
            {
                r.SwimmerId,
                RowGender = r.Gender,
                CardGender = r.Swimmer.Gender!,
                SwimmerName = (r.Swimmer.LastName + " " + r.Swimmer.FirstName).Trim(),
                r.Swimmer.BirthYear,
            })
            .ToListAsync(ct);

        var conflicts = rows
            .GroupBy(r => r.SwimmerId)
            .Select(g =>
            {
                var card = Normalize(g.First().CardGender);
                var male = g.Count(r => r.RowGender == "male");
                var female = g.Count(r => r.RowGender == "female");
                var bad = g.Count(r => r.RowGender != card);
                return new
                {
                    SwimmerId = g.Key, g.First().SwimmerName, g.First().BirthYear,
                    Card = card, Male = male, Female = female, Bad = bad, Total = g.Count(),
                };
            })
            .Where(x => x.Bad > 0)
            .OrderByDescending(x => x.Bad)
            .ToList();

        return new DataCheckOutcome(conflicts.Count, conflicts
            .Take(50)
            .Select(x => new DataCheckItem(
                "Swimmer", x.SwimmerId,
                x.Bad == x.Total
                    // Все строки против карточки — почти наверняка врёт карточка.
                    ? $"{x.SwimmerName} ({x.BirthYear}): в карточке {x.Card}, а все {x.Total} заплывов — {(x.Card == "male" ? "женские" : "мужские")}"
                    : $"{x.SwimmerName} ({x.BirthYear}): в карточке {x.Card}, но {x.Bad} из {x.Total} заплывов — {(x.Card == "male" ? "женские" : "мужские")}",
                $"мужских строк {x.Male}, женских {x.Female}",
                $"/Admin/Swimmers?club={x.SwimmerId}",
                PublicRoutes.Swimmer(x.SwimmerId),
                SubjectName: x.SwimmerName,
                FixKind: DataCheckFixKinds.SwimmerGenderAlign,
                FixEntityId: x.SwimmerId))
            .ToList());
    }

    private static string Normalize(string gender) => gender.Trim().ToLowerInvariant() switch
    {
        "m" => "male",
        "f" => "female",
        var g => g,
    };
}

/// <summary>
/// Пол в карточке пловца против пола на его карточке loglig (Р125). Сеть не трогает: сравнивает с
/// последним ответом карточки из общего места <c>Sys_SwimmerLogligClubs</c> (его пишут сверка клуба,
/// кнопки /Admin/Clubs, импорт и шаг «пол с карточек loglig»).
///
/// Только показывает. Пустой пол берёт с loglig <c>LogligCardGenderService</c>, а УЖЕ проставленный
/// не перезаписывает никто: расхождение значит либо ошибку у нас, либо ошибку в регистрации на
/// loglig, либо чужую карточку под этим loglig-id — решает человек. Соседняя
/// <see cref="GenderVsCardCheck"/> — про другое: строки результатов против НАШЕЙ карточки.
/// </summary>
public sealed class GenderVsLogligCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "swimmers.gender-vs-loglig";
    public string Title => "Пол пловца против карточки loglig";
    public string Description =>
        "У пловца пол в нашей карточке не тот, что на его карточке loglig (подтверждённый loglig-id, " +
        "имя и год совпали). Сам ничего не чинит и на loglig не ходит — сравнивает с последним " +
        "сохранённым ответом карточки. Открой обе карточки: ошибка у нас — поправь пол пловцу; " +
        "ошибка на loglig или привязан чужой loglig-id — «Принять» либо отвязать.";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var pairs = await (
            from c in db.SwimmerLogligClubs.AsNoTracking()
            join s in db.Swimmers.AsNoTracking() on c.SwimmerId equals s.Id
            where c.Gender != null && c.CardName != null
                  && s.LogligIdStatus == "Verified" && s.LogligId == c.LogligId
                  && s.Gender != null && s.Gender != ""
            select new
            {
                s.Id, s.FirstName, s.LastName, s.BirthYear, s.Gender,
                c.LogligId, CardGender = c.Gender, c.CardName, c.CardBirthYear,
            }).ToListAsync(ct);

        var conflicts = pairs
            .Where(p => LogligCardGenderRule.ToSwimmerGender(p.Gender) is { } ours && ours != p.CardGender)
            // Чужая карточка под этим id — другая болезнь; здесь только «тот же человек, пол разный».
            .Where(p => LogligCardGenderRule.SamePerson(
                new CardGenderSwimmer(null, p.LogligId, "Verified",
                    LogligClient.NameTokens($"{p.FirstName} {p.LastName}"), p.BirthYear),
                new CardGenderAnswer(LogligClient.NameTokens(p.CardName!), p.CardBirthYear, p.CardGender)))
            .OrderBy(p => p.Id)
            .ToList();

        return new DataCheckOutcome(conflicts.Count, conflicts
            .Take(50)
            .Select(p => new DataCheckItem(
                "Swimmer", p.Id,
                $"{(p.LastName + " " + p.FirstName).Trim()} ({p.BirthYear}): у нас {p.Gender}, на loglig {p.CardGender}",
                $"карточка loglig #{p.LogligId} «{p.CardName}» — https://loglig.com:2053/Players/Details/{p.LogligId}",
                $"/Admin/Swimmers?club={p.Id}",
                PublicRoutes.Swimmer(p.Id),
                SubjectName: (p.LastName + " " + p.FirstName).Trim()))
            .ToList());
    }
}

/// <summary>
/// Р126: пол с карточки loglig ждёт решения человека. Автоматика (кнопка «взять пол с карточек
/// loglig», шаг после импорта) такие случаи пропускает: проставление изменило бы что-то серьёзное
/// (<see cref="GenderImpactRules"/>) либо заплывами не подтверждено, что карточка — того же
/// человека. Сеть не трогает: считает по сохранённым ответам карточек и текущей базе, поэтому
/// перечень последствий всегда свежий.
/// </summary>
public sealed class GenderFromLogligReviewCheck(LogligGenderReviewFinder genders) : IDataCheck
{
    public string Id => "swimmers.gender-from-loglig-review";
    public string Title => "Пол с loglig ждёт ручной проверки";
    public string Description =>
        "У пловца пол не указан, а на его карточке loglig он есть — но сам сайт его не проставил: " +
        "от этого изменился бы рекорд, место, медаль, очки или топ (перечень — в находке), либо " +
        "не удалось подтвердить заплывами, что карточка loglig — того же человека. «Проставить» — " +
        "записать пол с карточки осознанно (в журнале останется «подтвердил человек», производные " +
        "величины соревнований пересчитаются); «Оставить как есть» — пол остаётся пустым.";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var reviews = await genders.GetPendingAsync(ct);
        return new DataCheckOutcome(reviews.Count, reviews
            .Take(50)
            .Select(r => new DataCheckItem(
                "Swimmer", r.SwimmerId,
                GenderImpactRules.ReviewMessage(r.SwimmerName, r.BirthYear, r.Gender, r.Reasons.Count),
                GenderImpactRules.ReviewDetails(r.LogligId, r.Reasons),
                $"/Admin/Swimmers?club={r.SwimmerId}",
                PublicRoutes.Swimmer(r.SwimmerId),
                SubjectName: r.SwimmerName,
                FixKind: DataCheckFixKinds.SwimmerGenderLogligReview,
                FixEntityId: r.SwimmerId))
            .ToList());
    }
}

/// <summary>FK-аномалии: результат ссылается на несуществующего пловца или клуб.</summary>
public sealed class FkAnomalyCheck(IDataQualityService quality) : IDataCheck
{
    public string Id => "results.fk-anomaly";
    public string Title => "Битые ссылки результатов";
    public string Description => "Результат ссылается на несуществующего пловца или клуб. В проде ожидаемо пусто — целостность держит FK.";
    public DataCheckSeverity Severity => DataCheckSeverity.Error;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var res = (await quality.GetResultAnomaliesAsync(ct)).FkAnomalies;
        return new DataCheckOutcome(res.Total, res.Items
            .Select(r => new DataCheckItem(
                "Result", (int)r.ResultId,
                $"результат #{r.ResultId}: пловец {r.SwimmerId}, клуб {r.ClubId}",
                $"соревнование #{r.CompetitionId}",
                $"/Admin/Results/Edit?id={r.ResultId}",
                PublicRoutes.Competition(r.CompetitionId)))
            .ToList());
    }
}

/// <summary>Эстафеты без единого участника — состав потерян при разборе.</summary>
public sealed class EmptyRelayCheck(IDataQualityService quality) : IDataCheck
{
    public string Id => "relays.empty";
    public string Title => "Эстафеты без состава";
    public string Description => "У эстафеты нет ни одной ноги (RelayMembers). Состав не разобрался — заплыв виден только «владельцу» строки.";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var res = (await quality.GetResultAnomaliesAsync(ct)).EmptyRelays;
        return new DataCheckOutcome(res.Total, res.Items
            .Select(r => new DataCheckItem(
                "Relay", r.RelayId,
                $"эстафета #{r.RelayId} без состава",
                $"соревнование #{r.CompetitionId}",
                null,
                PublicRoutes.Competition(r.CompetitionId)))
            .ToList());
    }
}

/// <summary>
/// Сессии одного заплыва склеены в одно событие: пловец встречается в дисциплине ДВАЖДЫ,
/// и обе строки — полноценные результаты (место + время).
///
/// Откуда берётся. Чемпионаты формата «мокдамот и финал» (регламент, например loglig doc 3311)
/// разыгрывают ДВА самостоятельных зачёта: утренние заплывы по возрастным группам и вечерний
/// финал. Официально оба дают медали и клубные очки — в live-зачёте loglig это два разных
/// события (<c>AthleticsDisciplineResults/{id}</c>). А PDF-экспорт, из которого мы импортируем,
/// печатает их ОДНИМ списком, пересортированным по времени, и слова «מוקדמות»/«גמר» в файле
/// нет. Из-за этого финалист занимает в нашей таблице сразу два места подряд (1-е и 2-е),
/// а очки и медали считаются один раз вместо двух: у соревнования 1581 зачёт 29 200 против
/// официальных 40 575.
///
/// ⚠ Калибровка. Требуем у ОБЕИХ строк место и время — иначе проверка ловила бы законное
/// «протокол напечатал и снятие (NS/DQ), и результат», которым занимается
/// <see cref="UpsertKeyCollisionCheck"/>. С этим условием на живой базе находятся ровно два
/// соревнования: 1581 (747 заплывов) и 1526 (2 строки с ОДИНАКОВЫМ временем на разных
/// дорожках — другая болезнь, но тоже требует человека).
///
/// Находка — на СОРЕВНОВАНИЕ, а не на пловца: чинится оно целиком (перетягиванием из
/// другого источника), и 747 отдельных находок только утопили бы /Admin/Health.
/// Проверка ставит диагноз, лечение — отдельное осознанное действие.
/// </summary>
public sealed class MergedSessionsCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "results.merged-sessions";
    public string Title => "Сессии склеены: пловец дважды в одной дисциплине";
    public string Description =>
        "В одной дисциплине у пловца две строки, и обе — с местом и временем. Так выглядит " +
        "чемпионат «мокдамот и финал», у которого PDF-экспорт слил утреннюю и вечернюю сессии " +
        "в один список: официально это два зачёта с отдельными медалями и очками, а у нас один. " +
        "Места в таблице идут подряд у одного человека, клубный зачёт занижен. Лечится " +
        "перетягиванием соревнования из пособытийного источника loglig. Заплывы разной " +
        "ПРОГРАММЫ (EventCategory — «שומרי שבת», para, open) сюда не попадают: одна попытка " +
        "в двух зачётах — это не склейка.";
    public DataCheckSeverity Severity => DataCheckSeverity.Error;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        // Разметки сессий нет ни в каком виде: HeatType (наш вывод об отборе) и Round
        // (раунд из источника) пусты. Если хоть одно проставлено — строки различимы, и это
        // не наш случай. Эстафеты исключены: там «дважды» законно (две команды клуба).
        //
        // EventCategory входит в ключ по той же причине: это ПРОГРАММА заплыва, и разная
        // программа — законно разные заплывы. Живой случай — comp 1526: заплыв соблюдающих
        // субботу («שומרי שבת», mix-shabbat) печатается и в своём зачёте, и в возрастном,
        // одним и тем же временем. Одна попытка в двух зачётах — не склейка сессий, а
        // ровно то, ради чего EventCategory и заведена.
        var dupes = await db.Results.AsNoTracking()
            .Where(r => r.RelayId == null && r.HeatType == null && r.Round == null
                        && r.Position != null && r.TimeMillisecond != null)
            .GroupBy(r => new
            {
                r.CompetitionId, r.StyleId, r.Distance, r.Gender, r.EventStyleAge,
                r.EventCategory, r.SwimmerId
            })
            .Where(g => g.Count() > 1)
            .Select(g => new { g.Key.CompetitionId, Rows = g.Count() })
            .ToListAsync(ct);

        if (dupes.Count == 0) return DataCheckOutcome.Empty;

        var byComp = dupes
            .GroupBy(d => d.CompetitionId)
            .Select(g => new { CompetitionId = g.Key, Swims = g.Count(), Rows = g.Sum(x => x.Rows) })
            .OrderByDescending(x => x.Swims)
            .ToList();

        var ids = byComp.Select(c => c.CompetitionId).Take(50).ToList();
        var comps = await db.Competitions.AsNoTracking()
            .Where(c => ids.Contains(c.Id))
            .Select(c => new { c.Id, c.Name, c.Date })
            .ToDictionaryAsync(c => c.Id, ct);

        return new DataCheckOutcome(byComp.Count, byComp
            .Take(50)
            .Select(c => new DataCheckItem(
                "Competition", c.CompetitionId,
                $"{comps.GetValueOrDefault(c.CompetitionId)?.Name ?? $"#{c.CompetitionId}"} — " +
                $"заплывов с дублем {c.Swims}, строк {c.Rows}",
                comps.GetValueOrDefault(c.CompetitionId)?.Date ?? string.Empty,
                $"/Admin/Competitions?q={c.CompetitionId}",
                PublicRoutes.Competition(c.CompetitionId)))
            .ToList());
    }
}

/// <summary>
/// Наш клубный зачёт разошёлся с ОФИЦИАЛЬНЫМ построчно.
///
/// У соревнований, затянутых из пособытийного источника loglig, рядом с каждым заплывом
/// лежит <c>Results.OfficialClubPoints</c> — сколько очков за него начислила сама федерация.
/// Проверка считает наши очки тем же движком, что и витрина
/// (<see cref="PointRulesClubsScoring.RelayPointsFor"/> по привязанному правилу), и сравнивает.
///
/// Зачем. Раньше расхождение было видно только суммой («39 562 против 40 575»), и разбирать
/// его приходилось раскопками. Сверка 1581 нашла −131 очко, размазанные по 223 строкам В ОБЕ
/// СТОРОНЫ: организатор решает, кто получает очки, по СЕКЦИИ протокола, а не по раунду —
/// у взрослых 19-99 платят мокдамот, секция «כללי» не платит вовсе (docs/data-integrity.md §10).
/// Правилами это не выводится, поэтому эталон и хранится построчно.
///
/// Находка — на СОРЕВНОВАНИЕ: чинится оно целиком (правилом, привязкой или решением
/// «расходится, принято»), а сотни строк утопили бы /Admin/Health.
/// </summary>
public sealed class OfficialClubPointsMismatchCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "results.official-club-points-mismatch";
    public string Title => "Клубные очки расходятся с официальными";
    public string Description =>
        "У соревнования есть официальные клубные очки построчно (пособытийный источник loglig), " +
        "и наш расчёт по правилу с ними не совпал. Обычная причина — регламентная тонкость, " +
        "которую движок правил не выводит из места: какие секции протокола вообще оплачиваются. " +
        "Сравниваются только строки С эталоном: у эстафет он появляется после ремонта полос " +
        "(--pull-relays), у остальных — после пособытийного импорта. Лечится правкой правила, " +
        "привязки — либо решением «расходится, принято как есть». Соревнования без официального " +
        "зачёта (клубные очки «Unofficial», Р80) не сверяются — сверять не с чем (Р106).";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var homeCountryId = await HomeCountry.IdAsync(db.Countries, ct);
        var rows = await db.Results.AsNoTracking()
            .Where(r => r.OfficialClubPoints != null)
            // Клубные очки «Unofficial» (Р80, Competition.IsClubPointsUnofficial): зачёта у
            // организатора нет — сверять наш расчёт не с чем, хотя построчные очки loglig есть
            // (Р106, 19.11.2026: 12 ложных находок — чемпионаты зима-2024 и лето-2025, Эйлат-2026).
            // Вручную привязанное правило признак снимает: это наша шкала из регламента, и
            // построчные очки loglig её проверяют — такие соревнования проверка смотрит.
            .Where(r => !(r.Competition!.PointRuleClubsId == null
                          && (r.Competition.HasOfficialClubStanding == false
                              || (r.Competition.HasOfficialClubStanding == null && r.Competition.ClubPointsDisabled))))
            .Select(r => new
            {
                r.Id,
                r.CompetitionId,
                CompetitionName = r.Competition!.Name,
                r.Competition.Date,
                r.Competition.IsMasters,
                RuleId = r.Competition.PointRuleClubsId,
                CountryId = r.Competition.CountryId ?? homeCountryId,
                r.Position,
                r.HeatType,
                r.Round,
                r.TimeFail,
                IsRelay = r.RelayId != null,
                Official = r.OfficialClubPoints!.Value
            })
            .ToListAsync(ct);

        if (rows.Count == 0) return DataCheckOutcome.Empty;

        var rules = await db.PointRulesClubs.AsNoTracking().Include(r => r.Entries).ToListAsync(ct);

        // Правило «по заплыву целиком» (схема Красного моря) — по всем участникам заплыва.
        var contextPoints = await ContextClubPoints.LoadAsync(db.Results, rules,
            ContextClubPoints.CompetitionsNeedingContext(rules, rows
                .Select(r => (r.CompetitionId, r.RuleId, r.IsMasters, ParseDate(r.Date), r.CountryId))
                .Distinct()), homeCountryId, ct);

        var findings = new List<(int CompetitionId, string Name, string Date, int Ours, int Official, int Rows)>();
        foreach (var group in rows.GroupBy(r => r.CompetitionId))
        {
            var head = group.First();
            var rule = CompetitionRuleResolver.Resolve(
                rules, head.RuleId, head.IsMasters, ParseDate(head.Date), head.CountryId);

            var ours = 0;
            var official = 0;
            var mismatched = 0;
            foreach (var r in group)
            {
                // Ровно как на витрине: место prelim-заплыва очков не приносит (Р34),
                // общий финал «כללי» — тоже (Р43).
                var scoringPlace = r.HeatType == "prelim" || r.HeatType == "extra"
                                   || r.Round == ResultRounds.FinalOpen
                    ? null
                    : r.Position;
                var mine = PointRulesClubsScoring.NeedsContext(rule)
                    ? contextPoints.GetValueOrDefault(r.Id)
                    : PointRulesClubsScoring.RelayPointsFor(rule, scoringPlace, r.TimeFail, r.IsRelay);
                ours += mine;
                official += r.Official;
                if (mine != r.Official) mismatched++;
            }

            if (mismatched > 0)
                findings.Add((group.Key, head.CompetitionName, head.Date, ours, official, mismatched));
        }

        if (findings.Count == 0) return DataCheckOutcome.Empty;

        return new DataCheckOutcome(findings.Count, findings
            .OrderByDescending(f => Math.Abs(f.Ours - f.Official))
            .Take(50)
            .Select(f => new DataCheckItem(
                "Competition", f.CompetitionId,
                $"{f.Name}: наши {f.Ours}, официальные {f.Official} " +
                $"({(f.Ours - f.Official > 0 ? "+" : string.Empty)}{f.Ours - f.Official}), " +
                $"строк с расхождением {f.Rows}",
                f.Date,
                $"/Admin/Competitions?q={f.CompetitionId}",
                PublicRoutes.Competition(f.CompetitionId)))
            .ToList());
    }

    /// <summary>Дата соревнования хранится строкой «dd/MM/yyyy»; неразобранная — минимальная.</summary>
    private static DateOnly ParseDate(string date) =>
        DateOnly.TryParseExact(date, "dd/MM/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d
            : DateOnly.MinValue;
}
