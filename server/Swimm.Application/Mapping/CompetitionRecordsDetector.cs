using System.Globalization;
using Swimm.Application.Constants;
using Swimm.Application.Dtos;
using Swimm.Domain;
using Swimm.Domain.Entities;

namespace Swimm.Application.Mapping;

/// <summary>
/// Ось возраста для сверки со справочником рекордов. Настройка RecordAgeAxis в /Admin/Settings.
///
/// ⚠ Это НЕ «возраст пловца» — тот всегда сезонный (<see cref="SeasonMath.AgeInSeason"/>) и
/// настройкой не управляется. Здесь — система координат ЧУЖОЙ таблицы: чтобы попасть в
/// нужную строку справочника, ключ должен быть в той же оси, в какой его пишет федерация.
/// </summary>
public enum RecordAgeAxis
{
    /// <summary>Год заплыва минус год рождения — так ведёт справочник федерация (дефолт).</summary>
    Calendar,

    /// <summary>Год окончания сезона минус год рождения — как считаем возраст у себя.</summary>
    Season
}

/// <summary>
/// Кандидат-строка результата для детекции рекордов (минимальная проекция заплыва).
/// Эстафеты — с Э4б плана records-relays-plan (22.09.2026): <see cref="IsRelay"/>, годы
/// рождения ног (<see cref="MemberBirthYears"/>) и название команды (держатель рекорда — команда).
/// </summary>
public sealed record RecordCandidateRow(
    long ResultId,
    int SwimmerId,
    string FirstName,
    string LastName,
    string Club,
    string StyleName,
    string Distance,
    string Gender,
    string PoolType,
    int? BirthYear,
    DateTime CompetitionDate,
    int TimeMilliseconds,
    string TimeOriginal,
    int? DayNumber,
    bool IsMasters,
    string AgeGroup,
    bool IsRelay = false,
    IReadOnlyList<int>? MemberBirthYears = null,
    string? TeamName = null,
    string? SuspectReason = null);

/// <summary>
/// Детекция «новых рекордов» соревнования: результат быстрее (или равен) действующему
/// рекорду из таблицы Records. Серверный аналог клиентского HelperNormative.isRecordTime:
/// те же оси (gender/pool/style/distance/age), regione — country/ISR. Чистая функция —
/// I/O (загрузка Records и строк) делает репозиторий.
/// Сверяем по трём категориям: age (AgeKey = возраст по оси <see cref="RecordAgeAxis"/>,
/// для masters — диапазон "25-29"), open (AgeKey = "") и национальный ключ AgeKey = "ISR".
/// </summary>
public static class CompetitionRecordsDetector
{
    /// <summary>
    /// Рекорды соревнования для карточки New records и таба Records.
    ///
    /// Строки с пометкой качества (<see cref="RecordCandidateRow.SuspectReason"/>) ищутся
    /// ОТДЕЛЬНО от чистых (решение Влада 25.10.2026, Р76): рекорд, который заявляет
    /// протокол, показываем с чипом «Under review», но в счётчики он не идёт и чистый
    /// рекорд той же клетки не вытесняет. Иначе ложное 1:44.66 «перебило» бы настоящий
    /// рекорд того же заплыва. Помеченный остаётся, только если чистого быстрее (или
    /// равного) в той же клетке нет.
    /// </summary>
    public static List<OverviewRecordDto> Detect(
        IReadOnlyCollection<Record> records, IReadOnlyCollection<RecordCandidateRow> rows,
        RecordAgeAxis axis = RecordAgeAxis.Calendar)
    {
        var clean = DetectBest(records, rows.Where(r => r.SuspectReason is null).ToList(), axis);
        var flagged = DetectBest(records, rows.Where(r => r.SuspectReason is not null).ToList(), axis)
            .Where(f => !clean.Any(c => ReferenceEquals(c.Rec, f.Rec)
                                        && c.Row.TimeMilliseconds <= f.Row.TimeMilliseconds));

        // Сколько записей у заплыва — RecordsPerSwim: личный — по одной на класс (open и
        // возрастной — два рекорда, решение 28.10.2026), эстафета — одна, старшего класса
        // (Влад, 29.11.2026). Дедуп — ПОСЛЕ сверки помеченных с чистыми: та сравнивает клетку с клеткой.
        return RecordsPerSwim(clean).Concat(RecordsPerSwim(flagged))
            .OrderBy(b => b.Row.DayNumber ?? int.MaxValue)
            .ThenBy(b => b.Row.StyleName)
            .ThenBy(b => TrimDistance(b.Row.Distance).Length)
            .Select(b => new OverviewRecordDto
            {
                Kind = KindLabel(b.Rec),
                StyleName = b.Row.StyleName,
                Distance = b.Row.Distance,
                Gender = b.Row.Gender,
                Time = b.Row.TimeOriginal,
                SuspectReason = b.Row.SuspectReason,
                HolderName = b.Row.IsRelay
                    ? b.Row.TeamName ?? b.Row.Club
                    : $"{b.Row.FirstName} {b.Row.LastName}".Trim(),
                SwimmerId = b.Row.SwimmerId,
                AgeGroup = b.Row.AgeGroup,
                Club = b.Row.Club,
                DayNumber = b.Row.DayNumber,
                ResultId = b.Row.ResultId
            })
            .ToList();
    }

