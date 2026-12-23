using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services.DataChecks;

/// <summary>
/// Инвариант И8: строки должны быть РАЗЛИЧИМЫ для переимпорта.
///
/// ⚠ Калибровка (важная): ключ upsert сам по себе (<c>ResultMatcher.KeyOfPersisted</c> —
/// соревнование, стиль, дистанция, пол, заплыв, дорожка, эстафета?, РАУНД) совпадает МАССОВО
/// и это норма: заплывы нумеруются внутри возрастной ступени, поэтому «100 комплекс, заплыв 1,
/// дорожка 4» законно встречается в ступенях 8, 9-10, 11-12 у разных пловцов. На живой базе
/// таких групп 8071 — если бы проверка ловила их, реестр кричал бы волком.
///
/// Матчер не зря берёт вторым дискриминатором SwimmerId, поэтому и проверка смотрит на
/// ключ ВМЕСТЕ с пловцом: неразличимы лишь строки одного и того же человека. На живой базе
/// таких 16 — и там есть на что посмотреть (одна строка NS, вторая с временем).
///
/// Дискриминатор матчера — не только пловец, но и состав команды (<see cref="ResultDiscriminator"/>):
/// у клуба бывает две команды в одной дисциплине с одним и тем же пловцом в обеих, и такие
/// строки матчер разводит. Проверка повторяет это правило — иначе она звала бы человека
/// чинить то, что уже различимо.
///
/// ⚠ Группировка обязана совпадать с ключом <see cref="ResultMatcher.KeyOfPersisted"/> ПЛЮС
/// дискриминатором <see cref="ResultDiscriminator"/> (пловец, состав команды, сессия) ПОЛЕ
/// В ПОЛЕ. Копия
/// уже разъезжалась: <c>Round</c> появился в ключе матчера 2026-08-19, а здесь нет — и
/// проверка объявила неразличимыми 33 законные пары «утро + вечер» одного пловца в comp 1581
/// (заплыв и дорожка совпали случайно, раунды разные). Это дыра №2 из §3: предикат
/// скопирован и живёт своей жизнью. Меняешь ключ матчера — правь здесь же.
/// </summary>
public sealed class UpsertKeyCollisionCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "results.upsert-key-collision";
    public string Title => "Строки неразличимы для переимпорта";
    public string Description =>
        "У одного пловца две строки с одинаковыми соревнованием, дисциплиной, полом, заплывом, " +
        "дорожкой и раундом — переимпорт не может сопоставить их с файлом по отдельности. Бывает " +
        "законно (протокол печатает и снятие, и результат), но при «удалять лишние» такая пара " +
        "ведёт себя непредсказуемо. Ключ upsert не различает программы (EventCategory).";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var groups = db.Results.AsNoTracking()
            .GroupBy(r => new
            {
                r.CompetitionId, r.StyleId, r.Distance, r.Gender,
                r.Heat, r.Lane, IsRelay = r.RelayId != null, Round = r.Round ?? "",
                r.SwimmerId,
                // Сессия — часть ДИСКРИМИНАТОРА матчера (не ключа): prelim/final/extra с одним
                // заплывом и дорожкой он разводит, значит и проверке звать чинить их незачем.
                HeatType = r.HeatType ?? "",
                TeamKey = r.Relay != null ? (r.Relay.SwimmersName ?? r.Relay.TeamName ?? "") : ""
            })
            .Where(g => g.Count() > 1);

        var total = await groups.CountAsync(ct);
        if (total == 0) return DataCheckOutcome.Empty;

        var keys = await groups
            .Select(g => new { FirstId = g.Min(x => x.Id), Copies = g.Count() })
            .OrderBy(x => x.FirstId).Take(50).ToListAsync(ct);

        var ids = keys.Select(k => k.FirstId).ToList();
        var rows = await db.Results.AsNoTracking()
            .Where(r => ids.Contains(r.Id))
            .Select(r => new
            {
                r.Id, r.CompetitionId,
                CompetitionName = r.Competition != null ? r.Competition.Name : "",
                SwimmerName = r.Swimmer != null ? (r.Swimmer.LastName + " " + r.Swimmer.FirstName).Trim() : "",
                StyleName = r.Style != null ? r.Style.Name : "",
                r.Distance, r.Heat, r.Lane
            })
            .ToListAsync(ct);

        var copies = keys.ToDictionary(k => k.FirstId, k => k.Copies);
        return new DataCheckOutcome(total, rows
            .OrderBy(r => r.Id)
            .Select(r => new DataCheckItem(
                "Result", (int)r.Id,
                $"{r.SwimmerName} · {r.Distance} {r.StyleName} · заплыв {r.Heat}/{r.Lane} — строк {copies.GetValueOrDefault(r.Id)}",
                $"{r.CompetitionName} (#{r.CompetitionId})",
                $"/Admin/Results/Edit?id={r.Id}",
                PublicRoutes.Competition(r.CompetitionId)))
            .ToList());
    }
}

