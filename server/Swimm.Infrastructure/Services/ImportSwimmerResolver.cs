using Microsoft.EntityFrameworkCore;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;
using Swimm.Domain.Entities;
using Swimm.Infrastructure.Data;

namespace Swimm.Infrastructure.Services;

/// <summary>
/// Кто этот пловец: строка протокола → карточка <see cref="Swimmer"/>. Вынесено из
/// <see cref="JsonImportService"/> (08.10.2026, docs/ARCHITECTURE.md §7), где цепочка жила внутри
/// метода импорта на 2600 строк и проверялась только целым импортом. Живёт ОДИН импорт: индексы
/// карточек грузятся в начале и дополняются по ходу, чтобы строки одного файла узнавали
/// пловцов, заведённых этим же файлом.
///
/// Порядок поиска личной строки (каждый следующий — только если предыдущий промахнулся):
/// <list type="number">
///   <item>точный ключ «фамилия|имя|год» (<see cref="SwimmerMatchKey"/>);</item>
///   <item>английское имя строки — среди EN-полей и среди карточек, заведённых латиницей
///     (такие канонизируются: иврит в основные поля, латиница в *En);</item>
///   <item>то же имя с другой границей фамилии (<see cref="SwimmerFullNameKey"/>, И-28);</item>
///   <item>то же со сдвигом границы на шве «имя→фамилия» (<see cref="SwimmerFirstLastKey"/>, И-56);</item>
///   <item>имя латиницей в ивритском протоколе — по английским именам карточек;</item>
///   <item>точное совпадение в базе (карточка вне кэша);</item>
///   <item>другое написание при том же клубе (<see cref="SwimmerSpellingKey"/>, Р79) — кроме двух
///     разных имён в одном файле (<see cref="NoteFileNames"/>, Р121);</item>
///   <item>год со сдвигом на сто лет при том же имени и клубе (<see cref="FindByCenturyShift"/>, Р104);</item>
///   <item>новая карточка.</item>
/// </list>
/// Карточек с точным именем и годом несколько (тёзки уже разведены) — берём ту, чей клуб в строке
/// (<see cref="PickNamesakeAsync"/>). После поиска — страж тёзок (И-11): тот же пловец за другой клуб
/// в том же соревновании или в другой день того же события (Р146) — другой человек, ему своя карточка.
/// Протокол напечатал полную дату рождения — она решает раньше клуба (<see cref="ByBirthDateAsync"/>, Р147).
/// </summary>
internal sealed class ImportSwimmerResolver
{
    private readonly SwimmDbContext _db;
    private readonly List<string> _diagnosticLog;

    private readonly Dictionary<string, Swimmer> _byKey = new();
    // Второй индекс по EN-имени — фоллбек-матчинг для двуязычных/EN-протоколов
    // (Maccabiah-кейс: пловец известен под английским именем).
    private readonly Dictionary<string, Swimmer> _byKeyEn = new();
    // Фоллбек «то же имя, другая граница фамилии» — см. SwimmerFullNameKey.
    private readonly Dictionary<string, Swimmer> _byFullName = new();
    // То же в порядке «имя+фамилия» — см. SwimmerFirstLastKey. null = двое под одним ключом.
    private readonly Dictionary<string, Swimmer?> _byFirstLast = new();
    // Фоллбек «то же имя другим написанием» (כתיב מלא/חסר) — см. SwimmerSpellingKey.
    private readonly Dictionary<string, List<Swimmer>> _bySpelling = new();
    // Имена импортируемого файла: ключ написания → точные имена под ним (точное → как напечатано).
    // Два точных имени под одним ключом — два человека, см. NoteFileNames (Р121).
    private readonly Dictionary<string, Dictionary<string, string>> _fileSpellings = new();

    // Страж тёзок (инцидент И-11, docs/data-integrity.md). Ключ матчинга пловца —
    // «фамилия|имя|годРождения», без клуба и без внешнего id, поэтому два ребёнка-тёзки
    // одного года рождения склеивались в одну запись ВСЕГДА. Признак, что это разные
    // люди: в ОДНОМ соревновании пловец не может выступать за два клуба.
    //   _seenClubInCompetition: (соревнование, пловец) → канонический клуб этого прогона;
    //   _namesakeByClub:        (событие или соревнование, ключ имени, клуб) → выделенный тёзка.
    // Каждый день многодневки — отдельное соревнование, поэтому дни сверяются через событие (Р146):
    //   _events: событие → клубы его пловцов, по базе и по этому прогону.
    private readonly Dictionary<(int CompetitionId, int SwimmerId), int> _seenClubInCompetition = new();
    private readonly Dictionary<(bool IsEvent, int ScopeId, string NameKey, int ClubId), Swimmer> _namesakeByClub = new();
    private readonly Dictionary<int, EventClubs> _events = new();
    private readonly HashSet<string> _fileDates = new(StringComparer.Ordinal);

    // Карточки с одним точным именем и годом: _byKey хранит только первую. Приватные карточки групп сюда не входят.
    private readonly Dictionary<string, List<Swimmer>> _sameName = new();

    // «Тот же клуб» запасных путей: карточка, история за 2 сезона, карточка loglig (Р110).
    private readonly ImportClubEvidence _clubEvidence;

    private ImportSwimmerResolver(SwimmDbContext db, List<string> diagnosticLog, ImportClubEvidence clubEvidence)
    {
        _db = db;
        _diagnosticLog = diagnosticLog;
        _clubEvidence = clubEvidence;
    }