    /// <summary>
    /// Побитые рекорды парами «заплыв ↔ рекорд». Отдельно от <see cref="Detect"/>, потому что
    /// превью импорта (Б2) показывает и СТАРЫЙ рекорд с его владельцем: без них «побьёт 7
    /// рекордов» — цифра, которую нечем проверить глазами.
    /// </summary>
    public static List<(RecordCandidateRow Row, Record Rec)> DetectBest(
        IReadOnlyCollection<Record> records, IReadOnlyCollection<RecordCandidateRow> rows,
        RecordAgeAxis axis = RecordAgeAxis.Calendar)
    {
        if (records.Count == 0 || rows.Count == 0) return [];

        // Ключ дисциплины: gender|pool|style|distance(без 'm')|category|ageKey → время рекорда в мс.
        var index = new Dictionary<string, (int TimeMs, Record Rec)>();
        foreach (var r in records)
        {
            var ms = ParseTimeToMs(r.Time);
            if (ms is null) continue;
            var key = Key(r.Gender, r.PoolType, r.Style, TrimDistance(r.Distance), r.Category, r.AgeKey);
            // Дубли осей (не должны существовать — уникальный индекс) — берём строжайший.
            if (!index.TryGetValue(key, out var cur) || ms.Value < cur.TimeMs)
                index[key] = (ms.Value, r);
        }

        // Лучший побитый рекорд на каждую (ось рекорда) — самый быстрый заплыв.
        var best = new Dictionary<string, (RecordCandidateRow Row, Record Rec)>();
        foreach (var row in rows)
        {
            // Ранний выход, а не «ключ не совпал»: справочник рекордов бассейновый, и заплыв
            // открытой воды (курс openwater) или с неизвестным курсом с ним не сверяется вовсе.
            // Сегодня в море плывут 1600/3000/5000/10000 и ключа и так нет, но 1500 в справочнике
            // ЕСТЬ — один морской заплыв на 1500 стал бы «рекордом» (план open-water, §6).
            if (!PoolTypes.IsValid(row.PoolType)) continue;

            foreach (var (category, ageKey) in CandidateKeys(row, axis))
            {
                var key = Key(row.Gender, row.PoolType, row.StyleName, row.Distance, category, ageKey);
                if (!index.TryGetValue(key, out var rec)) continue;
                // Семантика клиента (isRecordTime): время ≤ рекорда считается рекордом.
                if (row.TimeMilliseconds > rec.TimeMs) continue;
                if (!best.TryGetValue(key, out var cur) || row.TimeMilliseconds < cur.Row.TimeMilliseconds)
                    best[key] = (row, rec.Rec);
            }
        }

        return best.Values
            .OrderBy(b => b.Row.DayNumber ?? int.MaxValue)
            .ThenBy(b => b.Row.StyleName)
            .ThenBy(b => TrimDistance(b.Row.Distance).Length)
            .ToList();
    }

    /// <summary>
    /// Одна пара на заплыв: СТАРШИЙ класс из тех рекордов, где строка — лучшая (open > age >
    /// masters; среди возрастных — младшая ступень, то есть своя). Строку, которую обогнали в
    /// старшем классе, младший не покидает: 13-летний в своей ступени держит рекорд ступени,
    /// даже если открытый ушёл другому. Порядок — как у входа.
    /// </summary>
    public static List<(RecordCandidateRow Row, Record Rec)> SeniorPerRow(
        IEnumerable<(RecordCandidateRow Row, Record Rec)> pairs) =>
        pairs
            .GroupBy(p => p.Row.ResultId)
            .Select(g => g.OrderBy(p => ClassRank(p.Rec.Category)).ThenBy(p => StepOrder(p.Rec.AgeKey)).First())
            .ToList();

    /// <summary>
    /// Одна пара на (заплыв, класс): из возрастных ступеней лестницы эстафеты (Р130) остаётся
    /// младшая — своя. Классы не схлопываются: open и age у одного заплыва — два рекорда
    /// (решение 28.10.2026, docs/competition-overview-cards.md «Один заплыв — одна строка»).
    /// У личных заплывов ступень в классе одна — для них это ничего не меняет. Порядок — как у входа.
    /// </summary>
    public static List<(RecordCandidateRow Row, Record Rec)> OnePerClass(
        IEnumerable<(RecordCandidateRow Row, Record Rec)> pairs) =>
        pairs
            .GroupBy(p => (p.Row.ResultId, p.Rec.Category))
            .Select(g => g.OrderBy(p => StepOrder(p.Rec.AgeKey)).First())
            .ToList();

