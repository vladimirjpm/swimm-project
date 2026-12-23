using System.Globalization;
using System.Text.RegularExpressions;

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
/// </summary>
public sealed partial class SplashResultsParser
{
    /// <summary>Ячейка стоит «в колонке», если её X отличается от X заголовка не больше (pt).</summary>
    private const double ColumnTolerance = 3;

    /// <summary>Хвост строки (R.T., время, норматив, очки) начинается левее своего заголовка не больше чем на (pt).</summary>
    private const double TailLead = 25;

    /// <summary>Подвал страницы — строки не выше строки «Splash Meet Manager» больше чем на (pt).</summary>
    private const double FooterHeight = 32;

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
        foreach (var page in pages)
        {
            state.Meet.Warnings.AddRange(page.Notes);
            var lines = SplitFooter(page, state.Meet);
            for (var i = 0; i < lines.Count; i++)
                ReadLine(state, page.Number, lines, i);
        }
        FinishRelay(state);
        FixLapOnlySplits(state.Meet);

        if (state.Meet.Events.Count == 0)
            throw new InvalidOperationException(
                "В файле нет ни одной строки «Дистанция N» — это не итоговый протокол Splash Meet Manager?");
        return state.Meet;
    }

    // ── состояние ────────────────────────────────────────────────────────────────────────────

    private sealed class State
    {
        public readonly SplashMeet Meet = new();
        public SplashEvent? Event;
        public Columns? Columns;
        public string? Subgroup;
        public SplashResultBase? Last;
        public SplashRelayResult? Relay;
        public readonly List<(int Row, double X, SplashRelayLeg Leg)> RelayMembers = [];
        public int RelayRow;
    }

    /// <summary>X заголовков таблицы. Null — такой колонки в этой таблице нет.</summary>
    private sealed record Columns(
        double? NameX, double BirthX, double TeamX, double? RtX, double ResultX, bool HasWaPoints)
    {
        /// <summary>Таблица эстафеты: колонки «Фамилия, Имя» нет.</summary>
        public bool IsRelay => NameX is null;

        public double TailX => (RtX ?? ResultX) - TailLead;
    }

    // ── подвал ───────────────────────────────────────────────────────────────────────────────

    private static List<SplashLine> SplitFooter(SplashPage page, SplashMeet meet)
    {
        var splash = page.Lines.FirstOrDefault(l => l.Cells.Any(c => c.Text.StartsWith("Splash Meet Manager", StringComparison.Ordinal)));
        if (splash is null) return page.Lines.ToList();

        var body = new List<SplashLine>();
        var footerTopSeen = false;
        foreach (var line in page.Lines)
        {
            if (line.Y > splash.Y + FooterHeight) { body.Add(line); continue; }

            var text = line.Text;
            if (ReferenceEquals(line, splash))
            {
                if (meet.SplashVersion is null && VersionRx().Match(text) is { Success: true } vm)
                    meet.SplashVersion = vm.Groups[1].Value;
                continue;
            }

            // Две строки над «Splash Meet Manager»: бассейн и место с датами. Раскладка плавает
            // («ЦВВС …, 25 метров» / «г. Санкт-Петербург, 25-26 января 2020 г.» или «ДВВС "Руза"» /
            // «Бассейн 25м»), поэтому храним обе левые ячейки как есть, а длину ищем в обеих.
            var left = line.Cells[0].Text;
            if (PoolRx().Match(left) is { Success: true } pm)
                meet.PoolLengthMeters ??= int.Parse(pm.Groups[1].Value, CultureInfo.InvariantCulture);
            if (!footerTopSeen) { meet.Venue ??= left; footerTopSeen = true; }
            else meet.PlaceAndDates ??= left;

            // Хронометраж — правая ячейка строки без адреса сайта («OMEGA ARES 21», «ALGE-TIMING»).
            if (meet.Timing is null && line.Cells.Count > 1
                && TimingRx().IsMatch(line.Cells[^1].Text))
                meet.Timing = line.Cells[^1].Text;
        }
        return body;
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

        if (IsTableHeader(line))
        {
            s.Columns = ReadColumns(line);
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

        if (s.Columns.IsRelay)
        {
            if (LooksLikeResultRow(line)) ReadRelayRow(s, page, line);
            else ReadRelayMembers(s, page, line);
            return;
        }

        ReadResultRow(s, page, line);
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
            && line.Cells.Skip(1).All(c => !TimeRx().IsMatch(c.Text) || c.Text.Contains(':') && c.Text.Length == 5))
        {
            // Дата рождения в строке результата сюда не попадает: там дата — не первая ячейка.
            ev.Date ??= ParseDate(dm.Groups[1].Value);
            if (dm.Groups[2].Success) ev.StartTime ??= dm.Groups[2].Value;
            ev.Round ??= RoundOf(line);
            return true;
        }

        if (text.StartsWith("Очки:", StringComparison.Ordinal))
        {
            ev.PointsSystem ??= text["Очки:".Length..].Trim();
            return true;
        }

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
        if (cells.Count < 4 || !TimeRx().IsMatch(cells[1].Text) || cells[0].Bold || cells[1].Bold
            || PlaceRx().IsMatch(cells[0].Text) || StatusRx().IsMatch(cells[0].Text) || !cells[2].Text.Any(char.IsLetter))
            return false;
        // На странице-продолжении рекорды печатаются заново — второй раз не записываем.
        if (s.Event!.Records.Any(x => x.Label == cells[0].Text && x.Time == cells[1].Text)) return true;
        var date = FullDateRx().IsMatch(cells[^1].Text) ? ParseDate(cells[^1].Text) : null;
        var middle = cells.Skip(3).Take(cells.Count - 3 - (date is null ? 0 : 1)).Select(c => c.Text).ToList();
        s.Event!.Records.Add(new SplashRecordLine(
            cells[0].Text, cells[1].Text, Centis(cells[1].Text), cells[2].Text,
            middle.Count > 1 ? middle[0] : null,
            middle.Count > 1 ? string.Join(' ', middle.Skip(1)) : middle.FirstOrDefault(),
            date));
        return true;
    }

    // ── шапка таблицы ────────────────────────────────────────────────────────────────────────

    private static bool IsTableHeader(SplashLine line) =>
        line.Cells[0].Text.StartsWith("место", StringComparison.OrdinalIgnoreCase)
        && line.Cells.Any(c => c.Text.Contains("оманда", StringComparison.OrdinalIgnoreCase));

    private static Columns? ReadColumns(SplashLine line)
    {
        double? name = null, birth = null, team = null, rt = null, result = null;
        var wa = false;
        foreach (var c in line.Cells)
        {
            var t = c.Text.ToLowerInvariant();
            if (t.Contains("фамилия"))
            {
                // «МестоФамилия, Имя» одной ячейкой (кернинг склеил) — X колонки имени неизвестен,
                // место и имя тогда разделяем по содержимому. Маркер «колонка есть» — NaN.
                name = t.StartsWith("место", StringComparison.Ordinal) ? double.NaN : c.X;
            }
            else if (t is "г/р" or "г.р." or "д/р" || t.StartsWith("дата", StringComparison.Ordinal)) birth = c.X;
            else if (t.StartsWith("команда", StringComparison.Ordinal)) team = c.X;
            else if (t.StartsWith("r.t", StringComparison.Ordinal)) rt = c.X;
            else if (t.StartsWith("рез", StringComparison.Ordinal)) result = c.X;
            else if (t.Contains("wa")) wa = true;
        }
        if (birth is null || team is null || result is null) return null;
        return new Columns(name, birth.Value, team.Value, rt, result.Value, wa);
    }

    private static bool IsSubgroup(SplashLine line, string text) =>
        line.Cells.Count <= 3 && line.Cells.All(c => !c.Bold)
        && AgeTextRx().IsMatch(text) && !PlaceRx().IsMatch(line.Cells[0].Text) && !StatusRx().IsMatch(line.Cells[0].Text);

    // ── строка результата ────────────────────────────────────────────────────────────────────

    /// <summary>Строка команды в таблице эстафеты (в отличие от строки участников): есть место, статус или жирное время.</summary>
    private static bool LooksLikeResultRow(SplashLine line)
    {
        var first = line.Cells[0].Text;
        return line.Cells.Any(c => c.Bold) || PlaceRx().IsMatch(first) || StatusRx().IsMatch(first);
    }

    private static void ReadResultRow(State s, int page, SplashLine line)
    {
        var col = s.Columns!;
        var cells = line.Cells;
        var birthIdx = cells.ToList().FindIndex(c =>
            Math.Abs(c.X - col.BirthX) <= ColumnTolerance && (YearRx().IsMatch(c.Text) || FullDateRx().IsMatch(c.Text)));

        // Без рождения строку принимаем, только если она явно результат (место/статус/жирное время).
        if (birthIdx < 0 && !LooksLikeResultRow(line))
        {
            s.Meet.Unparsed.Add(new SplashNote(page, line.Text, "в таблице: не результат, не отсечки, не подзаголовок"));
            return;
        }

        var r = new SplashResult { Page = page, AgeSubgroup = s.Subgroup };
        var leftEnd = birthIdx >= 0 ? cells[birthIdx].X : col.BirthX - ColumnTolerance;
        var nameParts = new List<string>();
        var placeText = string.Empty;
        foreach (var c in cells.Where(c => c.X < leftEnd))
        {
            var inPlaceColumn = col.NameX is double nx && !double.IsNaN(nx) && c.X < nx - 1.5;
            if (nameParts.Count == 0 && (inPlaceColumn || PlaceRx().IsMatch(c.Text) || StatusRx().IsMatch(c.Text)))
                placeText += c.Text;
            else
                nameParts.Add(c.Text);
        }

        // Слипшееся «1.МИХАЙЛОВА Варвара» (2025).
        if (nameParts.Count == 0 && GluedPlaceRx().Match(placeText) is { Success: true } gm)
        {
            placeText = gm.Groups[1].Value;
            nameParts.Add(gm.Groups[2].Value);
        }
        else if (nameParts.Count > 0 && placeText.Length == 0 && GluedPlaceRx().Match(nameParts[0]) is { Success: true } gm2)
        {
            placeText = gm2.Groups[1].Value;
            nameParts[0] = gm2.Groups[2].Value;
        }

        SetPlace(s, page, line, r, placeText);
        SetName(r, SplashPageReader.Squeeze(string.Join(' ', nameParts)));
        if (r.FullName.Length == 0)
            s.Meet.Warnings.Add(new SplashNote(page, line.Text, "результат без фамилии"));

        if (birthIdx >= 0)
        {
            var b = cells[birthIdx].Text;
            if (YearRx().IsMatch(b)) r.BirthYear = int.Parse(b, CultureInfo.InvariantCulture);
            else
            {
                r.BirthDate = ParseDate(b);
                r.BirthYear = r.BirthDate?.Year;
            }
        }

        var afterBirth = birthIdx >= 0 ? cells[birthIdx].X + 0.5 : leftEnd;
        var team = new List<string>();
        foreach (var c in cells.Where(c => c.X > afterBirth && c.X < col.TailX))
        {
            if (c.X < col.TeamX - 1.5)
            {
                // Между рождением и командой: разряд заявки и (2023–2025) код региона.
                if (Rank(c.Text) is string rank) r.EntryRank = rank;
                else if (r.RegionCode is null) r.RegionCode = c.Text;
                else team.Add(c.Text);
            }
            else if (team.Count > 0 && r.RegionCode is null && RegionCodeRx().IsMatch(c.Text))
            {
                // После команды (2020–2022, часть 2024): код региона своей колонкой.
                r.RegionCode = c.Text;
            }
            else
            {
                team.Add(c.Text);
            }
        }
        r.Team = SplashPageReader.Squeeze(string.Join(' ', team));
        // Длинная команда упирается в колонку R.T., и реакция печатается вплотную: «г. Кемерово+0,69».
        if (GluedReactionRx().Match(r.Team) is { Success: true } glued)
        {
            r.Team = r.Team[..glued.Index].TrimEnd();
            r.ReactionTime = decimal.Parse(glued.Value.Replace(',', '.'), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        }

        ReadTail(s, page, line, col, r, (rank, record) =>
        {
            if (rank is not null) r.AchievedRank = rank;
            if (record) r.SeriesRecord = true;
        });

        SharePlace(s, page, line, r);
        s.Event!.Results.Add(r);
        s.Last = r;
    }

    private static void SetPlace(State s, int page, SplashLine line, SplashResultBase r, string placeText)
    {
        if (placeText.Length == 0) return;
        if (PlaceRx().Match(placeText) is { Success: true } pm)
            r.Place = int.Parse(pm.Groups[1].Value, CultureInfo.InvariantCulture);
        else if (StatusRx().IsMatch(placeText))
            r.Status = placeText;
        else
            s.Meet.Warnings.Add(new SplashNote(page, line.Text, $"в колонке места — «{placeText}»"));
    }

    private static void SetName(SplashResult r, string full)
    {
        r.FullName = full;
        // Фамилия напечатана прописными, имя — с прописной; бывают двойные фамилии и «В.» вместо имени.
        var words = full.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var n = 0;
        while (n < words.Length && IsUpperWord(words[n])) n++;
        if (n == words.Length && n > 1) n--;       // «ИВАНОВ В.» / всё прописными: последнее слово — имя
        if (n == 0 && words.Length > 0) n = 1;
        r.LastName = string.Join(' ', words.Take(n));
        r.FirstName = string.Join(' ', words.Skip(n));
    }

    private static bool IsUpperWord(string w) =>
        w.Any(char.IsLetter) && w.Where(char.IsLetter).All(char.IsUpper) && w.Count(char.IsLetter) > 1;

    /// <summary>Хвост строки: R.T., время (жирное), отметка «РС», норматив, очки, «Q».</summary>
    private static void ReadTail(
        State s, int page, SplashLine line, Columns col, SplashResultBase r, Action<string?, bool> rankAndRecord)
    {
        foreach (var c in line.Cells.Where(c => c.X >= col.TailX))
        {
            var t = c.Text;
            if (t == "-") continue;

            if (r.Time is null && (c.Bold || TimeRx().IsMatch(t)) && Centis(t) is int centis)
            {
                r.Time = t;
                r.TimeCentis = centis;
                continue;
            }
            if (r.Time is null && r.ReactionTime is null && ReactionRx().IsMatch(t))
            {
                r.ReactionTime = decimal.Parse(t.Replace(',', '.'), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
                continue;
            }
            if (QualifierRx().IsMatch(t))
            {
                r.Qualifier = t;
                continue;
            }

            // «РСI», «РСкмс», «кмс», «60,00», «305» и их слипания («РСкмс60,00»).
            var body = NormalizeRank(t);
            var record = body.StartsWith("РС", StringComparison.Ordinal) || body.StartsWith("RC", StringComparison.Ordinal);
            if (record) body = body[2..];
            var rm = TailBodyRx().Match(body);
            if (!rm.Success || (body.Length == 0 && !record))
            {
                s.Meet.Warnings.Add(new SplashNote(page, line.Text, $"в хвосте строки — «{t}»"));
                continue;
            }

            rankAndRecord(rm.Groups["rank"].Success ? CanonRank(rm.Groups["rank"].Value) : null, record);
            if (rm.Groups["num"].Success)
            {
                var num = rm.Groups["num"].Value;
                if (col.HasWaPoints && !num.Contains(','))
                    r.WaPoints = int.Parse(num, CultureInfo.InvariantCulture);
                else
                    r.Points = decimal.Parse(num.Replace(',', '.'), CultureInfo.InvariantCulture);
            }
        }
    }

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
            else if (distance is null || !TimeRx().IsMatch(c.Text))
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
        var rows = meet.Events
            .SelectMany(e => e.Results.Cast<SplashResultBase>().Concat(e.Relays))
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

    private static string FormatCentis(int centis)
    {
        var minutes = centis / 6000;
        var rest = centis % 6000;
        return minutes > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{minutes}:{rest / 100:00}.{rest % 100:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{rest / 100}.{rest % 100:00}");
    }

    // ── эстафеты ─────────────────────────────────────────────────────────────────────────────

    private static void ReadRelayRow(State s, int page, SplashLine line)
    {
        FinishRelay(s);
        var col = s.Columns!;
        var r = new SplashRelayResult { Page = page, AgeSubgroup = s.Subgroup };
        var placeText = string.Empty;
        var entry = new List<string>();
        var team = new List<string>();

        foreach (var c in line.Cells.Where(c => c.X < col.TailX))
        {
            if (entry.Count == 0 && team.Count == 0 && (PlaceRx().IsMatch(c.Text) || StatusRx().IsMatch(c.Text)))
                placeText += c.Text;
            else if (c.X < col.BirthX - ColumnTolerance)
                entry.Add(c.Text);
            else if (r.RegionCode is null && RegionCodeRx().IsMatch(c.Text) && Math.Abs(c.X - col.TeamX) > 1.5)
                r.RegionCode = c.Text;
            else
                team.Add(c.Text);
        }

        SetPlace(s, page, line, r, placeText);
        r.EntryName = SplashPageReader.Squeeze(string.Join(' ', entry));
        r.Team = SplashPageReader.Squeeze(string.Join(' ', team));
        if (TeamNumberRx().Match(r.EntryName) is { Success: true } nm)
            r.TeamNumber = int.Parse(nm.Groups[1].Value, CultureInfo.InvariantCulture);

        ReadTail(s, page, line, col, r, (rank, record) =>
        {
            if (record) r.SeriesRecord = true;
            if (rank is not null) s.Meet.Warnings.Add(new SplashNote(page, line.Text, $"у эстафеты разряд «{rank}»"));
        });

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
            var time = values.Count > 0 && TimeRx().IsMatch(values[^1]) ? values[^1] : null;
            var rtText = values.Count > (time is null ? 0 : 1) ? values[0] : null;
            decimal? rt = rtText is null ? null : decimal.Parse(rtText.Replace(',', '.'), NumberStyles.Number | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
            s.RelayMembers.Add((s.RelayRow, nameX, new SplashRelayLeg(0, name, year, rt, time, time is null ? null : Centis(time))));
            found++;
            name = null; year = null; values.Clear();
        }

        foreach (var c in line.Cells)
        {
            var t = c.Text;
            if (name is not null && year is null && values.Count == 0 && ShortYearRx().IsMatch(t)) year = FullYear(t, s.Event!.Date);
            else if (name is not null && year is null && values.Count == 0 && YearRx().IsMatch(t)) year = int.Parse(t, CultureInfo.InvariantCulture);
            else if (name is not null && values.Count < 2 && (ReactionRx().IsMatch(t) || TimeRx().IsMatch(t))) values.Add(t);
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

    // ── значения ─────────────────────────────────────────────────────────────────────────────

    private static int FullYear(string twoDigits, DateOnly? eventDate)
    {
        var yy = int.Parse(twoDigits, CultureInfo.InvariantCulture);
        var limit = (eventDate?.Year ?? DateTime.UtcNow.Year) % 100;
        return yy <= limit ? 2000 + yy : 1900 + yy;
    }

    private static DateOnly? ParseDate(string s) =>
        DateOnly.TryParseExact(s, "dd.MM.yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    /// <summary>«31.81» / «1:10.25» / «10:02.33» → сотые секунды.</summary>
    internal static int? Centis(string time)
    {
        var m = TimeRx().Match(time);
        if (!m.Success) return null;
        var minutes = m.Groups[1].Success ? int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) : 0;
        return (minutes * 60 + int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) * 100
               + int.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture);
    }

    /// <summary>В файлах 2025 года римские цифры разряда набраны латинской «l»: «ll», «lюн».</summary>
    private static string NormalizeRank(string s) => s.Replace('l', 'I').Replace('І', 'I');

    /// <summary>Текст ячейки → разряд в едином виде («IIIюн», «кмс», «МС») или null, если это не разряд.</summary>
    internal static string? Rank(string cell)
    {
        var m = RankOnlyRx().Match(NormalizeRank(cell.Trim()));
        return m.Success ? CanonRank(m.Groups[1].Value) : null;
    }

    private static string CanonRank(string rank)
    {
        rank = rank.TrimEnd('.');
        if (rank.Length > 0 && rank[0] is >= '1' and <= '3') rank = new string('I', rank[0] - '0') + rank[1..];   // «1юн» (2023)
        return rank.ToLowerInvariant() switch
        {
            "кмс" => "кмс",
            "мс" => "МС",
            "мсмк" => "МСМК",
            "б/р" => "б/р",
            _ => rank,
        };
    }

    private const string RankPattern = @"I{1,3}(?:юн)?\.?|[123]юн\.?|(?i:кмс|мсмк|мс|б/р)";

    [GeneratedRegex(@"^Дистанция\s+(\d+)\s*(,?)\s*(.*)$")]
    private static partial Regex EventHeaderRx();

    [GeneratedRegex(@"^(?<gender>[^,\d]+?)\s*,\s*(?:(?<legs>\d+)\s*[xXхХ]\s*)?(?<dist>\d+)\s*m?\s+(?<tail>.*)$")]
    private static partial Regex EventBodyRx();

    [GeneratedRegex(@"(?:,\s*)?\b((?:Предварительный|Финальный|Финал)\b(?:\s*\(переплыв\))?)")]
    private static partial Regex RoundInHeaderRx();

    [GeneratedRegex(@"^(?:предварительные|финальные|окончательные)\s+результаты$|^переплыв$", RegexOptions.IgnoreCase)]
    private static partial Regex RoundLineRx();

    [GeneratedRegex(@"^(\d{2}\.\d{2}\.\d{4})(?:\s*-\s*(\d{1,2}:\d{2}))?$")]
    private static partial Regex DateLineRx();

    [GeneratedRegex(@"^\d{1,2}\s*-\s*\d{1,2}\s+\p{L}+\s+\d{4}\s*г\.")]
    private static partial Regex MeetDatesRx();

    [GeneratedRegex(@"^\d{2}\.\d{2}\.\d{4}$")]
    private static partial Regex FullDateRx();

    [GeneratedRegex(@"^(?:19|20)\d{2}$")]
    private static partial Regex YearRx();

    [GeneratedRegex(@"^\d{2}$")]
    private static partial Regex ShortYearRx();

    [GeneratedRegex(@"^(\d{1,3})\.$")]
    private static partial Regex PlaceRx();

    [GeneratedRegex(@"^(\d{1,3}\.)(\p{L}.*)$")]
    private static partial Regex GluedPlaceRx();

    [GeneratedRegex(@"^(?:DSQ|DNS|DNF|EXH|WDR|DQ)$")]
    private static partial Regex StatusRx();

    [GeneratedRegex(@"^(?:(\d{1,2}):)?(\d{1,2})\.(\d{2})$")]
    private static partial Regex TimeRx();

    [GeneratedRegex(@"^[+-]\d{1,2},\d{2}$")]
    private static partial Regex ReactionRx();

    [GeneratedRegex(@"(?<=\S)\s?[+-]\d,\d{2}$")]
    private static partial Regex GluedReactionRx();

    [GeneratedRegex(@"^(?:РС|RC)?[Il]{1,2}$")]
    private static partial Regex RomanHeadRx();

    [GeneratedRegex(@"^[Il]{1,2}(?:юн\.?)?$")]
    private static partial Regex RomanTailRx();

    [GeneratedRegex(@"^(\d+)m:$")]
    private static partial Regex SplitLabelRx();

    [GeneratedRegex(@"^[QqRr?]$")]
    private static partial Regex QualifierRx();

    [GeneratedRegex(@"^[A-ZА-ЯЁ]{2,5}$|^[А-ЯЁ]-[А-ЯЁ]$")]
    private static partial Regex RegionCodeRx();

    [GeneratedRegex(@"(?<!№)\s(\d{1,2})$")]
    private static partial Regex TeamNumberRx();

    [GeneratedRegex(@"лет\)?$|лет и старше|и старше\)?$|и младше\)?$")]
    private static partial Regex AgeTextRx();

    [GeneratedRegex(@"^(" + RankPattern + @")$")]
    private static partial Regex RankOnlyRx();

    [GeneratedRegex(@"^(?<rank>" + RankPattern + @")?(?<num>\d+(?:,\d+)?)?$")]
    private static partial Regex TailBodyRx();

    [GeneratedRegex(@"Splash Meet Manager,\s*([\d.]+)")]
    private static partial Regex VersionRx();

    [GeneratedRegex(@"\b(\d{2})\s*м(?:етр|\b)", RegexOptions.IgnoreCase)]
    private static partial Regex PoolRx();

    [GeneratedRegex(@"OMEGA|ARES|TIMING|TIMMING|ALGE|SWISS|COLORADO|DAKTRONICS", RegexOptions.IgnoreCase)]
    private static partial Regex TimingRx();
}
