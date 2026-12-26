using System.Globalization;
using System.Text.RegularExpressions;
using static Swimm.Parsing.Parsers.SplashMeetManager.SplashCellText;

namespace Swimm.Parsing.Parsers.SplashMeetManager;

/// <summary>
/// Итоговый протокол Splash Meet Manager (PDF) → <see cref="SplashMeet"/> в памяти. В базу не пишет.
/// Формат — программы, а не сайта: так печатают протоколы на любых соревнованиях со Splash
/// (первый источник — Mad Wave Challenge с swim4you.ru). Разведка формата и грабли —
/// docs/plans/data-sources-plan.md §5.1, план — docs/plans/swim4you-parser-plan.md.
///
/// Как устроена страница (сверху вниз):
/// <code>
/// Дистанция 1   Девочки, 50m Баттерфляй   Девушки 11-12 лет      ← шапка дистанции, на каждой странице
/// 25.01.2020                               Результаты            ← дата, раунд
/// Mad Wave Challenge 12  33.61  ФАМИЛИЯ Имя  RUS  Брест  05.11.2017   ← действующие рекорды (не везде)
/// Место  Фамилия, Имя   г/р   Команда   R.T.  Результат  Очки    ← шапка таблицы
/// Девушки (9-10 лет)                                              ← подзаголовок группы (с 2024)
/// 1.  ФАМИЛИЯ Имя  2008  II  СШ "Сатурн" Раменское  МО  +0,66  31.81  II  60,00
///        25m: 14.35 14.35   50m: 31.81 17.46                      ← отсечки пловца строкой выше
/// …подвал: бассейн, место и даты, «Splash Meet Manager, 11.62141»
/// </code>
///
/// Колонки берём по шапке таблицы (их X): набор и порядок меняются по годам. Разряд, код региона
/// и норматив своих заголовков не имеют — их узнаём по положению между известными колонками и по
/// содержимому. Итоговое время напечатано жирным — это главный якорь строки результата.
///
/// Здесь — только порядок строк и что куда положить. Остальное рядом:
/// <see cref="SplashPageFrame"/> — подвал и колонтитул, <see cref="SplashColumns"/> — шапка таблицы,
/// <see cref="SplashCellText"/> — что написано в ячейке, <see cref="SplashRank"/> — разряды,
/// <see cref="SplashPersonName"/> — фамилия и имя.
/// </summary>
public sealed partial class SplashResultsParser
{
    /// <summary>Ячейка стоит «в колонке», если её X отличается от X заголовка не больше (pt).</summary>
    private const double ColumnTolerance = 3;

    private static readonly string[] Strokes =
    [
        "Вольный стиль", "На спине", "Брасс", "Баттерфляй",
        "Комплексное плавание", "Комплекс", "Комбинированная",
    ];

    public SplashMeet Parse(byte[] pdf) => Parse(SplashPageReader.Read(pdf));

    /// <summary>Разбор уже прочитанных страниц (тесты собирают их сами, без PDF).</summary>
    public SplashMeet Parse(IReadOnlyList<SplashPage> pages)
    {
        var state = new State { Meet = { PageCount = pages.Count } };
        var titles = SplashPageFrame.RunningTitles(pages);
        foreach (var page in pages)
        {
            state.Meet.Warnings.AddRange(page.Notes);
            var lines = SplashPageFrame.Body(page, titles, state.Meet);
            for (var i = 0; i < lines.Count; i++)
                ReadLine(state, page.Number, lines, i);
        }
        FinishRelay(state);
        FixLapOnlySplits(state.Meet);
        state.Meet.PoolLengthMeters ??= PoolFromSplits(state.Meet);

        if (state.Meet.Events.Count == 0)
            throw new InvalidOperationException(
                "В файле нет ни одной строки «Дистанция N» — это не итоговый протокол Splash Meet Manager?");
        return state.Meet;
    }

    /// <summary>В подвале длины бассейна нет (Руза 2017, Брест 2018): отсечка на 25-м метре бывает только в 25-метровом.</summary>
    private static int? PoolFromSplits(SplashMeet meet) =>
        AllResults(meet).SelectMany(r => r.Splits).Any(x => x.DistanceMeters % 50 == 25) ? 25 : null;

    private static IEnumerable<SplashResultBase> AllResults(SplashMeet meet) =>
        meet.Events.SelectMany(e => e.Results.Cast<SplashResultBase>().Concat(e.Relays));