/// <summary>
/// Инвариант И3: у эстафетной строки пол — это пол ЗАПЛЫВА (в миксе <c>mixed</c>), а не пол
/// первой ноги. Нарушение — в составе есть нога, чей пол в карточке ПРОТИВОПОЛОЖЕН полу
/// заплыва: либо состав смешанный (так выглядел бы возврат бага, из-за которого переимпорт
/// наплодил дубликаты эстафет, инцидент И-4), либо вся команда другого пола (22.09.2026: четверо
/// мальчиков «מעלה אדומים» в женской 4×50 — ошибка организатора, в PDF loglig так и стоит).
/// Старые <c>M</c>/<c>F</c> в карточках — тот же пол.
/// </summary>
public sealed class RelayGenderFromLegCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "relays.gender-conflict";
    public string Title => "Состав эстафеты противоречит полу заплыва";
    public string Description =>
        "Заплыв помечен конкретным полом, а у кого-то из состава в карточке противоположный. " +
        "Причины: ноги привязались к однофамильцам другого пола (частое при разборе EN-протоколов), " +
        "пол взят с первой ноги вместо пола заплыва (Gender входит в ключ upsert — инцидент И-4), " +
        "неверный пол в карточке или команда стоит не в своём событии у самого организатора.";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var query = db.Results.AsNoTracking()
            .Where(r => r.RelayId != null && (r.Gender == "male" || r.Gender == "female"))
            .Select(r => new
            {
                r.Id, r.Gender, r.Distance, r.CompetitionId,
                CompetitionName = r.Competition != null ? r.Competition.Name : "",
                ClubName = r.Club != null ? r.Club.Name : "",
                Legs = db.RelayMembers.Count(m => m.RelayId == r.RelayId),
                Opposite = db.RelayMembers.Count(m => m.RelayId == r.RelayId
                    && (r.Gender == "male"
                        ? m.Swimmer!.Gender == "female" || m.Swimmer!.Gender == "F"
                        : m.Swimmer!.Gender == "male" || m.Swimmer!.Gender == "M")),
            })
            .Where(x => x.Opposite > 0);

        var total = await query.CountAsync(ct);
        var suspicious = await query.OrderBy(x => x.Id).Take(50).ToListAsync(ct);

        return new DataCheckOutcome(total, suspicious
            .Select(r => new DataCheckItem(
                "Result", (int)r.Id,
                r.Opposite == r.Legs
                    ? $"{r.ClubName} · {r.Distance} — помечена {r.Gender}, а весь состав другого пола"
                    : $"{r.ClubName} · {r.Distance} — помечена {r.Gender}, состав смешанный",
                $"{r.CompetitionName} (#{r.CompetitionId})",
                $"/Admin/Results/Edit?id={r.Id}",
                PublicRoutes.Competition(r.CompetitionId)))
            .ToList());
    }
}