    /// <summary>
    /// Записи New records (и превью импорта) у заплыва. Личный — <see cref="OnePerClass"/>: open и
    /// возрастной — два рекорда (решение 28.10.2026). Эстафета — <see cref="SeniorPerRow"/>: одна
    /// запись старшего класса (Влад, 29.11.2026, 16862: у смешанных эстафет 25 м ступени 12…18
    /// равны открытому, и «Open record» + «Age 14 record» на одно время читались как два рекорда;
    /// федеральный список даёт один — «שיא לאומי, אגודות»). Порядок — личные, затем эстафеты.
    /// </summary>
    public static List<(RecordCandidateRow Row, Record Rec)> RecordsPerSwim(
        IEnumerable<(RecordCandidateRow Row, Record Rec)> pairs)
    {
        var list = pairs.ToList();
        return OnePerClass(list.Where(p => !p.Row.IsRelay))
            .Concat(SeniorPerRow(list.Where(p => p.Row.IsRelay)))
            .ToList();
    }

    /// <summary>
    /// Бейдж «рекорд побит здесь» для строк <c>/api/results</c>: ResultId → старший класс, где
    /// строка лучшая. Те же пары, что у карточки New records (<see cref="DetectBest"/> по всему
    /// соревнованию), но только ЧИСТЫЕ строки: помеченная ошибка протокола (SuspectReason)
    /// бейджа не получает — это наш вывод из времени (Р76); карточка показывает её с чипом.
    /// </summary>
    public static Dictionary<long, ResultRecordMarkDto> RowMarks(
        IReadOnlyCollection<Record> records, IReadOnlyCollection<RecordCandidateRow> rows,
        RecordAgeAxis axis = RecordAgeAxis.Calendar)
    {
        var clean = DetectBest(records, rows.Where(r => r.SuspectReason is null).ToList(), axis);
        var marks = new Dictionary<long, ResultRecordMarkDto>();
        foreach (var (row, rec) in SeniorPerRow(clean))
        {
            var mark = MarkOf(rec);
            if (mark is not null) marks[row.ResultId] = mark;
        }
        return marks;
    }

    /// <summary>Категория справочника → класс бейджа: open — national, age/masters — со ступенью.</summary>
    public static ResultRecordMarkDto? MarkOf(Record rec) => rec.Category switch
    {
        "open" => new ResultRecordMarkDto { Kind = "national", Scope = null },
        "age" => new ResultRecordMarkDto { Kind = "age", Scope = rec.AgeKey },
        "masters" => new ResultRecordMarkDto { Kind = "masters", Scope = rec.AgeKey },
        _ => null
    };

    private static int ClassRank(string category) => category switch
    {
        "open" => 0,
        "age" => 1,
        "masters" => 2,
        _ => 3
    };