    // ── состояние ────────────────────────────────────────────────────────────────────────────

    private sealed class State
    {
        public readonly SplashMeet Meet = new();
        public SplashEvent? Event;
        public SplashColumns? Columns;
        public readonly SplashColumnsMemory ColumnsMemory = new();
        public string? Subgroup;
        public SplashResultBase? Last;
        public SplashRelayResult? Relay;
        public readonly List<(int Row, double X, SplashRelayLeg Leg)> RelayMembers = [];
        public int RelayRow;
    }

    // ── строка ───────────────────────────────────────────────────────────────────────────────

    private static void ReadLine(State s, int page, List<SplashLine> lines, int index)
    {
        var line = JoinRomans(lines[index]);
        var text = line.Text;
        if (text.Length == 0) return;

        if (EventHeaderRx().Match(text) is { Success: true } hm)
        {
            StartEvent(s, page, text, hm, index + 1 < lines.Count ? lines[index + 1] : null);
            return;
        }

        if (s.Event is null)
        {
            // До первой дистанции — титул/служебные строки («1 - 3 Октябрь 2026 г.»).
            if (!MeetDatesRx().IsMatch(text)) s.Meet.Unparsed.Add(new SplashNote(page, text, "до первой дистанции"));
            return;
        }

        if (SplashColumns.IsHeader(line))
        {
            s.Columns = ReadColumns(s, line, lines.Skip(index + 1));
            if (s.Columns is null) s.Meet.Unparsed.Add(new SplashNote(page, text, "шапка таблицы без колонок рождения/команды/результата"));
            return;
        }

        if (line.Cells.Any(c => SplitLabelRx().IsMatch(c.Text)))
        {
            ReadSplits(s, page, line);
            return;
        }

        if (ReadHeading(s, line, text)) return;

        if (ReadRecordLine(s, line)) return;

        if (s.Columns is null)
        {
            s.Meet.Unparsed.Add(new SplashNote(page, text, "между шапкой дистанции и шапкой таблицы"));
            return;
        }

        if (IsSubgroup(line, text))
        {
            s.Subgroup = text;
            return;
        }

        if (ReadRecordMark(s, text)) return;

        if (s.Columns.IsRelay)
        {
            if (LooksLikeResultRow(line)) ReadRelayRow(s, page, line);
            else ReadRelayMembers(s, page, line);
            return;
        }

        ReadResultRow(s, page, line);
    }

    /// <summary>Отметка рекорда, которой не хватило места в строке результата: «RC» отдельной строкой под ней (Брест 2015).</summary>
    private static bool ReadRecordMark(State s, string text)
    {
        if (text is not ("RC" or "РС") || s.Last is null) return false;
        s.Last.SeriesRecord = true;
        return true;
    }

    /// <summary>
    /// «I» + «I» (+ «I») → «II»: у римских цифр разряда кернинг рвёт ячейку, а второй кусок иногда
    /// попадает ровно на X чужой колонки, и читалка страниц его не приклеивает.
    /// </summary>
    private static SplashLine JoinRomans(SplashLine line)
    {
        List<SplashCell>? cells = null;
        for (var i = 1; i < line.Cells.Count; i++)
        {
            var prev = (cells ?? line.Cells)[cells is null ? i - 1 : cells.Count - 1];
            var cur = line.Cells[i];
            var glue = cur.X - prev.X < 6 && RomanHeadRx().IsMatch(prev.Text) && RomanTailRx().IsMatch(cur.Text);
            if (glue) cells ??= line.Cells.Take(i).ToList();
            if (cells is null) continue;
            if (glue) cells[^1] = prev with { Text = prev.Text + cur.Text };
            else cells.Add(cur);
        }
        return cells is null ? line : line with { Cells = cells };
    }

    // ── шапка дистанции и строки под ней ─────────────────────────────────────────────────────

    internal static bool IsEventHeader(SplashLine line) => EventHeaderRx().IsMatch(line.Text);