    /// <summary>
    /// Индексы по всем карточкам. Карточки ОТСЛЕЖИВАЮТСЯ: импорт дописывает в них пол, клуб,
    /// страну и EN-имя, изменения уходят общим сохранением.
    /// </summary>
    /// <param name="loglig">Карточка loglig — третье доказательство «того же клуба» (Р110); null — в loglig не ходим.</param>
    /// <param name="logligGap">Пауза между запросами к loglig (тесты — ноль); null — ~1 с, как у сверки Р98.</param>
    public static async Task<ImportSwimmerResolver> LoadAsync(
        SwimmDbContext db, List<string> diagnosticLog, ILogligClient? loglig = null, TimeSpan? logligGap = null,
        int? maxLogligCards = null)
    {
        var resolver = new ImportSwimmerResolver(db, diagnosticLog, new ImportClubEvidence(db, loglig, logligGap, maxLogligCards));
        foreach (var s in await db.Swimmers.ToListAsync())
        {
            resolver._byKey.TryAdd(SwimmerMatchKey(s.LastName, s.FirstName, s.BirthYear), s);
            resolver.AddSameName(s);
            resolver._byFullName.TryAdd(SwimmerFullNameKey(s.LastName, s.FirstName, s.BirthYear), s);
            AddByFirstLast(resolver._byFirstLast, s);
            AddBySpelling(resolver._bySpelling, s);
            if (!string.IsNullOrWhiteSpace(s.LastNameEn))
                resolver._byKeyEn.TryAdd(SwimmerMatchKey(s.LastNameEn, s.FirstNameEn, s.BirthYear), s);
        }
        return resolver;
    }

    /// <summary>
    /// Карточка личной (или эстафетной — по «владельцу» строки) строки протокола. <c>KeyEn</c> —
    /// ключ английского имени строки, если оно есть и отличается от основного; нужен
    /// <see cref="FillEnglishName"/> после того, как импорт дополнит карточку.
    /// </summary>
    public async Task<(Swimmer Swimmer, string? KeyEn)> ResolveAsync(
        ResultJsonItem item, Club? club, int competitionId, int? eventId = null)
    {
        var swimmerKey = SwimmerMatchKey(item.LastName, item.FirstName, item.BirthYear);
        // EN-ключ значим, только если EN-имя реально отличается от основного
        // (двуязычный парсер фоллбечит EN←HE при пустой английской строке).
        var swimmerKeyEn = !string.IsNullOrWhiteSpace(item.LastNameEn)
            ? SwimmerMatchKey(item.LastNameEn, item.FirstNameEn, item.BirthYear)
            : null;
        if (swimmerKeyEn == swimmerKey) swimmerKeyEn = null;

        // Анонимные relay-леги (без имени/фамилии и без года рождения — например,
        // DQ/NS-леги из протоколов, где парсер не смог восстановить личность) все
        // нормализуются в один и тот же пустой ключ. Если пускать их через обычный
        // dedup/кэш, несвязанные леги разных команд/стран схлопываются в один
        // Swimmer (баг: swimmer_id 8243 переиспользовался для легов Israel, USA,
        // Germany, Brazil и "Maccabiah MIX" в одном заезде). Поэтому для таких строк
        // матчинг и кэш полностью пропускаем — каждая строка получает свою запись.
        var isAnonymousSwimmer =
            SwimmerDedupService.Normalize(item.LastName ?? "") == string.Empty &&
            SwimmerDedupService.Normalize(item.FirstName ?? "") == string.Empty;

        Swimmer swimmer;
        if (isAnonymousSwimmer)
        {
            swimmer = new Swimmer
            {
                LastName = item.LastName ?? string.Empty,
                FirstName = item.FirstName ?? string.Empty,
                BirthYear = item.BirthYear ?? 0
            };
            SetEnglishName(swimmer, item);
            _db.Swimmers.Add(swimmer);
            await _db.SaveChangesAsync();
        }
        else if (!_byKey.TryGetValue(swimmerKey, out swimmer!))
        {
            // Фоллбек по EN-имени: пловец с заполненными *En-полями либо созданный
            // из EN-протокола (английское имя в основных полях) — второй случай
            // канонизируем: HE в основные поля, EN в *En.
            if (swimmerKeyEn != null
                && (_byKeyEn.TryGetValue(swimmerKeyEn, out swimmer)
                    || _byKey.TryGetValue(swimmerKeyEn, out swimmer)))
            {
                if (SwimmerMatchKey(swimmer.LastName, swimmer.FirstName, swimmer.BirthYear) == swimmerKeyEn)
                {
                    swimmer.LastName = item.LastName ?? string.Empty;
                    swimmer.FirstName = item.FirstName ?? string.Empty;
                    SetEnglishName(swimmer, item);
                }
            }
            else if (_byFullName.TryGetValue(
                         SwimmerFullNameKey(item.LastName, item.FirstName, item.BirthYear), out swimmer))
            {
                // Тот же человек, разрезанный на имя и фамилию иначе, — не новый пловец.
            }
            else if (FindByFirstLast(_byFirstLast, item.LastName, item.FirstName, item.BirthYear) is { } byFirstLast)
            {
                // Граница сдвинута на шве «имя→фамилия» — так режет стартовый протокол (И-56).
                swimmer = byFirstLast;
                _diagnosticLog.Add(
                    $"Другая граница имени: '{item.LastName} {item.FirstName}' ({item.BirthYear}) узнан как "
                    + $"#{swimmer.Id} '{swimmer.LastName} {swimmer.FirstName}'");
            }
            else
            {
                // Ивритский протокол напечатал имя ЛАТИНИЦЕЙ в основных полях, а EN-полей
                // у строки нет (6595: «Yael Fridland»), — ищем среди английских имён
                // карточек, как у ноги эстафеты. Без этого каждый переимпорт заводил
                // дубль рядом с פרידלנד יעל #7136 (склеивали 06.10 и снова 07.10).
                swimmer = swimmerKeyEn == null && IsLatinName(item.LastName, item.FirstName)
                    ? await FindByEnglishNameAsync(item.LastName, item.FirstName, item.BirthYear)
                    : null;

                // Not in pre-loaded cache — may still exist if duplicate key collision was silenced
                swimmer ??= await _db.Swimmers.FirstOrDefaultAsync(s =>
                    s.LastName == (item.LastName ?? "") &&
                    s.FirstName == (item.FirstName ?? "") &&
                    s.BirthYear == (item.BirthYear ?? 0));

                swimmer ??= await FindBySpellingAsync(item.LastName, item.FirstName, item.BirthYear, club);
                swimmer ??= await FindBySwappedHalvesAsync(item.LastName, item.FirstName, item.BirthYear, club);
                if (swimmer is null && await FindByCenturyShiftAsync(item.LastName, item.FirstName, item.BirthYear, club)
                        is ({ } byCentury, var shift))
                {
                    swimmer = byCentury;
                    // Возраст в строке посчитан из неверного года (2025 − 2046 = −21) — тем же
                    // сдвигом на сто лет. Группу и место не трогаем: они напечатаны (Р76).
                    if (int.TryParse(item.EventStyleAge, out var age))
                        item.EventStyleAge = (age + shift).ToString(System.Globalization.CultureInfo.InvariantCulture);
                }
            }

            if (swimmer == null)
            {
                swimmer = new Swimmer
                {
                    LastName = item.LastName ?? string.Empty,
                    FirstName = item.FirstName ?? string.Empty,
                    BirthYear = item.BirthYear ?? 0
                };
                SetEnglishName(swimmer, item);
                _db.Swimmers.Add(swimmer);
                await _db.SaveChangesAsync();
                AddSameName(swimmer);
                AddBySpelling(_bySpelling, swimmer);
                AddByFirstLast(_byFirstLast, swimmer);
            }

            _byKey[swimmerKey] = swimmer;
            _byFullName.TryAdd(
                SwimmerFullNameKey(swimmer.LastName, swimmer.FirstName, swimmer.BirthYear), swimmer);
        }

        if (!isAnonymousSwimmer) swimmer = await PickNamesakeAsync(swimmerKey, club) ?? swimmer;

        // Полная дата рождения важнее клуба: человек опознан — страж тёзок по клубу не нужен.
        var birthDate = !isAnonymousSwimmer && item.IsRelay != true && item.BirthDate?.Year == item.BirthYear
            ? item.BirthDate : null;
        var knownByDate = false;
        if (birthDate is { } date) (swimmer, knownByDate) = await ByBirthDateAsync(swimmer, swimmerKey, date, item, club);

        // Страж тёзок: тот же пловец уже плыл в ЭТОМ соревновании (или в другой день события) за другой клуб —
        // значит это другой человек с тем же именем и годом рождения (инцидент И-11).
        // Сравниваем канонические клубы: у склеенных клубов остаётся «надгробие»
        // (MergedIntoId), и без канонизации один и тот же клуб выглядел бы как два.
        if (!isAnonymousSwimmer && item.IsRelay != true && club != null && swimmer.Id != 0)
        {
            var canonicalClubId = club.MergedIntoId ?? club.Id;
            var namesakeKey = (eventId is not null, eventId ?? competitionId, swimmerKey, canonicalClubId);
            var ev = eventId is int id && !club.IsPseudo ? await EventAsync(id) : null;

            if (knownByDate)
            {
                // Тот же человек, даже если клуб другой или напечатан иначе.
            }
            else if (_namesakeByClub.TryGetValue(namesakeKey, out var namesake) && !OtherBirthDate(namesake, birthDate))
            {
                swimmer = namesake;
            }
            else
            {
                var sameDay = SeenElsewhere(competitionId, swimmer.Id, canonicalClubId);
                if (sameDay || ev?.Conflicts(swimmer.Id, canonicalClubId, club.Name) == true)
                {
                    // Тёзка уже есть, но его клуб в этот день напечатан чуть иначе — второй раз не заводим.
                    var known = (_sameName.GetValueOrDefault(swimmerKey) ?? [])
                        .Where(s => s.Id != swimmer.Id && !OtherBirthDate(s, birthDate)
                                    && !SeenElsewhere(competitionId, s.Id, canonicalClubId)
                                    && ev?.SwamFor(s.Id, canonicalClubId, club.Name) == true)
                        .Take(2).ToList();
                    if (known.Count == 1)
                    {
                        swimmer = known[0];
                    }
                    else
                    {
                        swimmer = new Swimmer
                        {
                            LastName = item.LastName ?? string.Empty,
                            FirstName = item.FirstName ?? string.Empty,
                            BirthYear = item.BirthYear ?? 0
                        };
                        SetEnglishName(swimmer, item);
                        _db.Swimmers.Add(swimmer);
                        await _db.SaveChangesAsync();
                        AddSameName(swimmer);
                        _diagnosticLog.Add(
                            $"Тёзки: '{item.LastName} {item.FirstName}' ({item.BirthYear}) выступают за разные клубы "
                            + $"в одном {(sameDay ? "соревновании" : "событии, в разные дни")} — "
                            + $"заведена отдельная запись #{swimmer.Id} для '{club.Name}'");
                    }
                    _namesakeByClub[namesakeKey] = swimmer;
                }
            }

            _seenClubInCompetition[(competitionId, swimmer.Id)] = canonicalClubId;
            ev?.Note(swimmer.Id, canonicalClubId, club.Name);
        }

        if (birthDate is not null && swimmer.FullBirthDate is null && swimmer.BirthYear == birthDate.Value.Year)
            swimmer.FullBirthDate = birthDate;

        return (swimmer, swimmerKeyEn);
    }