/// <summary>
/// Два дня одного события с одинаковой датой — почти всегда след дубля: тот же протокол
/// заехал дважды (инцидент И-3). Внутри события даты дней уникальны по смыслу, на этом
/// же стоит идентичность Д2.
/// </summary>
public sealed class DuplicateEventDayCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "competitions.duplicate-day";
    public string Title => "Два дня события на одну дату";
    public string Description =>
        "У многодневного события два соревнования с одной и той же датой. Обычно это дубль " +
        "после переимпорта. На уникальности даты внутри события стоит сопоставление по compID (Д2).";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var dupes = await db.Competitions.AsNoTracking()
            .Where(c => c.EventId != null)
            .GroupBy(c => new { c.EventId, c.Date })
            .Where(g => g.Count() > 1)
            .Select(g => new { g.Key.EventId, g.Key.Date, Ids = g.Select(x => x.Id).ToList() })
            .Take(50)
            .ToListAsync(ct);

        return new DataCheckOutcome(dupes.Count, dupes
            .Select(d => new DataCheckItem(
                "CompetitionEvent", d.EventId,
                $"событие #{d.EventId}: дата {d.Date} у соревнований {string.Join(", ", d.Ids)}",
                null,
                Swimm.Application.Mapping.CompetitionListUrl.AllSeasonsHref, // весь список, не текущий месяц
                // На публичной стороне события нет — ведём на первый из спорных дней.
                PublicRoutes.Competition(d.Ids.First())))
            .ToList());
    }
}

/// <summary>Соревнование без единого результата — пустая карточка в справочнике.</summary>
public sealed class EmptyCompetitionCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "competitions.empty";
    public string Title => "Соревнования без результатов";
    public string Description =>
        "Карточка есть, результатов нет: импорт не дошёл или соревнование заведено вручную. " +
        "Либо затянуть протокол, либо удалить карточку.";
    public DataCheckSeverity Severity => DataCheckSeverity.Info;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var empty = await db.Competitions.AsNoTracking()
            .Where(c => !db.Results.Any(r => r.CompetitionId == c.Id))
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.Name, c.Date })
            .Take(50)
            .ToListAsync(ct);

        return new DataCheckOutcome(empty.Count, empty
            .Select(c => new DataCheckItem(
                "Competition", c.Id, $"{c.Name} · {c.Date}", null, $"/Admin/Competitions/Edit?id={c.Id}",
                PublicRoutes.Competition(c.Id)))
            .ToList());
    }
}

/// <summary>
/// Бассейн соревнования вне справочника длин. CHECK WK1 держит только «у бассейна длина не
/// пуста», белого списка в СУБД нет — мусор вроде <c>openm</c> (старая нормализация дописывала
/// «m» к чему угодно) или опечатка проходят. Такое соревнование не получает ни роли зачёта, ни
/// уровней, ни рекордов и при переимпорте промахивается мимо ключа идентичности.
/// </summary>
public sealed class CompetitionPoolTypeUnknownCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "competitions.pool-type-unknown";
    public string Title => "Бассейн соревнования вне справочника";
    public string Description =>
        "У соревнования-бассейна длина не 25m и не 50m (или у открытой воды длина не пуста). " +
        "Уровни, рекорды и роль зачёта такому старту не посчитать, а переимпорт заведёт дубль. " +
        "Исправить на странице соревнования: «Бассейн / площадка».";
    public DataCheckSeverity Severity => DataCheckSeverity.Error;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var pools = PoolTypes.All.ToList();
        var bad = await db.Competitions.AsNoTracking()
            .Where(c => (c.WaterKind == WaterKinds.Pool && !pools.Contains(c.PoolType))
                        || (c.WaterKind == WaterKinds.OpenWater && c.PoolType != "")
                        || (c.WaterKind != WaterKinds.Pool && c.WaterKind != WaterKinds.OpenWater))
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.Name, c.Date, c.PoolType, c.WaterKind })
            .Take(50)
            .ToListAsync(ct);

        return new DataCheckOutcome(bad.Count, bad
            .Select(c => new DataCheckItem(
                "Competition", c.Id, $"{c.Name} · {c.Date}", $"площадка «{c.WaterKind}», бассейн «{c.PoolType}»",
                $"/Admin/Competitions/Edit?id={c.Id}", PublicRoutes.Competition(c.Id)))
            .ToList());
    }
}

