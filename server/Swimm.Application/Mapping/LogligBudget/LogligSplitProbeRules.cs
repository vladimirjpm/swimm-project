using System.Globalization;
using Swimm.Application.Dtos;

namespace Swimm.Application.Mapping;

/// <summary>Что видно о соревновании (compID) из базы — вход <see cref="LogligSplitProbeRules.IsCandidate"/>.</summary>
/// <param name="HasIndividualResults">У его дней есть личные результаты.</param>
/// <param name="Answered">Хоть у одного дня <c>LogligHasSplits</c> уже задан.</param>
/// <param name="LastImportAt">Последний импорт дня (UTC); null — импорта нет.</param>
/// <param name="Complete">Затянуто целиком: день с датой окончания по «Входящим» уже в базе.</param>
/// <param name="HasLogligId">loglig-id известен.</param>
/// <param name="Tries">Сколько проб кончилось без ответа.</param>
public sealed record LogligSplitProbeFacts(
    bool HasIndividualResults, bool Answered, DateTime? LastImportAt, bool Complete, bool HasLogligId, int Tries);

/// <summary>Исход ОДНОЙ спрошенной дисциплины.</summary>
public enum LogligSplitProbeStep
{
    /// <summary>В PDF есть пловцы с отрезками.</summary>
    Yes,
    /// <summary>PDF разобран, отрезков ни у кого.</summary>
    Empty,
    /// <summary>У loglig PDF этой дисциплины нет (<c>LogligSplitPdfMissingException</c>).</summary>
    PdfMissing,
    /// <summary>Сеть, таймаут, отказ потолка, 429 — ответа нет, попытка не засчитана.</summary>
    Failed,
}

/// <summary>Итог пробы соревнования: ответ (null — ответа нет) и новое значение <c>LogligSplitsProbeTries</c>.</summary>
public sealed record LogligSplitProbeDecision(bool? Answer, int Tries, string Text);

/// <summary>
/// Правила пробы «есть ли на loglig промежуточные» (этап 2а, docs/plans/loglig-2a-probe-spec.md §5): кого пробовать, какую
/// дисциплину спросить, как из ответов собрать вердикт. Чистые функции, сеть и база — в <c>LogligSplitProbeService</c>.
/// Проба не затягивает сами промежуточные (этап 3) и от ранней остановки доклейки отличается: там «нет» после трёх
/// пустых дисциплин, здесь — после одной (уровень 2) или двух (уровень 3).
/// </summary>
public static class LogligSplitProbeRules
{
    /// <summary>Проба ищет соревнования, затянутые не раньше стольких дней назад (по последнему импорту).</summary>
    public const int LookbackDays = 14;

    /// <summary>После стольких проб «PDF у дисциплины нет» ответ становится «нет».</summary>
    public const int MaxTries = 2;

    /// <summary>Действие в аудите: одна строка на прогон соревнования.</summary>
    public const string AuditAction = "competition.loglig-splits-probe";

    /// <summary>Сколько дисциплин спросить: уровень 1 — пробы нет, 2 — одна, 3 — до двух.</summary>
    public static int DisciplinesFor(int level) => level switch { 2 => 1, 3 => 2, _ => 0 };

    /// <summary>Соревнование ждёт пробы: все условия §5 разом.</summary>
    public static bool IsCandidate(LogligSplitProbeFacts f, DateTime nowUtc) =>
        f.HasIndividualResults
        && !f.Answered
        && f.LastImportAt is { } at && at >= nowUtc.AddDays(-LookbackDays)
        && f.Complete
        && f.HasLogligId
        && f.Tries < MaxTries;

    /// <summary>
    /// Соревнование затянуто целиком: даты окончания по «Входящим» нет (однодневное) или день с этой датой уже в базе.
    /// У многодневки проба ждёт последнего дня.
    /// </summary>
    public static bool LastDayLoaded(DateOnly? dateEnd, IEnumerable<DateOnly> loadedDays) =>
        dateEnd is not { } end || loadedDays.Contains(end);

    /// <summary>
    /// Дисциплины, годные для пробы, в порядке «самая длинная первой»: личная (не эстафета), дистанция числом и больше 50 м,
    /// участники есть (если сетка число дала хоть у одной строки). При равенстве — порядок программы.
    /// </summary>
    public static IReadOnlyList<LogligDisciplineGridRowDto> Eligible(IReadOnlyList<LogligDisciplineGridRowDto> grid)
    {
        var withNumbers = grid.Any(r => r.Participants > 0);
        return grid
            .Select((r, i) => (Row: r, Index: i, Dist: int.TryParse(r.Distance, NumberStyles.None, CultureInfo.InvariantCulture, out var d) ? d : 0))
            .Where(x => !x.Row.IsRelay && x.Dist > 50 && (!withNumbers || x.Row.Participants > 0))
            .OrderByDescending(x => x.Dist).ThenBy(x => x.Index)
            .Select(x => x.Row)
            .ToList();
    }

