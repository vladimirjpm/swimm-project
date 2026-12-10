namespace Swimm.Domain.Entities;

/// <summary>
/// Счётчик запросов к <c>loglig.com:2053</c> (docs/plans/loglig-week-budget-plan.md §4): строка на сутки по Израилю,
/// процесс, задачу, вид запроса и уровень. Пишет <c>Loglig2053CountWriter</c> пачкой (upsert с прибавкой); по нему
/// процесс поднимает счёт дня после перезапуска, его же читает карточка «loglig» дашборда.
/// Sys_, приватная, БЕЗ гранта swimm_ro и НЕ в seed-tables. Хранится 90 дней.
/// </summary>
public class Loglig2053Count
{
    /// <summary>Сутки по Израилю. Ключ вместе с <see cref="Process"/>, <see cref="Job"/>, <see cref="Kind"/>, <see cref="Level"/>.</summary>
    public DateOnly Day { get; set; }

    /// <summary>prod / prodadmin / local (<c>Loglig2053Process</c>).</summary>
    public string Process { get; set; } = string.Empty;

    /// <summary>Задача расписания; пусто — ручная работа (админка, CLI).</summary>
    public string Job { get; set; } = string.Empty;

    /// <summary>Вид запроса (<c>Loglig2053Kinds</c>: sl, regulation, card…).</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Уровень <c>LogligLevel</c> на момент запроса — «уровень дня» на карточке.</summary>
    public int Level { get; set; }

    /// <summary>Ушло в сеть (ответ 429 тоже здесь).</summary>
    public int Requests { get; set; }

    /// <summary>Из них получили 429.</summary>
    public int Refused429 { get; set; }

    /// <summary>Не пущены дневным потолком (в сеть не ушли).</summary>
    public int CapRefused { get; set; }

    /// <summary>Потолок дня на момент последней записи.</summary>
    public int Cap { get; set; }

    /// <summary>Последняя запись (UTC).</summary>
    public DateTime UpdatedAt { get; set; }
}