/// <summary>
/// Площадка спорит с названием — в обе стороны (<see cref="WaterKinds.IsOpenWaterName"/>):
/// (а) в названии «מים פתוחים» / «open water», а соревнование записано бассейном — у морских
/// заплывов появятся бассейновые уровни и рекорды; (б) соревнование — открытая вода, а название
/// об этом не говорит. Вторая половина важнее: курс входит в ключ идентичности, и переимпорт
/// без явного выбора площадки решит по названию «бассейн» и промахнётся мимо ключа.
/// Info: помеченное руками вопреки названию может быть верным — тогда «принять как есть».
/// </summary>
public sealed class CompetitionWaterKindNameMismatchCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "competitions.water-kind-name-mismatch";
    public string Title => "Площадка соревнования спорит с названием";
    public string Description =>
        "Название говорит «открытая вода», а площадка — бассейн, или наоборот. Площадка входит в " +
        "ключ соревнования: при переимпорте такой старт может не узнать сам себя. Проверить " +
        "«Бассейн / площадка» на странице соревнования; если всё верно — принять как есть.";
    public DataCheckSeverity Severity => DataCheckSeverity.Info;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        // Соревнований сотни — сверяем в памяти тем же правилом, что импорт и превью.
        var all = await db.Competitions.AsNoTracking()
            .OrderBy(c => c.Id)
            .Select(c => new { c.Id, c.Name, c.SubName, c.Date, c.WaterKind })
            .ToListAsync(ct);

        var bad = all
            .Select(c => new
            {
                c.Id, c.Name, c.Date,
                IsOpenWater = WaterKinds.IsOpenWater(c.WaterKind),
                NameSaysOpenWater = WaterKinds.IsOpenWaterName(c.Name) || WaterKinds.IsOpenWaterName(c.SubName),
            })
            .Where(c => c.IsOpenWater != c.NameSaysOpenWater)
            .ToList();

        return new DataCheckOutcome(bad.Count, bad.Take(50)
            .Select(c => new DataCheckItem(
                "Competition", c.Id, $"{c.Name} · {c.Date}",
                c.IsOpenWater ? "площадка — открытая вода, а в названии этого нет" : "в названии открытая вода, а площадка — бассейн",
                $"/Admin/Competitions/Edit?id={c.Id}", PublicRoutes.Competition(c.Id)))
            .ToList());
    }
}

