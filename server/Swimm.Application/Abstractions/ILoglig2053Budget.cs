namespace Swimm.Application.Abstractions;

/// <summary>
/// Дневной потолок запросов процесса к <c>loglig.com:2053</c> (docs/plans/loglig-week-budget-plan.md §3, §4). Спрашивает
/// только <c>OutboundPaceHandler</c> — мимо него не ходит ни одна служба:
/// <list type="number">
/// <item><see cref="AdmitAsync"/> до ухода в сеть: пускает (место в счёте дня занято сразу) или отказывает — отказ
/// уже учтён в счётчике (<c>CapRefused</c>);</item>
/// <item>запрос не ушёл (ожидание очереди отменено, стоп после 429) — <see cref="Release"/>;</item>
/// <item>ушёл — <see cref="Sent"/>, отметка в счётчик (ответ 429 тоже считается: запрос дошёл).</item>
/// </list>
/// </summary>
public interface ILoglig2053Budget
{
    Task<Loglig2053Admission> AdmitAsync(Uri uri, CancellationToken ct);

    void Release(Loglig2053Admission admission);

    void Sent(Loglig2053Admission admission, bool refused429);

    /// <summary>
    /// Сколько запросов вида <paramref name="row"/> фон может сделать прямо сейчас: min(число вида − ушло вида,
    /// потолок − ушло − резерв), не меньше 0 (этап 2б, docs/plans/loglig-2b-night-queue-spec.md §4). Счёт не меняет;
    /// уровень, потолок и таблица — на момент вызова. Ночные шаги спрашивают заранее и просят не больше.
    /// </summary>
    Task<int> RoomAsync(string row, CancellationToken ct);
}

/// <summary>Ответ потолка на один запрос и всё, что попадёт в строку счётчика.</summary>
/// <param name="Allowed">Идёт в сеть.</param>
/// <param name="Refusal">Текст отказа (<c>Loglig2053BudgetRules.RefusalText</c>); null — пустили.</param>
/// <param name="Day">Сутки по Израилю.</param>
/// <param name="Job">Задача расписания (<c>BackgroundJobScope</c>); пусто — ручная работа.</param>
/// <param name="Kind">Вид запроса (<c>Loglig2053Kinds</c>).</param>
/// <param name="Level">Уровень (<c>LogligLevel</c>) на момент запроса.</param>
/// <param name="Cap">Потолок дня на момент запроса.</param>
public sealed record Loglig2053Admission(
    bool Allowed, string? Refusal, DateOnly Day, string Job, string Kind, int Level, int Cap);
