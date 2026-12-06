namespace Swimm.Application.Dtos;

/// <summary>
/// «Сколько рекордов побьёт этот файл» — считается на превью, ДО «Применить»
/// (docs/data-integrity.md §12, Б2).
///
/// Зачем: битый рекорд — самый громкий симптом кривого протокола (эталон — 00:32.59 на
/// 100 баттерфляем у Маккабиады, и 01:53.09 на 200 вольным у 13-летнего). Настоящий рекорд
/// в файле — событие редкое; десяток «рекордов» разом почти всегда значит, что протокол
/// разобрался неверно. Увидеть это до записи в БД дешевле, чем разбирать потом.
///
/// ⚠ Диагноз, а не запрет: импорт не блокируется. Рекорды случаются.
/// </summary>
public sealed class ImportRecordPreviewDto
{
    /// <summary>Сколько рекордов побьёт файл. 0 — обычная картина.</summary>
    public int Count { get; set; }

    /// <summary>
    /// В скольких ЗАПЛЫВАХ эти рекорды. Один заплыв часто бьёт два рекорда сразу (open +
    /// возрастной), и «рекордов: 2» читается как две проблемы, хотя строка протокола одна
    /// (compID 16917, 20.11.2026: 01:29.97 на 200 комплексом). 0 — не посчитано.
    /// </summary>
    public int Swims { get; set; }

    /// <summary>
    /// Строки для показа человеку (обрезано — в UI нужен не список, а сигнал).
    /// </summary>
    public List<ImportRecordPreviewRow> Rows { get; set; } = [];

    /// <summary>
    /// Проверка не выполнилась (справочник рекордов пуст, файл не разобрался).
    /// Отличается от Count = 0: «не смотрели» это не «чисто».
    /// </summary>
    public string? Error { get; set; }

    /// <summary>
    /// Пояснение при <see cref="Count"/> = 0, когда сверку пропустили НАМЕРЕННО: файл открытой
    /// воды с бассейновым справочником рекордов не сверяется. Не ошибка и не «чисто».
    /// </summary>
    public string? Note { get; set; }

    /// <summary>
    /// По какому бассейну считали («25m»/«50m»): тот, что превью предложило форме импорта.
    /// null — не считали (ошибка, открытая вода).
    /// </summary>
    public string? PoolType { get; set; }

    /// <summary>
    /// Бассейн НЕ определён (регламент и справочник длину не дали): счёт идёт по умолчанию
    /// парсера и условен — «побьёт N рекордов» может быть сверкой не с той таблицей.
    /// </summary>
    public bool PoolAssumed { get; set; }
}

/// <summary>Один побиваемый рекорд в превью импорта.</summary>
public sealed class ImportRecordPreviewRow
{
    /// <summary>
    /// Порядковый номер строки в разобранном файле — адрес заплыва ДО того, как у него
    /// появился Id в БД. По нему галочка «пометить сомнительным» в превью попадает ровно
    /// в тот заплыв, который человек видел на экране (см. DiscoveryAdminController.Import).
    /// Один заплыв может бить два рекорда (open + возрастной) — тогда две строки превью
    /// несут ОДИН RowIndex.
    /// </summary>
    public int RowIndex { get; set; }

    /// <summary>«Age 13 record» / «Open record» / «Masters 45-49».</summary>
    public string Kind { get; set; } = "";
    /// <summary>У эстафеты — первый участник (по нему ищется карточка loglig); подпись — <see cref="TeamName"/>.</summary>
    public string SwimmerName { get; set; } = "";
    public string Club { get; set; } = "";

    /// <summary>
    /// Эстафета: превью пишет команду и состав, а не одно имя — иначе «проплыл: רום קינן · 4X200»
    /// читается как личный заплыв (16862, 28.11.2026).
    /// </summary>
    public bool IsRelay { get; set; }
    public string? TeamName { get; set; }
    /// <summary>Состав через запятую, в порядке этапов.</summary>
    public string? RelayMembers { get; set; }
    public string StyleName { get; set; } = "";
    public string Distance { get; set; } = "";
    public string Gender { get; set; } = "";

    /// <summary>Время из файла.</summary>
    public string Time { get; set; } = "";

    /// <summary>Действующий рекорд, который оно перебивает, и чей он.</summary>
    public string RecordTime { get; set; } = "";
    public string RecordHolder { get; set; } = "";

    /// <summary>Год рождения из протокола — по нему пловец сопоставляется с БД (тёзки).</summary>
    public int? BirthYear { get; set; }

    /// <summary>Бассейн («25m»/«50m») — карточка loglig держит рекорды отдельно по длине.</summary>
    public string PoolType { get; set; } = "";
}