    /// <summary>Младшая ступень первой: «14» раньше «15»; полоса «45-49» — по нижней границе.</summary>
    private static int StepOrder(string ageKey)
    {
        var digits = new string(ageKey.TakeWhile(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : int.MaxValue;
    }

    /// <summary>Человеку: «Age 13 record» / «Open record» / «Masters 45-49».</summary>
    public static string Kind(Record rec) => KindLabel(rec);

    /// <summary>Категории/AgeKey, по которым заплыв может побить рекорд.</summary>
    private static IEnumerable<(string Category, string AgeKey)> CandidateKeys(
        RecordCandidateRow row, RecordAgeAxis axis)
    {
        if (row.IsRelay)
        {
            foreach (var k in RelayCandidateKeys(row, axis)) yield return k;
            yield break;
        }

        // Национальный рекорд живёт ровно в одном месте — category="open" (туда его кладёт
        // IsrOrgAgeRecordsSourceProvider для строк с Note="National Record").
        // Ось ("age","ISR") была у legacy-RecordsSeeder и импортом НЕ обновлялась: набор
        // протух вместе с ошибками старого парсера и давал ложные рекорды (заплыв 41.93 на
        // 50 спине бил «национальный» 53.60 — время стометровки, заехавшее в полтинник).
        // Данные вычищены, ось убрана, чтобы прогон сида не воскресил ловушку.
        yield return ("open", "");

        if (row.BirthYear is null) yield break;

        // Возраст для попадания в строку справочника — по выбранной оси (RecordAgeAxis):
        //   calendar — год заплыва минус год рождения; так ведёт справочник федерация,
        //              проверено на всей базе (docs/data-integrity.md §13). Дефолт.
        //   season   — год окончания сезона минус год рождения; наш возраст в сезоне.
        // Оси расходятся только с сентября по декабрь: пловчиха 2015 г.р. на старте
        // 31/10/2025 — это Age 10 по календарю и Age 11 по сезону.
        var ageValue = axis == RecordAgeAxis.Season
            ? SeasonMath.AgeInSeason(SeasonMath.StartYearOf(row.CompetitionDate), row.BirthYear.Value)
            : row.CompetitionDate.Year - row.BirthYear.Value;

        if (ageValue is not int age || age is < 5 or > 120) yield break;

        if (row.IsMasters)
        {
            // Masters: диапазонный ключ "25-29" — нижняя граница кратна 5, ширина 5.
            var lo = age / 5 * 5;
            yield return ("masters", $"{lo}-{lo + 4}");
        }
        else
        {
            yield return ("age", age.ToString(CultureInfo.InvariantCulture));
        }
    }

    /// <summary>
    /// Эстафета (Э4б; лестница ступеней — Р130, 29.11.2026, сверка 16862). Пол — только
    /// известный (male/female/mixed): «none» значит «не знаем», и сверять такую строку не с чем —
    /// ни с мужским рекордом, ни со смешанным. Рекорд возраста N — команда, где НИКОМУ НЕ
    /// БОЛЬШЕ N, поэтому команда со старшим участником a претендует на КАЖДУЮ ступень a…18 и на
    /// открытый (национальный) рекорд: 4X100 комплекс микс 04:17.52 команды 14-летних побил
    /// национальный 4:43.23, а более медленная команда 15-летних того же старта ступень 15 уже
    /// не берёт — её взяли 14-летние. Ступени — только если известны годы рождения всех
    /// четырёх ног; иначе — только открытый. Взрослой команде (старшему больше 18) — открытый.
    /// Мастерс-эстафет в справочнике нет (решение 3 плана) — их не сверяем.
    /// </summary>
    private const int TopChildStepAge = 18;

    private static IEnumerable<(string Category, string AgeKey)> RelayCandidateKeys(
        RecordCandidateRow row, RecordAgeAxis axis)
    {
        if (row.Gender is not ("male" or "female" or "mixed") || row.IsMasters) yield break;

        var years = row.MemberBirthYears;
        if (years is not { Count: >= 4 } || years.Any(y => y <= 0))
        {
            // Состав неизвестен — возраст не угадываем; открытый рекорд остаётся (сборная).
            yield return ("open", "");
            yield break;
        }

        var oldest = years.Min();
        var age = axis == RecordAgeAxis.Season
            ? SeasonMath.AgeInSeason(SeasonMath.StartYearOf(row.CompetitionDate), oldest)
            : row.CompetitionDate.Year - oldest;
        if (age is not int a) yield break;

        if (a < 5) yield break;

        // Открытый — любой команде: детская тоже может побить национальный. Детская лестница
        // кончается на 18 — старше неё ступеней нет. Бейдж строки считает этот же детектор
        // (RowMarks): клиентского зеркала у правила больше нет.
        yield return ("open", "");
        for (var step = a; step <= TopChildStepAge; step++)
            yield return ("age", step.ToString(CultureInfo.InvariantCulture));
    }

    private static string KindLabel(Record rec) => rec.Category switch
    {
        "open" => "Open record",
        "masters" => $"Masters {rec.AgeKey}",
        "age" => $"Age {rec.AgeKey} record",
        _ => rec.Category
    };

    private static string Key(string gender, string pool, string style, string distance, string category, string ageKey)
        => $"{gender}|{pool}|{style}|{distance}|{category}|{ageKey}";

    /// <summary>Records.Distance хранится с суффиксом ("100m"), Results.Distance — без ("100").</summary>
    private static string TrimDistance(string distance)
        => distance.EndsWith('m') ? distance[..^1] : distance;

    /// <summary>"35.64" | "02:45.46" | "1:02:45.46" → миллисекунды; мусор → null.</summary>
    public static int? ParseTimeToMs(string? time)
    {
        if (string.IsNullOrWhiteSpace(time)) return null;
        var parts = time.Trim().Split(':');
        if (parts.Length > 3) return null;

        double seconds;
        if (!double.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out seconds))
            return null;
        if (parts.Length >= 2)
        {
            if (!int.TryParse(parts[^2], out var minutes)) return null;
            seconds += minutes * 60;
        }
        if (parts.Length == 3)
        {
            if (!int.TryParse(parts[0], out var hours)) return null;
            seconds += hours * 3600;
        }
        return (int)Math.Round(seconds * 1000);
    }
}