/// <summary>
/// Один пловец за ДВА клуба в одном соревновании — почти всегда два разных человека,
/// склеенных в одну запись (инцидент И-11). Ключ матчинга импорта — «фамилия|имя|год», без
/// клуба и без внешнего id, поэтому тёзки одного года рождения склеиваются автоматически.
///
/// Смотрим по соревнованию, а не по дате: в один день бывают разные старты, а внутри одного
/// соревнования пловец представляет ровно один клуб. Эстафеты исключены — там клуб стоит
/// у строки команды, а ноги принадлежат разным людям.
///
/// ⚠ Диагноз, а не лечение: разделять пловцов надо руками, сверяясь с внешним источником
/// (loglig), иначе есть риск разрезать по клубу того, кто просто сменил клуб.
/// </summary>
public sealed class SwimmerTwoClubsInCompetitionCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "swimmers.two-clubs-in-competition";
    public string Title => "Пловец за два клуба в одном соревновании";
    public string Description =>
        "В одном соревновании у пловца результаты за разные клубы. Обычно это два тёзки одного "
        + "года рождения, склеенные импортом в одну запись: их личные рекорды и карточка "
        + "перемешаны. Разделять руками, сверяясь с loglig.";
    public DataCheckSeverity Severity => DataCheckSeverity.Error;

    /// <summary>
    /// Псевдоклуб, который импорт ставит строке без клуба в протоколе (то же имя, что
    /// <c>JsonImportService.NoClubName</c>). Это отсутствие клуба, а не второй клуб: пловец с
    /// «No club» на 100 и «הפועל ירושלים» на 200 одного старта — один человек (מירוצ׳ניק,
    /// זורבלוב после склейки 06.10.2026 подняли две ложные ошибки).
    /// </summary>
    internal const string NoClubName = "No club";

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        // Канонизируем клуб: у склеенного остаётся «надгробие» (MergedIntoId), и без этого
        // один и тот же клуб выглядел бы как два.
        var rows = await db.Results.AsNoTracking()
            .Where(r => r.RelayId == null && r.Club.Name != NoClubName)
            .Select(r => new
            {
                r.SwimmerId,
                r.CompetitionId,
                ClubId = r.Club.MergedIntoId ?? r.ClubId,
                ClubName = r.Club.Name,
                SwimmerName = (r.Swimmer.LastName + " " + r.Swimmer.FirstName).Trim(),
                r.Swimmer.BirthYear,
                CompetitionName = r.Competition.Name,
                CompetitionDate = r.Competition.Date
            })
            .ToListAsync(ct);

        var bad = rows
            .GroupBy(x => new { x.SwimmerId, x.CompetitionId })
            .Where(g => g.Select(x => x.ClubId).Distinct().Count() > 1)
            .Select(g => new
            {
                g.Key.SwimmerId,
                First = g.First(),
                Clubs = string.Join(" | ", g.Select(x => x.ClubName).Distinct().OrderBy(n => n))
            })
            .OrderBy(x => x.SwimmerId)
            .ToList();

        if (bad.Count == 0) return DataCheckOutcome.Empty;

        return new DataCheckOutcome(bad.Count, bad
            .Take(50)
            .Select(b => new DataCheckItem(
                "Swimmer", b.SwimmerId,
                $"{b.First.SwimmerName} ({b.First.BirthYear}): {b.Clubs}",
                $"{b.First.CompetitionName} · {b.First.CompetitionDate}",
                $"/Admin/Swimmers?club={b.SwimmerId}",
                PublicRoutes.Swimmer(b.SwimmerId)))
            .ToList());
    }
}

/// <summary>
/// Инвариант: место есть только у ДОПЛЫВШЕГО. У снятых (DQ / NS / DNS) число в первой
/// колонке протокола местом не является — в одном заплыве оно повторяется у разных снятых, —
/// и на витрине выглядит как «#2 🥈» рядом со словом DSQ (инцидент И-18).
///
/// Правило стоит на ЗАПИСИ (`JsonImportService`: `Position = item.TimeFail ? null : …`), а эта
/// проверка ловит то, что могло приехать другим путём: правка в админке, ручной SQL, импорт
/// старой сборкой.
/// </summary>
public sealed class PlaceWithoutTimeCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "results.place-without-time";
    public string Title => "Место у снятого пловца";
    public string Description =>
        "У результата стоит место, хотя заплыв не засчитан (DQ / NS / DNS). Место занимает тот, " +
        "кто доплыл; у снятых число в протоколе местом не является. Лечится переимпортом " +
        "протокола либо правкой строки в админке.";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var query = db.Results.AsNoTracking()
            .Where(r => r.TimeFail && (r.Position != null || r.PositionAgeGroup != null));

        var total = await query.CountAsync(ct);
        if (total == 0) return DataCheckOutcome.Empty;

        var rows = await query
            .OrderBy(r => r.Id)
            .Take(50)
            .Select(r => new
            {
                r.Id,
                r.Position,
                r.PositionAgeGroup,
                r.TimeFailNote,
                r.Distance,
                StyleName = r.Style.Name,
                SwimmerName = r.Swimmer.FirstName + " " + r.Swimmer.LastName,
                r.CompetitionId,
                CompetitionName = r.Competition.Name,
            })
            .ToListAsync(ct);

        return new DataCheckOutcome(total, rows
            .Select(r => new DataCheckItem(
                // Id результата в базе long, а карточка проверки работает с int — так же
                // приводят его соседние проверки по результатам.
                "Result", (int)r.Id,
                $"{r.SwimmerName} · {r.Distance} {r.StyleName} · место {r.Position ?? r.PositionAgeGroup} при «{r.TimeFailNote ?? "DSQ"}»",
                $"{r.CompetitionName} (#{r.CompetitionId})",
                $"/Admin/Results/Edit?id={r.Id}",
                PublicRoutes.Competition(r.CompetitionId)))
            .ToList());
    }
}