    private static void StartEvent(State s, int page, string text, Match hm, SplashLine? next)
    {
        var number = int.Parse(hm.Groups[1].Value, CultureInfo.InvariantCulture);
        var rest = SplashPageReader.Squeeze(hm.Groups[3].Value.Replace(" ,", ","));

        // Шапка бывает двух видов. Полная — «Дистанция 1 | Девочки, 50m Баттерфляй | Девушки 11-12 лет»,
        // ею дистанция начинается. Короткая, через запятую, — «Дистанция 1, Девочки, 50m Баттерфляй, …» —
        // печатается вверху страницы-продолжения; возраст в ней — текущая подгруппа, а не группа дистанции.
        if (hm.Groups[2].Length > 0 && s.Event is not null && s.Event.Number == number)
            return;

        // Раунд стоит либо в самой шапке («…Баттерфляй, Предварительный»), либо в строке даты ниже.
        var round = RoundInHeaderRx().Match(rest) is { Success: true } rm ? SplashPageReader.Squeeze(rm.Groups[1].Value) : null;
        if (round is null && next is not null && DateLineRx().IsMatch(next.Cells[0].Text))
            round = RoundOf(next);

        SplashEvent ev;
        var m = EventBodyRx().Match(rest);
        if (!m.Success)
        {
            s.Meet.Unparsed.Add(new SplashNote(page, text, "шапка дистанции: не нашлась длина («50m», «4 x 50m»)"));
            ev = new SplashEvent { Number = number, FirstPage = page, AgeGroup = rest, Round = round };
        }
        else
        {
            var tail = m.Groups["tail"].Value.Trim();
            var stroke = Strokes.FirstOrDefault(k => tail.StartsWith(k, StringComparison.OrdinalIgnoreCase));
            if (stroke is null)
                s.Meet.Warnings.Add(new SplashNote(page, text, "шапка дистанции: незнакомый стиль"));
            var age = stroke is null ? string.Empty : tail[stroke.Length..];
            age = RoundInHeaderRx().Replace(age, string.Empty);
            ev = new SplashEvent
            {
                Number = number,
                FirstPage = page,
                Gender = m.Groups["gender"].Value.Trim(),
                RelayLegs = m.Groups["legs"].Success ? int.Parse(m.Groups["legs"].Value, CultureInfo.InvariantCulture) : null,
                DistanceMeters = int.Parse(m.Groups["dist"].Value, CultureInfo.InvariantCulture),
                Stroke = stroke ?? tail,
                AgeGroup = SplashPageReader.Squeeze(age.Trim(' ', ',')),
                Round = round,
            };
        }

        // Полная шапка той же дистанции с той же группой и раундом — та же дистанция на новой странице.
        // С другой группой или раундом — отдельная запись: с 2026 года у одного номера дистанции
        // несколько возрастных групп, каждая со своей шапкой и своими местами.
        if (s.Event is not null && s.Event.Number == number && s.Event.AgeGroup == ev.AgeGroup
            && (round is null || round == s.Event.Round))
            return;

        FinishRelay(s);
        s.Columns = null;
        s.Event = ev;
        s.Meet.Events.Add(ev);
        s.Subgroup = null;
        s.Last = null;
    }