    private static bool OtherBirthDate(Swimmer s, DateOnly? date) =>
        s.FullBirthDate is { } known && date is { } printed && known != printed;

    /// <summary>
    /// Напечатана полная дата рождения (Р147): карточка с этим именем и этой датой — тот же человек. У найденной
    /// карточки дата ДРУГАЯ — это тёзка: берём карточку без даты с клубом строки, а нет такой — заводим новую.
    /// Дату в журнал импорта не пишем.
    /// </summary>
    private async Task<(Swimmer Swimmer, bool KnownByDate)> ByBirthDateAsync(
        Swimmer found, string nameKey, DateOnly date, ResultJsonItem item, Club? club)
    {
        if (found.FullBirthDate == date) return (found, true);
        var cards = _sameName.GetValueOrDefault(nameKey) ?? [];
        if (cards.FirstOrDefault(s => s.FullBirthDate == date) is { } same) return (same, true);
        if (found.FullBirthDate is not { } known) return (found, false);

        var clubId = club is null || club.IsPseudo ? (int?)null : club.MergedIntoId ?? club.Id;
        // Тот же клуб, и разошёлся только день или только месяц — опечатка в заявке, а не тёзка.
        if (!BirthDateRule.DifferentPeople(known, date, sameClub: clubId != null && found.ClubId == clubId))
            return (found, true);
        var undated = cards.Where(s => s.FullBirthDate is null && clubId != null && s.ClubId == clubId).Take(2).ToList();
        if (undated.Count == 1) return (undated[0], false);

        var swimmer = new Swimmer
        {
            LastName = item.LastName ?? string.Empty,
            FirstName = item.FirstName ?? string.Empty,
            BirthYear = item.BirthYear ?? 0,
            FullBirthDate = date
        };
        SetEnglishName(swimmer, item);
        _db.Swimmers.Add(swimmer);
        await _db.SaveChangesAsync();
        AddSameName(swimmer);
        _diagnosticLog.Add(
            $"Тёзки: '{item.LastName} {item.FirstName}' ({item.BirthYear}) — полная дата рождения другая, чем у #{found.Id}; "
            + $"заведена отдельная запись #{swimmer.Id}");
        return (swimmer, true);
    }