/// <summary>
/// Тот же вопрос, что у <see cref="SwimmerTwoClubsInCompetitionCheck"/>, но по РАЗНЫМ дням одного события
/// (Р146): каждый день многодневки — отдельное соревнование, и тёзка, плывший в другой день, туда не попадал.
/// Предупреждение, а не ошибка: тот же признак даёт клуб, напечатанный в разные дни по-разному.
/// </summary>
public sealed class SwimmerTwoClubsInEventCheck(SwimmDbContext db) : IDataCheck
{
    public string Id => "swimmers.two-clubs-in-event";
    public string Title => "Пловец за разные клубы в разные дни события";
    public string Description =>
        "В многодневном событии у пловца результаты за разные клубы в разные дни. Либо это два тёзки "
        + "одного года рождения в одной карточке (разделить, сверяясь с протоколом), либо один клуб "
        + "записан двумя названиями (склеить клубы).";
    public DataCheckSeverity Severity => DataCheckSeverity.Warning;

    public async Task<DataCheckOutcome> RunAsync(CancellationToken ct = default)
    {
        var rows = await db.Results.AsNoTracking()
            .Where(r => r.RelayId == null && r.Competition.EventId != null && !r.Club.IsPseudo
                        && r.Club.Name != SwimmerTwoClubsInCompetitionCheck.NoClubName)
            .Select(r => new
            {
                r.SwimmerId,
                EventId = r.Competition.EventId!.Value,
                r.CompetitionId,
                ClubId = r.Club.MergedIntoId ?? r.ClubId,
            })
            .Distinct()
            .ToListAsync(ct);

        // Два клуба в ОДИН день — находка соседней проверки (ошибка), второй раз её не показываем.
        var bad = rows
            .GroupBy(x => new { x.SwimmerId, x.EventId })
            .Where(g => g.Select(x => x.ClubId).Distinct().Count() > 1
                        && g.GroupBy(x => x.CompetitionId).All(d => d.Select(x => x.ClubId).Distinct().Count() == 1))
            .OrderBy(g => g.Key.SwimmerId).ThenBy(g => g.Key.EventId)
            .Select(g => (g.Key.SwimmerId, g.Key.EventId, ClubIds: g.Select(x => x.ClubId).Distinct().ToList()))
            .ToList();
        if (bad.Count == 0) return DataCheckOutcome.Empty;

        var shown = bad.Take(50).ToList();
        var swimmerIds = shown.Select(b => b.SwimmerId).ToHashSet();
        var eventIds = shown.Select(b => b.EventId).ToHashSet();
        var clubIds = shown.SelectMany(b => b.ClubIds).ToHashSet();
        var swimmers = await db.Swimmers.AsNoTracking().Where(s => swimmerIds.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => $"{(s.LastName + " " + s.FirstName).Trim()} ({s.BirthYear})", ct);
        var events = await db.CompetitionEvents.AsNoTracking().Where(e => eventIds.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, e => e.Name, ct);
        var clubs = await db.Clubs.AsNoTracking().Where(c => clubIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => c.Name, ct);

        return new DataCheckOutcome(bad.Count, shown
            .Select(b => new DataCheckItem(
                "Swimmer", b.SwimmerId,
                $"{swimmers.GetValueOrDefault(b.SwimmerId)}: "
                + string.Join(" | ", b.ClubIds.Select(c => clubs.GetValueOrDefault(c)).OrderBy(n => n, StringComparer.Ordinal)),
                events.GetValueOrDefault(b.EventId) ?? string.Empty,
                $"/Admin/Swimmers?club={b.SwimmerId}",
                PublicRoutes.Swimmer(b.SwimmerId)))
            .ToList());
    }
}