    /// <summary>Раунд из строки даты: «Результаты Предварительный (переплыв)» → «Предварительный (переплыв)».</summary>
    private static string? RoundOf(SplashLine dateLine)
    {
        var rest = SplashPageReader.Squeeze(string.Join(' ', dateLine.Cells.Skip(1).Select(c => c.Text)));
        var i = rest.IndexOf("Результаты", StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        rest = rest[(i + "Результаты".Length)..].Trim();
        return rest.Length == 0 ? null : rest;
    }

    /// <summary>Служебные строки, которые бывают и над таблицей, и внутри неё: дата, очки, раунд, даты старта.</summary>
    private static bool ReadHeading(State s, SplashLine line, string text)
    {
        var ev = s.Event!;
        var first = line.Cells[0].Text;

        if (DateLineRx().Match(first) is { Success: true } dm
            && line.Cells.Skip(1).All(c => !IsTime(c.Text) || c.Text.Contains(':') && c.Text.Length == 5))
        {
            // Дата рождения в строке результата сюда не попадает: там дата — не первая ячейка.
            ev.Date ??= Date(dm.Groups[1].Value);
            if (dm.Groups[2].Success) ev.StartTime ??= dm.Groups[2].Value;
            ev.Round ??= RoundOf(line);
            return true;
        }

        if (text.StartsWith("Очки:", StringComparison.Ordinal))
        {
            ev.PointsSystem ??= text["Очки:".Length..].Trim();
            return true;
        }

        if (text.StartsWith("Норматив ", StringComparison.Ordinal)) return true;   // нормативы разрядов над таблицей (2015, 2018)

        if (RoundLineRx().IsMatch(text))
        {
            ev.Round ??= text;
            return true;
        }

        return MeetDatesRx().IsMatch(text);
    }

    private static bool ReadRecordLine(State s, SplashLine line)
    {
        // «Mad Wave Challenge 12 | 33.61 | ФАМИЛИЯ Имя | RUS | Брест (BLR) | 05.11.2017»
        var cells = line.Cells;
        if (cells.Count < 4 || !IsTime(cells[1].Text) || cells[0].Bold || cells[1].Bold
            || IsPlaceOrStatus(cells[0].Text) || !cells[2].Text.Any(char.IsLetter))
            return false;
        // На странице-продолжении рекорды печатаются заново — второй раз не записываем.
        if (s.Event!.Records.Any(x => x.Label == cells[0].Text && x.Time == cells[1].Text)) return true;
        var date = Date(cells[^1].Text);
        var middle = cells.Skip(3).Take(cells.Count - 3 - (date is null ? 0 : 1)).Select(c => c.Text).ToList();
        s.Event!.Records.Add(new SplashRecordLine(
            cells[0].Text, cells[1].Text, Centis(cells[1].Text), cells[2].Text,
            middle.Count > 1 ? middle[0] : null,
            middle.Count > 1 ? string.Join(' ', middle.Skip(1)) : middle.FirstOrDefault(),
            date));
        return true;
    }

    // ── шапка таблицы ────────────────────────────────────────────────────────────────────────

    private static SplashColumns? ReadColumns(State s, SplashLine header, IEnumerable<SplashLine> below)
    {
        var rows = below.TakeWhile(l => !IsEventHeader(l)).Where(LooksLikeResultRow).ToList();
        return s.ColumnsMemory.Read(header, s.Event!.IsRelay, rows);
    }

    private static bool IsSubgroup(SplashLine line, string text) =>
        line.Cells.Count <= 3 && line.Cells.All(c => !c.Bold)
        && AgeTextRx().IsMatch(text) && !IsPlaceOrStatus(line.Cells[0].Text);

    // ── строка результата ────────────────────────────────────────────────────────────────────

    /// <summary>Строка команды в таблице эстафеты (в отличие от строки участников): есть место, статус или жирное время.</summary>
    private static bool LooksLikeResultRow(SplashLine line)
    {
        var first = line.Cells[0].Text;
        return line.Cells.Any(c => c.Bold) || IsPlaceOrStatus(first) || TrySplitPlace(first, out _, out _);
    }

    private static void ReadResultRow(State s, int page, SplashLine line)
    {
        var col = s.Columns!;
        var cells = SplitGluedYear(line.Cells, col);
        var birth = cells.FirstOrDefault(c => Math.Abs(c.X - col.BirthX) <= ColumnTolerance && IsBirth(c.Text));

        // Без рождения строку принимаем, только если она явно результат (место/статус/жирное время).
        if (birth is null && !LooksLikeResultRow(line))
        {
            s.Meet.Unparsed.Add(new SplashNote(page, line.Text, "в таблице: не результат, не отсечки, не подзаголовок"));
            return;
        }

        // Слева направо: место и имя | рождение | разряд, регион, команда | хвост со временем.
        var nameEnd = birth?.X ?? col.BirthX - ColumnTolerance;
        var teamStart = birth is null ? nameEnd : birth.X + 0.5;
        var r = new SplashResult { Page = page, AgeSubgroup = s.Subgroup };
        ReadPlaceAndName(s, page, line, col, r, cells.Where(c => c.X < nameEnd));
        if (birth is not null) SetBirth(r, birth.Text, s.Event!.Date);
        ReadTeam(col, r, cells.Where(c => c.X > teamStart && c.X < col.TailX));
        r.AchievedRank = ReadTail(s, page, line, r);

        SharePlace(s, page, line, r);
        s.Event!.Results.Add(r);
        s.Last = r;
    }

    /// <summary>Длинное имя упирается в колонку рождения («ДЛИННОФАМИЛЬНАЯ, Анна2004») — год отдельной ячейкой.</summary>
    private static List<SplashCell> SplitGluedYear(IReadOnlyList<SplashCell> cells, SplashColumns col) => cells
        .SelectMany(c => c.X < col.BirthX - ColumnTolerance && TrySplitYear(c.Text, out var name, out var year)
            ? new[] { c with { Text = name }, c with { X = col.BirthX, Text = year } }
            : [c])
        .ToList();

    private static void ReadPlaceAndName(
        State s, int page, SplashLine line, SplashColumns col, SplashResult r, IEnumerable<SplashCell> cells)
    {
        var place = string.Empty;
        var name = new List<string>();
        foreach (var c in cells)
        {
            var inPlaceColumn = c.X < col.NameX - SplashColumns.Slack;   // колонка имени неизвестна → false
            if (name.Count == 0 && (inPlaceColumn || IsPlaceOrStatus(c.Text))) place += c.Text;
            else name.Add(c.Text);
        }

        // «1.ПЕРВЫЙ Глеб» одной ячейкой (2016, 2025): она попала либо в место, либо в имя.
        if (name.Count == 0 && TrySplitPlace(place, out var number, out var rest))
            (place, name) = (number, [rest]);
        else if (name.Count > 0 && place.Length == 0 && TrySplitPlace(name[0], out number, out rest))
            (place, name[0]) = (number, rest);

        SetPlace(s, page, line, r, place);
        var full = SplashPageReader.Squeeze(string.Join(' ', name));
        (r.LastName, r.FirstName) = SplashPersonName.Split(full);
        r.FullName = $"{r.LastName} {r.FirstName}".Trim();
        if (full.Length == 0) s.Meet.Warnings.Add(new SplashNote(page, line.Text, "результат без фамилии"));
    }

    private static void SetPlace(State s, int page, SplashLine line, SplashResultBase r, string text)
    {
        if (text.Length == 0) return;
        r.Place = Place(text);
        r.Status = Status(text);
        if (r.Place is null && r.Status is null)
            s.Meet.Warnings.Add(new SplashNote(page, line.Text, $"в колонке места — «{text}»"));
    }

    private static void SetBirth(SplashResult r, string text, DateOnly? eventDate)
    {
        r.BirthDate = Date(text);
        r.BirthYear = IsYear(text) ? Year(text, eventDate) : r.BirthDate?.Year;
    }

    /// <summary>Разряд заявки, код региона и команда.</summary>
    private static void ReadTeam(SplashColumns col, SplashResult r, IEnumerable<SplashCell> cells)
    {
        var team = new List<string>();
        foreach (var c in cells)
        {
            var beforeTeam = c.X < col.TeamX - SplashColumns.Slack;
            // Код региона бывает и до команды (2023–2025), и после неё своей колонкой (2020–2022, часть 2024).
            if (beforeTeam && SplashRank.Read(c.Text) is string rank) r.EntryRank = rank;
            else if (r.RegionCode is null && (beforeTeam || team.Count > 0 && RegionCodeRx().IsMatch(c.Text))) r.RegionCode = c.Text;
            else team.Add(c.Text);
        }

        r.Team = SplashPageReader.Squeeze(string.Join(' ', team));
        if (TrySplitReaction(r.Team, out var name, out var reaction)) (r.Team, r.ReactionTime) = (name, reaction);
    }

    /// <summary>Хвост строки: R.T., время (жирное), отметка «РС», норматив, очки, «Q».</summary>
    /// <returns>Норматив, если напечатан.</returns>
    private static string? ReadTail(State s, int page, SplashLine line, SplashResultBase r)
    {
        string? achieved = null;
        foreach (var c in line.Cells.Where(c => c.X >= s.Columns!.TailX))
        {
            var t = c.Text;
            if (t == "-") continue;

            // «A I», «R III» (2015, 2016): отбор в финал и норматив одной ячейкой.
            if (QualifierAndRankRx().Match(t) is { Success: true } both)
            {
                r.Qualifier = both.Groups[1].Value;
                t = both.Groups[2].Value;
            }

            if (r.Time is null && Centis(t) is int centis) (r.Time, r.TimeCentis) = (t, centis);
            else if (r.Time is null && r.ReactionTime is null && IsReaction(t)) r.ReactionTime = Reaction(t);
            else if (QualifierRx().IsMatch(t)) r.Qualifier = t;
            else if (SplashRank.ReadTail(t) is var (record, rank, number))
            {
                if (record) r.SeriesRecord = true;
                achieved = rank ?? achieved;
                if (number is not null) SetPoints(s, r, number);
            }
            else s.Meet.Warnings.Add(new SplashNote(page, line.Text, $"в хвосте строки — «{t}»"));
        }
        return achieved;
    }

    /// <summary>
    /// Целое число — очки по таблице мира: у них своя колонка («Очки WA», «Очки FINA») или строка
    /// «Очки: FINA 2015» / «Очки: AQUA 2026» над таблицей. Очки серии печатаются с запятой («60,00»).
    /// «Мэд Вейв Классик» (2026): очков серии нет, колонка названа просто «очки», а в ней — очки
    /// World Aquatics; узнаём их только по строке «Очки: AQUA 2026».
    /// </summary>
    private static void SetPoints(State s, SplashResultBase r, string number)
    {
        var wholeIsWa = s.Columns!.HasWaPoints || IsWorldTable(s.Event!.PointsSystem);
        if (wholeIsWa && !number.Contains(',')) r.WaPoints = int.Parse(number, CultureInfo.InvariantCulture);
        else r.Points = decimal.Parse(number.Replace(',', '.'), CultureInfo.InvariantCulture);
    }

    /// <summary>Строка «Очки: …» называет таблицу очков мира: «FINA 2015», «AQUA 2026», «WA 2025».</summary>
    private static bool IsWorldTable(string? pointsSystem) =>
        pointsSystem is not null && WorldTables.Any(t => pointsSystem.StartsWith(t, StringComparison.OrdinalIgnoreCase));

    private static readonly string[] WorldTables = ["FINA", "AQUA", "WA ", "World Aquatics"];

    /// <summary>
    /// Строка с временем, но без номера места — делёж: Splash печатает номер только у первого из
    /// пловцов с одинаковым временем (15. … 31.67 / — … 31.67 / 17. …). Проверено на 26 файлах.
    /// </summary>
    private static void SharePlace(State s, int page, SplashLine line, SplashResultBase r)
    {
        if (r.Place is not null || r.Status is not null || r.TimeCentis is null) return;
        if (s.Last is { Place: not null, TimeCentis: int prev } last && last.AgeSubgroup == r.AgeSubgroup)
        {
            r.Place = last.Place;
            r.PlaceShared = true;
            last.PlaceShared = true;
            // Казань 2024: шесть строк без номера при времени на 0,01–0,05 хуже строки выше; нумерация
            // дальше идёт как при делёже (7. / — / 9.). Место ставим то же, но случай выписываем.
            if (prev != r.TimeCentis)
                s.Meet.Warnings.Add(new SplashNote(page, line.Text, $"место без номера при другом времени, чем строкой выше ({last.Time} / {r.Time})"));
            return;
        }
        s.Meet.Warnings.Add(new SplashNote(page, line.Text, "время есть, места нет, и строки с местом над ней нет"));
    }

    // ── отсечки ──────────────────────────────────────────────────────────────────────────────

    private static void ReadSplits(State s, int page, SplashLine line)
    {
        if (s.Last is null)
        {
            s.Meet.Unparsed.Add(new SplashNote(page, line.Text, "отсечки без строки результата над ними"));
            return;
        }

        // Читаем по меткам («25m:»), не по положению: после метки — время нарастающим итогом и время отрезка.
        int? distance = null;
        string? cumulative = null;
        void Flush(string? lap)
        {
            if (distance is int d && cumulative is not null)
                s.Last!.Splits.Add(new SplashSplit(d, cumulative, Centis(cumulative), lap, lap is null ? null : Centis(lap)));
            distance = null;
            cumulative = null;
        }

        foreach (var c in line.Cells)
        {
            if (SplitLabelRx().Match(c.Text) is { Success: true } lm)
            {
                Flush(null);
                distance = int.Parse(lm.Groups[1].Value, CultureInfo.InvariantCulture);
            }
            else if (distance is null || !IsTime(c.Text))
            {
                s.Meet.Warnings.Add(new SplashNote(page, line.Text, $"в строке отсечек — «{c.Text}»"));
            }
            else if (cumulative is null) cumulative = c.Text;
            else Flush(c.Text);
        }
        Flush(null);

        // В строке метки идут через одну (25, 75, 125… / 50, 100, 150…) — возвращаем порядок дистанции.
        s.Last.Splits.Sort((a, b) => a.DistanceMeters.CompareTo(b.DistanceMeters));
    }

    /// <summary>
    /// В части файлов (Руза 2021, 2022) у отсечки одно число — время отрезка, а не нарастающий итог:
    /// «25m: 15.38  50m: 17.95» при результате 33.33. Узнаём по файлу целиком: если у строк с
    /// одиночными числами сумма сходится с итоговым временем чаще, чем последнее число, — это
    /// отрезки. Итог тогда досчитываем сами; где сумма не сходится (пропущенные касания) — итог
    /// оставляем пустым и выписываем строку.
    /// </summary>
    private static void FixLapOnlySplits(SplashMeet meet)
    {
        var rows = AllResults(meet)
            .Where(r => r.Splits.Count > 0 && r.TimeCentis is not null && r.Splits.All(x => x.Lap is null && x.CumulativeCentis is not null))
            .ToList();
        var asLaps = rows.Count(r => r.Splits.Count > 1 && r.Splits.Sum(x => x.CumulativeCentis!.Value) == r.TimeCentis);
        var asTotals = rows.Count(r => r.Splits.Count > 1 && r.Splits[^1].CumulativeCentis == r.TimeCentis);
        if (asLaps <= asTotals) return;

        foreach (var r in rows)
        {
            var fits = r.Splits.Sum(x => x.CumulativeCentis!.Value) == r.TimeCentis;
            var total = 0;
            for (var i = 0; i < r.Splits.Count; i++)
            {
                var lap = r.Splits[i];
                total += lap.CumulativeCentis!.Value;
                r.Splits[i] = new SplashSplit(lap.DistanceMeters, fits ? FormatCentis(total) : null, fits ? total : null, lap.Cumulative, lap.CumulativeCentis);
            }
            if (!fits)
                meet.Warnings.Add(new SplashNote(r.Page, r.Time + " :: " + string.Join(' ', r.Splits.Select(x => $"{x.DistanceMeters}m: {x.Lap}")),
                    "отрезки в сумме не дают итоговое время (пропущены отсечки)"));
        }
    }

    // ── эстафеты ─────────────────────────────────────────────────────────────────────────────

    private static void ReadRelayRow(State s, int page, SplashLine line)
    {
        FinishRelay(s);
        var col = s.Columns!;
        var r = new SplashRelayResult { Page = page, AgeSubgroup = s.Subgroup };
        var place = string.Empty;
        var entry = new List<string>();
        var team = new List<string>();

        foreach (var c in line.Cells.Where(c => c.X < col.TailX))
        {
            var atStart = entry.Count == 0 && team.Count == 0;
            if (atStart && IsPlaceOrStatus(c.Text)) place += c.Text;
            else if (atStart && place.Length == 0 && TrySplitPlace(c.Text, out var number, out var rest))
            {
                place = number;   // «1.Волна» одной ячейкой (Казань 2016)
                entry.Add(rest);
            }
            else if (c.X < col.BirthX - ColumnTolerance) entry.Add(c.Text);
            else if (r.RegionCode is null && RegionCodeRx().IsMatch(c.Text) && Math.Abs(c.X - col.TeamX) > SplashColumns.Slack) r.RegionCode = c.Text;
            else team.Add(c.Text);
        }

        SetPlace(s, page, line, r, place);
        r.EntryName = SplashPageReader.Squeeze(string.Join(' ', entry));
        r.Team = SplashPageReader.Squeeze(string.Join(' ', team));
        if (TeamNumberRx().Match(r.EntryName) is { Success: true } nm)
            r.TeamNumber = int.Parse(nm.Groups[1].Value, CultureInfo.InvariantCulture);

        if (ReadTail(s, page, line, r) is string rank)
            s.Meet.Warnings.Add(new SplashNote(page, line.Text, $"у эстафеты разряд «{rank}»"));

        SharePlace(s, page, line, r);
        s.Event!.Relays.Add(r);
        s.Last = r;
        s.Relay = r;
        s.RelayRow = 0;
    }

    private static void ReadRelayMembers(State s, int page, SplashLine line)
    {
        if (s.Relay is null)
        {
            s.Meet.Unparsed.Add(new SplashNote(page, line.Text, "участники эстафеты без строки команды над ними"));
            return;
        }

        // «ФАМИЛИЯ Имя | 08 | +0,53 | 33.85» — дважды в строке; R.T. и года может не быть.
        // R.T. обычно «+0,53», но у смены бывает и «0.00» — тогда в строке два числа вида времени:
        // первое — R.T., второе — время этапа.
        string? name = null;
        double nameX = 0;
        int? year = null;
        var values = new List<string>();
        var found = 0;
        void Flush()
        {
            if (name is null) return;
            var time = values.Count > 0 && IsTime(values[^1]) ? values[^1] : null;
            var rtText = values.Count > (time is null ? 0 : 1) ? values[0] : null;
            decimal? rt = rtText is null ? null : Reaction(rtText);
            s.RelayMembers.Add((s.RelayRow, nameX, new SplashRelayLeg(0, name, year, rt, time, time is null ? null : Centis(time))));
            found++;
            name = null; year = null; values.Clear();
        }

        foreach (var c in line.Cells)
        {
            var t = c.Text;
            if (name is not null && year is null && values.Count == 0 && IsYear(t)) year = Year(t, s.Event!.Date);
            else if (name is not null && values.Count < 2 && (IsReaction(t) || IsTime(t))) values.Add(t);
            else if (t.Any(char.IsLetter))
            {
                Flush();
                name = SplashPageReader.Squeeze(t);
                nameX = c.X;
            }
            else s.Meet.Warnings.Add(new SplashNote(page, line.Text, $"в строке участников эстафеты — «{t}»"));
        }
        Flush();

        if (found == 0) s.Meet.Unparsed.Add(new SplashNote(page, line.Text, "в таблице эстафеты: не команда и не участники"));
        s.RelayRow++;
    }

    /// <summary>Расставляет участников по этапам: сверху вниз по левой колонке, потом по правой.</summary>
    private static void FinishRelay(State s)
    {
        if (s.Relay is not null && s.RelayMembers.Count > 0)
        {
            var columns = new List<double>();
            foreach (var x in s.RelayMembers.Select(m => m.X).OrderBy(x => x))
                if (columns.Count == 0 || x - columns[^1] > 20) columns.Add(x);
            int ColumnOf(double x) => columns.FindLastIndex(c => c <= x + 0.01);

            var leg = 1;
            foreach (var m in s.RelayMembers.OrderBy(m => ColumnOf(m.X)).ThenBy(m => m.Row))
                s.Relay.Legs.Add(m.Leg with { Leg = leg++ });
        }
        s.RelayMembers.Clear();
        s.Relay = null;
    }

    [GeneratedRegex(@"^Дистанция\s+(\d+)\s*(,?)\s*(.*)$")]
    private static partial Regex EventHeaderRx();

    [GeneratedRegex(@"^(?<gender>[^,\d]+?)\s*,\s*(?:(?<legs>\d+)\s*[xXхХ]\s*)?(?<dist>\d+)\s*m?\s+(?<tail>.*)$")]
    private static partial Regex EventBodyRx();

    [GeneratedRegex(@"(?:,\s*)?\b((?:Предварительный|Финальный|Финал)\b(?:\s*\(переплыв\))?)")]
    private static partial Regex RoundInHeaderRx();

    [GeneratedRegex(@"^(?:предварительные|финальные|окончательные)\s+результаты$|^переплыв$|^финал$", RegexOptions.IgnoreCase)]
    private static partial Regex RoundLineRx();

    [GeneratedRegex(@"^(\d{2}\.\d{2}\.\d{2}(?:\d{2})?)(?:\s*-\s*(\d{1,2}:\d{2}))?$")]
    private static partial Regex DateLineRx();

    [GeneratedRegex(@"^\d{1,2}\s*-\s*\d{1,2}\s+\p{L}+\s+\d{4}\s*г[./]")]
    private static partial Regex MeetDatesRx();

    [GeneratedRegex(@"^(?:РС|RC)?[Il]{1,2}$")]
    private static partial Regex RomanHeadRx();

    [GeneratedRegex(@"^[Il]{1,2}(?:юн\.?)?$")]
    private static partial Regex RomanTailRx();

    [GeneratedRegex(@"^(\d+)m:$")]
    private static partial Regex SplitLabelRx();

    [GeneratedRegex(@"^[QqRrAА?]$")]
    private static partial Regex QualifierRx();

    [GeneratedRegex(@"^([QqRrAА?])\s+(\S.*)$")]
    private static partial Regex QualifierAndRankRx();

    [GeneratedRegex(@"^[A-ZА-ЯЁ]{2,5}$|^[А-ЯЁ]-[А-ЯЁ]$")]
    private static partial Regex RegionCodeRx();

    [GeneratedRegex(@"(?<!№)\s(\d{1,2})$")]
    private static partial Regex TeamNumberRx();

    [GeneratedRegex(@"лет\)?$|лет и старше|и старше\)?$|и младше\)?$")]
    private static partial Regex AgeTextRx();
}