    /// <summary>Даты дней файла (как напечатаны): их прежние строки в базе этот импорт заменяет.</summary>
    public void NoteFileDates(IEnumerable<string?> dates) =>
        _fileDates.UnionWith(dates.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d!));

    private bool SeenElsewhere(int competitionId, int swimmerId, int clubId) =>
        _seenClubInCompetition.TryGetValue((competitionId, swimmerId), out var seen) && seen != clubId;

    private void AddSameName(Swimmer s)
    {
        if (s.PrivateHubGroupId != null) return;
        var key = SwimmerMatchKey(s.LastName, s.FirstName, s.BirthYear);
        if (!_sameName.TryGetValue(key, out var list)) _sameName[key] = list = [];
        list.Add(s);
    }

    /// <summary>
    /// Разведённые тёзки: из нескольких карточек с этим именем и годом — единственная с клубом строки,
    /// сначала по клубу карточки, затем по клубам её личных строк в базе. Иначе каждый следующий старт
    /// второго тёзки ложился бы на первую карточку. null — карточка одна либо клуб не решает.
    /// </summary>
    private async Task<Swimmer?> PickNamesakeAsync(string nameKey, Club? club)
    {
        if (club is null || club.IsPseudo
            || !_sameName.TryGetValue(nameKey, out var cards) || cards.Count < 2) return null;

        var clubId = club.MergedIntoId ?? club.Id;
        var byCard = cards.Where(s => s.ClubId == clubId || s.ClubId == club.Id).Take(2).ToList();
        if (byCard.Count > 0) return byCard.Count == 1 ? byCard[0] : null;

        var ids = cards.Select(s => s.Id).ToList();
        var swam = await _db.Results.AsNoTracking()
            .Where(r => ids.Contains(r.SwimmerId) && r.RelayId == null
                        && (r.ClubId == clubId || r.Club.MergedIntoId == clubId))
            .Select(r => r.SwimmerId).Distinct().ToListAsync();
        return swam.Count == 1 ? cards.First(s => s.Id == swam[0]) : null;
    }

    private async Task<EventClubs> EventAsync(int eventId)
    {
        if (_events.TryGetValue(eventId, out var known)) return known;
        var rows = await _db.Results.AsNoTracking()
            .Where(r => r.Competition.EventId == eventId && r.RelayId == null && !r.Club.IsPseudo)
            .Select(r => new { r.SwimmerId, ClubId = r.Club.MergedIntoId ?? r.ClubId, r.Club.Name, r.Competition.Date })
            .Distinct().ToListAsync();
        var ev = new EventClubs();
        foreach (var r in rows)
            if (_fileDates.Contains(r.Date)) ev.Accept(r.SwimmerId, r.ClubId);
            else ev.Note(r.SwimmerId, r.ClubId, r.Name);
        return _events[eventId] = ev;
    }

    /// <summary>
    /// За кого плыли пловцы одного события. Строки базы за дни, которые файл перезаливает, — не довод
    /// ПРОТИВ (клуб мог быть прочитан неверно), но довод ЗА: пловец с двумя клубами там уже есть —
    /// значит, его таким оставил человек (склейка), и перезалив её не откатывает.
    /// </summary>
    private sealed class EventClubs
    {
        private readonly Dictionary<int, Dictionary<int, string>> _clubs = new();
        private readonly HashSet<(int SwimmerId, int ClubId)> _accepted = [];

        public void Accept(int swimmerId, int clubId) => _accepted.Add((swimmerId, clubId));

        public void Note(int swimmerId, int clubId, string clubName)
        {
            if (!_clubs.TryGetValue(swimmerId, out var clubs)) _clubs[swimmerId] = clubs = new();
            clubs.TryAdd(clubId, clubName);
        }

        public bool SwamFor(int swimmerId, int clubId, string clubName) =>
            _clubs.TryGetValue(swimmerId, out var clubs)
            && (clubs.ContainsKey(clubId) || clubs.Values.Any(n => LooksLikeSameClub(n, clubName)));

        public bool Conflicts(int swimmerId, int clubId, string clubName) =>
            _clubs.ContainsKey(swimmerId)
            && !_accepted.Contains((swimmerId, clubId))
            && !SwamFor(swimmerId, clubId, clubName);
    }

    /// <summary>
    /// Между днями один клуб бывает напечатан короче или длиннее («г.Одинцово» и «ЦСКА г.Одинцово»):
    /// все слова одного названия есть в другом. Заводить тёзку по такой разнице нельзя; сами пары
    /// показывает проверка <c>swimmers.two-clubs-in-event</c>.
    /// </summary>
    internal static bool LooksLikeSameClub(string a, string b)
    {
        var (x, y) = (Words(a), Words(b));
        return x.Count > 0 && y.Count > 0 && (x.IsSubsetOf(y) || y.IsSubsetOf(x));

        static HashSet<string> Words(string name) => new string(
                name.ToLowerInvariant().Replace('ё', 'е').Select(c => char.IsLetterOrDigit(c) ? c : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => w != "г").ToHashSet();
    }

    /// <summary>Дозаполнение пустых EN-имён у существующего пловца (двуязычный импорт).</summary>
    public void FillEnglishName(Swimmer swimmer, ResultJsonItem item, string? keyEn)
    {
        if (keyEn != null && string.IsNullOrWhiteSpace(swimmer.LastNameEn) && SetEnglishName(swimmer, item))
            _byKeyEn.TryAdd(keyEn, swimmer);
    }

    /// <summary>
    /// Пишет пловцу EN-имя строки — только если оно ЕГО (10.10.2026, docs/plans/en-names-handoff.md).
    /// Двуязычный импорт кладёт в EN-поля всё, что дала пара HE+EN, а она ошибается двумя
    /// способами: EN-фамилия потерялась, и вместо неё подставлен иврит («ברוטמן | BRUTMAN»), или
    /// EN-строка съехала на соседа («פוגל דודוביץ איתן» ↔ «ELKIN DANIEL», comp 1486). Оба случая
    /// узнаёт <see cref="EnglishNameFit"/>; тогда EN-поля остаются пустыми — витрина покажет
    /// иврит, а пустое поле дозаполнит следующий протокол или <c>--fix-en-names</c>. Пустое
    /// лучше чужого: чужое никто не перезапишет, импорт трогает только пустые.
    /// Ноль сравнимых имён (EN-протокол, анонимная нога) — пишем как есть.
    /// </summary>
    /// <returns>true — имя записано.</returns>
    private bool SetEnglishName(Swimmer swimmer, ResultJsonItem item)
    {
        var (lastEn, firstEn) = (item.LastNameEn ?? string.Empty, item.FirstNameEn ?? string.Empty);
        var (verdict, word, _) = EnglishNameFit.Assess(swimmer.LastName, swimmer.FirstName, lastEn, firstEn);
        if (verdict is EnglishNameVerdict.HebrewInLatin or EnglishNameVerdict.Foreign)
        {
            _diagnosticLog.Add(
                $"EN-имя «{lastEn} | {firstEn}» не записано пловцу '{swimmer.LastName} {swimmer.FirstName}' "
                + $"({swimmer.BirthYear}): {(verdict == EnglishNameVerdict.HebrewInLatin ? "иврит в латинском поле" : $"«{word}» не похоже ни на одно ивритское слово")}");
            swimmer.LastNameEn = string.Empty;
            swimmer.FirstNameEn = string.Empty;
            return false;
        }

        swimmer.LastNameEn = lastEn;
        swimmer.FirstNameEn = firstEn;
        return true;
    }

    /// <summary>Пол карточки, известной этому импорту (для пола эстафеты по составу, Э4).</summary>
    public string? GenderOf(int swimmerId) =>
        (_byKey.Values.FirstOrDefault(s => s.Id == swimmerId)
         ?? _sameName.Values.Where(l => l.Count > 1).SelectMany(l => l).FirstOrDefault(s => s.Id == swimmerId))?.Gender;

    /// <summary>
    /// Резолвит ноги эстафеты (леги из парсера) в <see cref="RelayMember"/>: каждое имя —
    /// в Swimmer тем же матчингом, что и обычный пловец (кэш → БД → заглушка). Анонимные
    /// леги (без имени) пропускаем — членство им не атрибутировать. Дубли SwimmerId внутри
    /// одной эстафеты схлопываем (уникальный индекс RelayId+SwimmerId).
    /// </summary>
    public async Task<List<RelayMember>> ResolveRelayMembersAsync(List<RelaySwimmerJson>? legs, Club? club)
    {
        var members = new List<RelayMember>();
        if (legs == null || legs.Count == 0) return members;

        var seen = new HashSet<int>();
        foreach (var leg in legs)
        {
            var normLast = SwimmerDedupService.Normalize(leg.LastName ?? "");
            var normFirst = SwimmerDedupService.Normalize(leg.FirstName ?? "");
            if (normLast == string.Empty && normFirst == string.Empty)
                continue; // анонимная нога

            var key = SwimmerMatchKey(leg.LastName, leg.FirstName, leg.BirthYear);
            if (!_byKey.TryGetValue(key, out var swimmer))
            {
                swimmer = await _db.Swimmers.FirstOrDefaultAsync(s =>
                    s.LastName == (leg.LastName ?? "") &&
                    s.FirstName == (leg.FirstName ?? "") &&
                    s.BirthYear == (leg.BirthYear ?? 0));

                // Та же нога, разрезанная на имя и фамилию иначе (протокол гадает границу,
                // loglig берёт её из колонок) — не новый пловец, см. SwimmerFullNameKey.
                swimmer ??= await FindLegByFullNameAsync(leg);
                swimmer ??= await FindLegByEnglishNameAsync(leg);
                // Нога плывёт за клуб команды — тот же фоллбек написания, что у личной строки.
                swimmer ??= await FindBySpellingAsync(leg.LastName, leg.FirstName, leg.BirthYear, club);
                swimmer ??= await FindBySwappedHalvesAsync(leg.LastName, leg.FirstName, leg.BirthYear, club);
                swimmer ??= (await FindByCenturyShiftAsync(leg.LastName, leg.FirstName, leg.BirthYear, club))?.Swimmer;

                if (swimmer == null)
                {
                    swimmer = new Swimmer
                    {
                        LastName = leg.LastName ?? string.Empty,
                        FirstName = leg.FirstName ?? string.Empty,
                        LastNameEn = string.Empty,
                        FirstNameEn = string.Empty,
                        BirthYear = leg.BirthYear ?? 0
                    };
                    _db.Swimmers.Add(swimmer);
                    await _db.SaveChangesAsync();
                    AddSameName(swimmer);
                    AddBySpelling(_bySpelling, swimmer);
                    AddByFirstLast(_byFirstLast, swimmer);
                }
                _byKey[key] = swimmer;
            }
            // Нога плывёт за клуб команды: из разведённых тёзок — тот, чей это клуб.
            swimmer = await PickNamesakeAsync(key, club) ?? swimmer;

            if (!seen.Add(swimmer.Id)) continue;
            members.Add(new RelayMember
            {
                SwimmerId = swimmer.Id,
                LegOrder = leg.Order ?? 0,
                SplitTime = leg.SplitTime,
            });
        }
        return members;
    }

    /// <summary>
    /// Нога, записанная с ДРУГОЙ границей между именем и фамилией: ищем по всем словам
    /// полного имени и году рождения — в порядке «фамилия+имя» (<see cref="SwimmerFullNameKey"/>),
    /// затем «имя+фамилия» (<see cref="SwimmerFirstLastKey"/>: ноги, заведённые стартовым
    /// протоколом). Неоднозначность (двое под одним ключом) — не матчим: лучше тень, чем чужие
    /// результаты в профиле.
    /// </summary>
    private async Task<Swimmer?> FindLegByFullNameAsync(RelaySwimmerJson leg)
    {
        var year = leg.BirthYear ?? 0;
        if (year == 0) return null;

        var key = SwimmerFullNameKey(leg.LastName, leg.FirstName, year);
        var sameYear = await _db.Swimmers.Where(s => s.BirthYear == year).ToListAsync();
        var hits = sameYear
            .Where(s => SwimmerFullNameKey(s.LastName, s.FirstName, s.BirthYear) == key)
            .ToList();
        if (hits.Count == 1) return hits[0];
        if (hits.Count > 1) return null;

        var firstLast = SwimmerFirstLastKey(leg.LastName, leg.FirstName, year);
        if (firstLast is null) return null;
        hits = sameYear
            .Where(s => s.PrivateHubGroupId == null
                        && SwimmerFirstLastKey(s.LastName, s.FirstName, s.BirthYear) == firstLast)
            .ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    /// <summary>
    /// Запасной ключ ноги эстафеты: английское имя + год. Нужен, когда протокол пишет пловца
    /// латиницей не так, как лежит его карточка: у Shirli Ben Shoham в карточке «SHOHAM BEN»
    /// (латиница в ивритском поле, обратный порядок), а loglig печатает «BEN SHOHAM» — совпадает
    /// с её английским именем. Без запасного ключа каждый переимпорт заводил ей новую карточку
    /// (19.09.2026, comp 64). Регистр не важен; берём только ОДНОЗНАЧНОЕ совпадение — двое
    /// с тем же латинским именем и годом значит, что гадать нельзя, и заводится новая карточка.
    /// </summary>
    private Task<Swimmer?> FindLegByEnglishNameAsync(RelaySwimmerJson leg) =>
        FindByEnglishNameAsync(leg.LastName, leg.FirstName, leg.BirthYear);

    /// <summary>
    /// Карточка, чьё АНГЛИЙСКОЕ имя совпало с данным (регистр не важен) при том же годе.
    /// Только однозначное совпадение: двое — гадать нельзя, вызывающий заводит новую карточку.
    /// Общий для ноги эстафеты и личной строки, напечатанной латиницей.
    /// </summary>
    private async Task<Swimmer?> FindByEnglishNameAsync(string? lastName, string? firstName, int? birthYear)
    {
        var last = (lastName ?? "").Trim().ToUpperInvariant();
        var first = (firstName ?? "").Trim().ToUpperInvariant();
        if (last.Length == 0 || birthYear is not int year || year == 0) return null;

        var found = await _db.Swimmers
            .Where(s => s.BirthYear == year
                        && s.LastNameEn.ToUpper() == last
                        && s.FirstNameEn.ToUpper() == first)
            .Take(2)
            .ToListAsync();
        return found.Count == 1 ? found[0] : null;
    }

    /// <summary>Имя целиком латиницей: есть буквы, и все буквы — a–z / A–Z.</summary>
    private static bool IsLatinName(string? last, string? first)
    {
        var letters = $"{last}{first}".Where(char.IsLetter).ToList();
        return letters.Count > 0 && letters.All(char.IsAsciiLetter);
    }

    /// <summary>
    /// Ключ матчинга пловца для кэша/поиска — нормализует фамилию и имя по правилам
    /// <see cref="SwimmerDedupService.Normalize"/> (гереш/апостроф, регистр, пробелы),
    /// чтобы не плодить дублей из-за непоследовательной пунктуации в протоколах isr.org.il.
    /// Хранимые Swimmer.LastName/FirstName нормализацию НЕ проходят.
    /// </summary>
    private static string SwimmerMatchKey(string? last, string? first, int? year) =>
        $"{SwimmerDedupService.Normalize(last ?? "")}|{SwimmerDedupService.Normalize(first ?? "")}|{year ?? 0}";

    /// <summary>
    /// Ключ написания: полное имя без «י», «ו», дефисов, апострофов и пробелов + год рождения.
    ///
    /// Зачем: иврит пишет одно и то же имя то полным письмом, то неполным (כתיב מלא/חסר), а
    /// протоколы ещё и ставят дефис в двойной фамилии через раз. «יוקליס עמליה» и
    /// «יוקלס עמליה» (#61745), «בן-בסט יובל» и «בן בסט יובל» (#60127) — одни и те же люди, но
    /// точный ключ у них разный, и каждый переимпорт заводил новую карточку (склеивали 06.10 и
    /// снова 07.10; решение Влада 07.10.2026 — Р79 в docs/data-integrity.md).
    ///
    /// Ключ слабый (у разных людей скелет может совпасть), поэтому сам по себе он не решает —
    /// см. <see cref="FindBySpelling"/>: нужны ещё тот же клуб и единственный кандидат.
    /// null — в имени нет иврита (латиница так не пишется) или нет года.
    /// </summary>
    internal static string? SwimmerSpellingKey(string? last, string? first, int? year) =>
        SpellingForms(last, first, year)?.Key;

    /// <summary>
    /// Ключ написания и рядом — «точное имя»: то же полное имя, с которого снята ТОЛЬКО пунктуация
    /// (дефис, макаф, пробел, апостроф, гереш), а «ו/י» оставлены. Два разных точных имени под одним
    /// ключом — «מחמוד» и «מוחמד»; «בן-בסט» и «בן בסט» — одно точное имя (Р121, И-69).
    /// </summary>
    internal static (string Key, string Exact)? SpellingForms(string? last, string? first, int? year)
    {
        var full = $"{last} {first}";
        if (year is not > 0 || !full.Any(c => c is >= 'א' and <= 'ת')) return null;

        var exact = new string(SwimmerDedupService.Normalize(full)
            .Where(c => c is not ('-' or '־' or ' ' or '\'' or '"'))
            .ToArray());
        var skeleton = new string(exact.Where(c => c is not ('י' or 'ו')).ToArray());
        return skeleton.Length == 0 ? null : ($"{skeleton}|{year}", exact);
    }

    /// <summary>
    /// Имена ВСЕГО импортируемого файла — до первой строки (Р121, И-69). Протокол печатает человека из
    /// реестра одним написанием, поэтому два разных точных имени с одним скелетом и годом в одном
    /// файле — два человека («מחמוד בדארנה» и «מוחמד בדארנה», братья 2008 г. р. из одного клуба), и
    /// запасной путь «другое написание» (Р79) между ними не применяется. Предварительный проход нужен,
    /// чтобы исход не зависел от порядка строк: без него первая строка успевала «узнать» в карточке
    /// из базы другого брата раньше, чем импорт видел второе имя.
    /// Личные строки и ноги эстафет вместе; имена без иврита и без года ключа не имеют.
    /// </summary>
    public void NoteFileNames(IEnumerable<(string? Last, string? First, int? Year)> names)
    {
        foreach (var (last, first, year) in names)
        {
            if (SpellingForms(last, first, year) is not var (key, exact)) continue;
            if (!_fileSpellings.TryGetValue(key, out var forms)) _fileSpellings[key] = forms = new();
            forms.TryAdd(exact, $"{last} {first}".Trim());
        }
    }

    private static void AddBySpelling(Dictionary<string, List<Swimmer>> index, Swimmer swimmer)
    {
        // Пловец группы (Р71) — не кандидат: его заводил тренер, и чужой протокол не должен
        // попадать в его карточку (тот же принцип, что в SwimmerDedupService).
        if (swimmer.PrivateHubGroupId != null) return;
        if (SwimmerSpellingKey(swimmer.LastName, swimmer.FirstName, swimmer.BirthYear) is not { } key) return;
        if (!index.TryGetValue(key, out var list)) index[key] = list = [];
        list.Add(swimmer);
    }

    /// <summary>
    /// Карточка того же человека, записанного другим написанием (<see cref="SwimmerSpellingKey"/>):
    /// тот же год, ТОТ ЖЕ КЛУБ и ровно один такой кандидат; не применяется между двумя разными именами
    /// одного файла (Р121, <see cref="NoteFileNames"/>). «Тот же клуб» (Р110,
    /// <see cref="ImportClubEvidence"/>) — клуб карточки, или любой клуб пловца за 2 последних сезона, или
    /// клуб на его карточке loglig: после Р98 карточка меняет клуб лишь с подтверждения loglig, и
    /// перешедший ребёнок с другим написанием иначе получал дубль. Иначе null — вызывающий заводит новую
    /// карточку, а сомнительную пару покажет проверка дублей в Health, решать будет человек.
    /// </summary>
    private async Task<Swimmer?> FindBySpellingAsync(string? last, string? first, int? year, Club? club)
    {
        if (club is null || SpellingForms(last, first, year) is not var (key, exact)) return null;
        if (!_bySpelling.TryGetValue(key, out var candidates)) return null;

        // Р121 (И-69): в этом же файле под тем же скелетом есть другое точное имя — это два человека.
        // Кандидатом остаётся только карточка с ТЕМ ЖЕ точным именем (разница в одной пунктуации).
        if (_fileSpellings.TryGetValue(key, out var inFile) && inFile.Count > 1)
        {
            var samePerson = candidates
                .Where(c => SpellingForms(c.LastName, c.FirstName, c.BirthYear)?.Exact == exact)
                .ToList();
            if (samePerson.Count == 0)
            {
                var others = string.Join(", ", inFile.Where(f => f.Key != exact).Select(f => $"'{f.Value}'"));
                var cards = string.Join(", ", candidates.Select(c => $"#{c.Id} '{c.LastName} {c.FirstName}'"));
                _diagnosticLog.Add(
                    $"Написание не применено: '{last} {first}' ({year}) не приравнен к {cards} — в этом же файле "
                    + $"есть и другое имя с теми же согласными: {others}. Протокол печатает человека одним "
                    + "написанием, значит это разные люди (Р121)");
                return null;
            }
            candidates = samePerson;
        }

        if (await _clubEvidence.PickAsync(candidates, club) is not { } match) return null;

        var found = match.Swimmer;
        _diagnosticLog.Add(
            $"Другое написание: '{last} {first}' ({year}) узнан как #{found.Id} '{found.LastName} {found.FirstName}' "
            + $"(тот же год и клуб «{club.Name}» — {match.Evidence})");
        return found;
    }

    /// <summary>
    /// Карточка того же человека, которому протокол напечатал год рождения со сдвигом на СТО лет
    /// (реестр федерации: «לאה ברנשטיין» loglig 112959 — 2046 вместо 1946; протоколы 2025 года
    /// печатают 2046, и импорт заводил двойника #64764, склеен 18.11.2026 — Р104).
    ///
    /// Срабатывает только на невозможный год — в будущем или старше ста лет — и только если
    /// карточка с тем же точным именем и годом ±100 одна и стоит в ТОМ ЖЕ клубе (Р110: клуб карточки,
    /// история за 2 сезона или карточка loglig — <see cref="ImportClubEvidence"/>). Иначе null —
    /// вызывающий заводит новую карточку, решает человек.
    /// </summary>
    /// <returns>Карточка и сдвиг года (строка − карточка, ±100); null — не узнан.</returns>
    private async Task<(Swimmer Swimmer, int Shift)?> FindByCenturyShiftAsync(string? last, string? first, int? year, Club? club)
    {
        if (club is null || year is not > 0) return null;
        var thisYear = DateTime.UtcNow.Year;
        int shift;
        if (year > thisYear) shift = 100;
        else if (year < thisYear - 100) shift = -100;
        else return null;

        if (!_byKey.TryGetValue(SwimmerMatchKey(last, first, year - shift), out var found)) return null;
        if (await _clubEvidence.PickAsync([found], club) is not { } match) return null;

        _diagnosticLog.Add(
            $"Год со сдвигом на сто лет: '{last} {first}' ({year}) узнан как #{found.Id} ({found.BirthYear}), "
            + $"тот же клуб «{club.Name}» ({match.Evidence}) — ошибка года в протоколе");
        return (found, shift);
    }

    /// <summary>
    /// Карточка того же человека, у которого протокол напечатал имя и фамилию ПЕРЕСТАВЛЕННЫМИ:
    /// федерация хранит «גבריאל שלמה | מזרחי», а loglig и карточка — «מזרחי | גבריאל שלמה»
    /// (#59052, Маккабиада-мастерс; так же близнецы יבסייב). Порядок слов входит во все прочие
    /// ключи, и каждый перезалив заводил тень то из личных строк, то из ног эстафет.
    ///
    /// Решение Влада 10.10.2026 (Р83): переставленные половины — тот же человек, если совпадают
    /// год и КЛУБ и кандидат ровно один. Без клуба и при двух кандидатах — нет: «שני עידו» и
    /// «עידו שני» бывают разными детьми (<c>Import_NameSurnameSwap_NotMerged</c>, карточка без клуба).
    /// Ключ — тот же «написания» (<see cref="SwimmerSpellingKey"/>) с половинами в обратном порядке.
    /// </summary>
    private async Task<Swimmer?> FindBySwappedHalvesAsync(string? last, string? first, int? year, Club? club)
    {
        if (club is null || SwimmerSpellingKey(first, last, year) is not { } swapped) return null;
        if (swapped == SwimmerSpellingKey(last, first, year)) return null;   // перестановка ничего не меняет
        if (!_bySpelling.TryGetValue(swapped, out var candidates)) return null;
        // «Тот же клуб» — как у другого написания (Р110): карточка, история за 2 сезона, loglig.
        if (await _clubEvidence.PickAsync(candidates, club) is not { } match) return null;

        var found = match.Swimmer;
        _diagnosticLog.Add(
            $"Переставленные имя и фамилия: '{last} {first}' ({year}) узнан как #{found.Id} '{found.LastName} {found.FirstName}' "
            + $"(тот же год и клуб «{club.Name}» — {match.Evidence}, Р83)");
        return found;
    }

    /// <summary>
    /// Ключ пловца, НЕ ЗАВИСЯЩИЙ от того, где прошла граница между именем и фамилией:
    /// фамилия и имя одной строкой без пробелов + год рождения.
    ///
    /// Зачем: границу знает не каждый источник. Основной протокол даёт ногу эстафеты плоской
    /// строкой «Фамилия… Имя Год» и вынужден гадать — <c>ParseRelaySwimmerLine</c> отдаёт имени
    /// ровно одно слово, поэтому «בניסים שרה רוז 2015» превращается в фамилию «בניסים שרה» и
    /// имя «רוז». У PDF промежуточных loglig имя и фамилия лежат в РАЗНЫХ КОЛОНКАХ, и тот же
    /// человек разрезан правильно. Обычный ключ «фамилия|имя|год» на этих двух написаниях
    /// разный, и импорт заводит пловца-тень рядом с настоящим: 20.09.2026 так появилось
    /// 50 дублей за один прогон (docs/data-integrity.md, И-28).
    ///
    /// ⚠ ПОРЯДОК СЛОВ ЗНАЧИМ: склеиваем «фамилия + имя» как есть, без пробелов. «שני עידו» и
    /// «עידו שני» остаются РАЗНЫМИ людьми — решение зафиксировано тестом
    /// <c>Import_NameSurnameSwap_NotMerged</c>: в иврите обе половины бывают и именем, и
    /// фамилией, и перестановка склеила бы двух разных детей. Сдвиг границы при этом ловится:
    /// «בניסים שרה»+«רוז» и «בניסים»+«שרה רוז» дают одну и ту же склейку.
    /// ⚠ Это ФОЛЛБЕК, а не основной ключ: сначала пробуем точное совпадение, и только если его
    /// нет — этот. Сторож тёзок по клубам (И-11) работает после и не отключается.
    /// </summary>
    private static string SwimmerFullNameKey(string? last, string? first, int? year)
    {
        var glued = $"{SwimmerDedupService.Normalize(last ?? "")}{SwimmerDedupService.Normalize(first ?? "")}"
            .Replace(" ", string.Empty);
        return $"{glued}|{year ?? 0}";
    }

    /// <summary>
    /// Зеркало <see cref="SwimmerFullNameKey"/> в порядке «имя+фамилия»: ловит сдвиг границы на
    /// ДРУГОМ шве. Стартовый протокол loglig печатает имя одной строкой «имя фамилия», и новичка
    /// режет эвристикой «последнее слово — фамилия»: «עליא אבו | עסב». Протокол результатов
    /// разрезан верно — «עליא | אבו עסב». Склейка «фамилия+имя» у них разная («עסבעליאאבו» против
    /// «אבועסבעליא»), и импорт заводил тень рядом с карточкой стартового протокола: заявка
    /// оставалась без результата, а ребёнок в старт-листе выглядел неявившимся (И-56, 31.10.2026,
    /// 8 пар за два старта). Склейка «имя+фамилия» у обоих — «עליאאבועסב».
    ///
    /// Порядок слов значим и здесь: «שני | עידו» и «עידו | שני» дают разные склейки. Ключ сравнивается
    /// только с таким же ключом — с «фамилия+имя» его не смешивать, иначе перестановка склеится.
    /// null — нет года (как у ног без года: гадать не с чем).
    /// </summary>
    internal static string? SwimmerFirstLastKey(string? last, string? first, int? year)
    {
        if (year is not > 0) return null;
        var glued = $"{SwimmerDedupService.Normalize(first ?? "")}{SwimmerDedupService.Normalize(last ?? "")}"
            .Replace(" ", string.Empty);
        return glued.Length == 0 ? null : $"{glued}|{year}";
    }

    private static void AddByFirstLast(Dictionary<string, Swimmer?> index, Swimmer swimmer)
    {
        // Пловец группы (Р71) — не кандидат, как в AddBySpelling.
        if (swimmer.PrivateHubGroupId != null) return;
        if (SwimmerFirstLastKey(swimmer.LastName, swimmer.FirstName, swimmer.BirthYear) is not { } key) return;
        if (!index.TryGetValue(key, out var existing))
            index[key] = swimmer;
        else if (existing != null && existing != swimmer)
            index[key] = null;   // второй под тем же ключом — неоднозначен, по нему больше не матчим
    }

    private static Swimmer? FindByFirstLast(
        Dictionary<string, Swimmer?> index, string? last, string? first, int? year) =>
        SwimmerFirstLastKey(last, first, year) is { } key && index.TryGetValue(key, out var found) ? found : null;
}
