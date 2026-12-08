using System.Globalization;

namespace Swimm.Application.Mapping;

/// <summary>
/// Сколько времени нужно шагу чек-листа /Admin/Competitions — подпись «⏱ …» возле названия шага
/// (просьба Влада 06.12.2026). Время шагов, которые ходят на loglig, — это число запросов,
/// умноженное на общую паузу <see cref="OutboundPaceRules.GapKey"/>: поменял паузу в
/// /Admin/Settings — подписи пересчитались сами. Почему столько — справка «ⓘ» шага
/// (<see cref="NoteKey"/>, docs/admin-notes/checklist.step-N.md).
///
/// Числа запросов — замер 05–06.12.2026 по телеметрии (docs/plans/prod-auto-pull-plan.md, «Темп
/// запросов к loglig»): лига loglig 15889 на 35 дисциплин и ночные обходы стартовых протоколов.
/// Это типичный старт, а не точный счёт этого соревнования: числа дисциплин до затягивания нет.
/// </summary>
public static class ChecklistStepTimeRules
{
    /// <summary>Стартовый протокол: сетка + страница на дисциплину. Ночные обходы: 80 запросов на 5 стартов, 111 на 7.</summary>
    public const int StartListRequestsLow = 12, StartListRequestsHigh = 36;

    /// <summary>Превью: PDF протокола ×2, страница соревнования ×2, зачёт, регламент.</summary>
    public const int PreviewRequests = 6;

    /// <summary>
    /// После импорта: список дисциплин и страница клубного зачёта + промежуточные. Страницы заплывов
    /// (36 у старта на 35 дисциплин) и карточки игроков импорт из админки с 08.12.2026 не читает —
    /// игроков по строкам и пол прод добирает ночью (<see cref="JobNames.LogligRowsNight"/>).
    /// Шкала зачёта (страницы заплывов) — только когда зачёт опубликован, сюда не входит.
    /// </summary>
    public const int AfterImportBaseRequests = 2;

    /// <summary>Промежуточные: 3 запроса, если их нет (ранняя остановка), до 28 — если есть.</summary>
    public const int SplitRequestsNone = 3, SplitRequestsFull = 28;

    /// <summary>Чемпионат: ~115 дисциплин — выгрузка промежуточных на каждую (страниц заплывов больше нет).</summary>
    public const int ChampionshipAfterImportRequests = 117;

    /// <summary>Ключ справки «ⓘ» шага: <c>checklist.step-5</c>.</summary>
    public static string NoteKey(int stepNo) => $"checklist.step-{stepNo.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>Подпись времени шага 1–9; <paramref name="gapMs"/> — пауза между запросами к loglig.</summary>
    public static string For(int stepNo, int gapMs) => stepNo switch
    {
        1 => "само, без тебя",
        2 => Range(StartListRequestsLow, StartListRequestsHigh, gapMs),
        3 => "руками, минута",
        4 => "ждать старта",
        5 => "≈ " + Span(PreviewRequests, gapMs),
        6 => "руками · превью живёт 60 мин",
        7 => "идёт в фоне",
        8 => "секунды, само",
        9 => Range(AfterImportBaseRequests + SplitRequestsNone, AfterImportBaseRequests + SplitRequestsFull, gapMs)
             + " · чемпионат ≈ " + Span(ChampionshipAfterImportRequests, gapMs),
        _ => "",
    };

    private static string Range(int low, int high, int gapMs)
    {
        var (a, b) = (Span(low, gapMs), Span(high, gapMs));
        if (a == b) return "≈ " + a;
        // «1–4 мин» вместо «1 мин–4 мин», когда единица одна.
        var (au, bu) = (a[(a.LastIndexOf(' ') + 1)..], b[(b.LastIndexOf(' ') + 1)..]);
        return au == bu ? $"≈ {a[..a.LastIndexOf(' ')]}–{b}" : $"≈ {a} – {b}";
    }

    /// <summary>«40 с» до полутора минут, дальше — целые минуты; без паузы запрос занимает ~0,5 с.</summary>
    internal static string Span(int requests, int gapMs)
    {
        var seconds = requests * Math.Max(gapMs, 500) / 1000.0;
        return seconds < 90
            ? $"{Math.Max(5, (int)Math.Round(seconds / 5) * 5)} с"
            : $"{(int)Math.Round(seconds / 60)} мин";
    }
}