    /// <summary>
    /// Какие дисциплины спросить в эту пробу. <paramref name="tries"/> = 1 — начинаем со следующей по порядку (другая, не та
    /// же, у которой PDF не нашёлся); подходящих меньше — с начала. Пусто — личных дисциплин длиннее 50 м нет.
    /// </summary>
    public static IReadOnlyList<LogligDisciplineGridRowDto> Plan(IReadOnlyList<LogligDisciplineGridRowDto> grid, int tries, int level)
    {
        var list = Eligible(grid);
        if (list.Count == 0) return list;
        var start = tries > 0 && tries < list.Count ? tries : 0;
        return list.Skip(start).Concat(list.Take(start)).Take(DisciplinesFor(level)).ToList();
    }

    /// <summary>Одна дисциплина, которую спросит проба (первая из <see cref="Plan"/>); null — подходящих нет.</summary>
    public static LogligDisciplineGridRowDto? Pick(IReadOnlyList<LogligDisciplineGridRowDto> grid, int tries, int level = 2) =>
        Plan(grid, tries, level).FirstOrDefault();

    /// <summary>
    /// Ответ, который даёт исход доклейки (ручной или после импорта): доклеено / частично с записями — «есть»; «на loglig
    /// промежуточных нет» (источник прочитан целиком) — «нет»; остальные исходы поле не трогают (null).
    /// </summary>
    public static bool? AnswerFromAttach(SplitAutoKind kind) => kind switch
    {
        SplitAutoKind.Attached or SplitAutoKind.Partial => true,
        SplitAutoKind.NothingOnLoglig => false,
        _ => null,
    };

    /// <summary>Исход одной дисциплины по числу пловцов с отрезками в её PDF.</summary>
    public static LogligSplitProbeStep Verdict(int swimsWithLaps) =>
        swimsWithLaps > 0 ? LogligSplitProbeStep.Yes : LogligSplitProbeStep.Empty;

    /// <summary>
    /// Итог пробы по исходам спрошенных дисциплин. Хоть одна с отрезками — «есть». Сбой любой — ответа нет, попытка не
    /// засчитана. «PDF нет» — <c>Tries + 1</c>, на <see cref="MaxTries"/> — «нет». Все спрошенные пусты — «нет».
    /// <paramref name="steps"/> — исходы по порядку; запрос после «Yes» не делается, поэтому список короче плана.
    /// </summary>
    public static LogligSplitProbeDecision Decide(IReadOnlyList<LogligSplitProbeStep> steps, int planned, int tries)
    {
        if (steps.Contains(LogligSplitProbeStep.Yes)) return new(true, tries, Text.Yes);
        if (steps.Contains(LogligSplitProbeStep.Failed) || steps.Count < planned)
            return new(null, tries, Text.NotReached);
        if (steps.Contains(LogligSplitProbeStep.PdfMissing))
        {
            var next = tries + 1;
            return next >= MaxTries ? new(false, next, Text.No) : new(null, next, Text.PdfMissing);
        }
        return new(false, tries, Text.No);
    }

    /// <summary>Нужно запросов на пробу соревнования: чемпионату — 0 (ответ «есть» без сети), иначе число дисциплин уровня.</summary>
    public static int RequestsFor(int level, bool championship) => championship ? 0 : DisciplinesFor(level);

    /// <summary>Хватит ли остатка запросов вида «проба», чтобы начинать соревнование (не начинаем, если на все его дисциплины не хватает).</summary>
    public static bool CanStart(int remaining, int level, bool championship) =>
        remaining >= RequestsFor(level, championship);

    /// <summary>Тексты итога пробы (строка отчёта, аудит, журнал).</summary>
    public static class Text
    {
        public const string Yes = "есть";
        public const string No = "нет";
        public const string PdfMissing = "PDF у дисциплины нет, повтор завтра";
        public const string NotReached = "ответа нет, повтор в следующий заход";
        public const string Championship = "чемпионат — без запроса";
        public const string NoDisciplines = "личных дисциплин длиннее 50 м нет";
        public const string Level1 = "проб нет: уровень 1";
        public const string NobodyWaits = "ждать некого";

        public static string Line(int orgCompId, string verdict) => $"проба промежуточных: compID {orgCompId} — {verdict}";
    }

    /// <summary>Хвост строки итога results-auto: «; проба промежуточных: есть 1, нет 2, не дошли 1» (пусто — пробы не было).</summary>
    public static string Tail(int yes, int no, int unanswered, int notReached) =>
        yes + no + unanswered + notReached == 0
            ? ""
            : $"; проба промежуточных: есть {yes}, нет {no}"
              + (unanswered > 0 ? $", без ответа {unanswered}" : "")
              + (notReached > 0 ? $", не дошли {notReached}" : "");

    /// <summary>Хвост итога results-auto, когда проход пробы упал целиком (слот не роняет).</summary>
    public const string FailedTail = "; проба промежуточных: не удалась";

    /// <summary>
    /// В итоге есть сбой пробы — тревога для /Admin/Jobs (<see cref="JobRunWarnings"/>): проход упал или кто-то остался
    /// «без ответа» (сеть, 429). «Не дошли» — не сбой: до них не дошла очередь, повтор в следующий заход.
    /// </summary>
    public static bool IsWarningTail(string? summary) =>
        summary is not null
        && (summary.Contains(FailedTail, StringComparison.Ordinal) || UnansweredRx.IsMatch(summary));

    private static readonly System.Text.RegularExpressions.Regex UnansweredRx =
        new(@"проба промежуточных: есть \d+, нет \d+, без ответа [1-9]", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
}
