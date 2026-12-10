using System.Text.Json;
using Swimm.Domain.Entities;

namespace Swimm.Application.Mapping;

/// <summary>Итог одной ночи по элементу очереди.</summary>
/// <param name="Requests">Запросов к :2053, потраченных на элемент в эту ночь.</param>
/// <param name="Progress">Продвижение: прочитано страниц / открыто карточек / снята шкала. 0 — ночь без продвижения.</param>
/// <param name="Finished">Работа элемента сделана целиком (или делать нечего).</param>
/// <param name="Stopped">Ночь оборвана отказом потолка / 429 на этом элементе — его вины нет, пустой ночью не считается.</param>
/// <param name="Note">Итог словами — в <c>LastNote</c>.</param>
/// <param name="PagesLeft">
/// <c>heat-pages</c>: что осталось прочитать (null — план не менялся). Пустой список вместе с <paramref name="Finished"/>.
/// </param>
/// <param name="PagesTotal"><c>heat-pages</c>: план составлен в эту ночь — сколько в нём страниц.</param>
public sealed record LogligNightOutcome(
    int Requests, int Progress, bool Finished, bool Stopped, string Note,
    IReadOnlyList<int>? PagesLeft = null, int? PagesTotal = null);

/// <summary>
/// Правила ночной очереди :2053 (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §5). Чистые: ни сети, ни базы —
/// новое состояние элемента по итогу ночи, возврат после переимпорта, срок хранения.
/// <code>
/// pending ─(часть)→ partial ─(всё)→ done
///    └──── 3 ночи подряд без продвижения ───→ gave-up ─(кнопка)→ pending
/// done ─(переимпорт дня позже LastRunAt)→ pending (план сброшен)
/// </code>
/// </summary>
public static class LogligNightQueueRules
{
    public const string Pending = "pending";
    public const string Partial = "partial";
    public const string Done = "done";
    public const string GaveUp = "gave-up";

    /// <summary>Виды элементов — строки таблицы «вид × уровень», работа которых идёт «по соревнованию».</summary>
    public static readonly IReadOnlyList<string> Kinds =
        [Loglig2053Rows.HeatPages, Loglig2053Rows.GenderCard, Loglig2053Rows.Scale, Loglig2053Rows.Splits];

    public static readonly IReadOnlyList<string> States = [Pending, Partial, Done, GaveUp];

    /// <summary>
    /// Три ночи подряд без продвижения → <see cref="GaveUp"/>: страницы без ссылок на игроков, карточки не открываются.
    /// Вернуть — кнопкой на /Admin/Jobs (решение Влада 10.12.2026, 2б-5).
    /// </summary>
    public const int GiveUpAfterIdleNights = 3;

    /// <summary><see cref="Done"/> и <see cref="GaveUp"/> старше стольких дней удаляет сама ночь.</summary>
    public const int KeepDays = 30;

    /// <summary>Оценка страниц элемента <c>heat-pages</c> без плана — для прогноза /Admin/Jobs.</summary>
    public const int UnplannedPagesEstimate = 15;

    /// <summary>Шкала: страниц заплывов не больше <c>2 × 12</c> (<c>LogligClient.GetCompetitionStandingAsync</c>) — «всё или ничего».</summary>
    public const int ScalePagesNeeded = 24;

    public const int NoteMax = 500;

    /// <summary>Живой элемент — ночь его возьмёт.</summary>
    public static bool IsLive(string state) => state is Pending or Partial;

    /// <summary>Работа соседа по соревнованию кончена — после неё идёт пол (пол спрашивают у карточек, которые дал шаг страниц).</summary>
    public static bool IsClosed(string state) => state is Done or GaveUp;

    /// <summary>
    /// Новое состояние элемента по итогу ночи — пишет в <paramref name="item"/> и его же возвращает.
    /// Продвижение сбрасывает счёт пустых ночей; пустая ночь без отказа потолка его копит, на
    /// <see cref="GiveUpAfterIdleNights"/>-й — <see cref="GaveUp"/>. Отказ потолка на пустом элементе в счёт не идёт.
    /// </summary>
    public static LogligNightItem After(LogligNightItem item, LogligNightOutcome outcome, DateTime nowUtc)
    {
        item.Nights++;
        item.Requests += Math.Max(0, outcome.Requests);
        item.LastRunAt = nowUtc;
        item.LastNote = Clip(outcome.Note);
        if (outcome.PagesTotal is int total) item.PagesTotal = total;
        if (outcome.PagesLeft is { } left) item.PagesJson = WritePages(left);

        if (outcome.Finished)
        {
            item.State = Done;
            item.IdleNights = 0;
            return item;
        }

        if (outcome.Progress > 0)
        {
            item.State = Partial;
            item.IdleNights = 0;
            return item;
        }

        if (outcome.Stopped) return item;   // ночь оборвал потолок — элемент ни при чём

        item.IdleNights++;
        if (item.IdleNights >= GiveUpAfterIdleNights) item.State = GaveUp;
        return item;
    }

    /// <summary>Переимпорт дня (строка <c>Sys_ImportHistory</c> позже последнего прогона) возвращает сделанный элемент.</summary>
    public static bool ReopensOnReimport(LogligNightItem item, DateTime? lastImportAt) =>
        item.State == Done && lastImportAt is DateTime at && (item.LastRunAt is not DateTime run || at > run);

    /// <summary>Вернуть в очередь: план сброшен, счёт пустых ночей с нуля.</summary>
    public static LogligNightItem Reopen(LogligNightItem item, string note)
    {
        item.State = Pending;
        item.PagesJson = null;
        item.PagesTotal = 0;
        item.IdleNights = 0;
        item.LastNote = Clip(note);
        return item;
    }

    /// <summary>Пора удалять: закрыт и последний прогон старше <see cref="KeepDays"/>.</summary>
    public static bool Expired(LogligNightItem item, DateTime nowUtc) =>
        IsClosed(item.State) && (item.LastRunAt ?? item.QueuedAt) < nowUtc.AddDays(-KeepDays);

    /// <summary>Номера дисциплин плана; null — план не составлен.</summary>
    public static IReadOnlyList<int>? ReadPages(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<List<int>>(json) ?? []; }
        catch (JsonException) { return null; }
    }

    public static string WritePages(IReadOnlyList<int> pages) => JsonSerializer.Serialize(pages);

    /// <summary>Сколько страниц осталось у элемента; без плана — null.</summary>
    public static int? PagesLeft(LogligNightItem item) => ReadPages(item.PagesJson)?.Count;

    private static string Clip(string s) => s.Length > NoteMax ? s[..NoteMax] : s;
}
