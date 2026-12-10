using Swimm.Application.Mapping;

namespace Swimm.Application.Abstractions;

/// <summary>
/// Разобранные промежуточные ОДНОГО соревнования loglig — вход доклейки
/// (docs/plans/splits-attach-without-repull-plan.md §2).
/// </summary>
/// <param name="Message">Что удалось скачать и разобрать — строкой в отчёт.</param>
public sealed record SplitSource(
    IReadOnlyList<SplitSourceTeam> Teams, IReadOnlyList<SplitSourceSwim> Swims, string Message)
{
    /// <summary>
    /// Часть источника не прочиталась (сеть, 504 loglig): пустые списки тогда значат «не знаем», а
    /// не «промежуточных нет». Пропуск дисциплины без PDF у loglig — не сюда: там знаем, что нет.
    /// </summary>
    public bool Incomplete { get; init; }
}

/// <summary>
/// Источник промежуточных для доклейки БЕЗ переимпорта. Отдельный порт от
/// <see cref="IRelaySplitProvider"/>: тот дописывает промежуточные в РАЗОБРАННЫЙ JSON
/// протокола (путь импорта), а этот просто отдаёт разобранное — сопоставлять со строками
/// базы будет <see cref="SplitAttachMatcher"/>.
/// </summary>
public interface ISplitSourceProvider
{
    /// <param name="askAll">
    /// Спросить КАЖДУЮ дисциплину, без ранней остановки «первые личные без отрезков — промежуточных
    /// нет». Так идут чемпионаты (решение Влада 06.12.2026): там электроника есть всегда, и пустой
    /// ответ первых дисциплин — повод проверить всё, а не поверить.
    /// </param>
    Task<SplitSource> FetchAsync(int logligId, CancellationToken ct = default, bool askAll = false);

    /// <summary>
    /// Этап 3: дисциплины соревнования в порядке чтения (личные длиннее 50 м, затем эстафеты — порядок программы).
    /// 1 запрос (сетка). Сетка памяти не имеет: чтение порции за следующую ночь снова начинается с плана.
    /// </summary>
    Task<IReadOnlyList<SplitSourceDiscipline>> PlanAsync(int logligId, CancellationToken ct = default);

    /// <summary>
    /// Этап 3: прочитать не больше <paramref name="max"/> дисциплин из <paramref name="disciplines"/> (по порядку).
    /// Отказ потолка / 429 наружу не бросается: прочитанное до него возвращается, <see cref="SplitSourcePortion.Stopped"/>.
    /// </summary>
    Task<SplitSourcePortion> FetchPortionAsync(
        int logligId, IReadOnlyList<SplitSourceDiscipline> disciplines, int max, CancellationToken ct = default);
}

/// <summary>Дисциплина сетки loglig, как её читает источник (нужна, чтобы разобрать PDF и назвать стиль / пол).</summary>
public sealed record SplitSourceDiscipline(
    int DisciplineId, bool IsRelay, string StyleName, string Distance, string Category, string Gender)
{
    public static SplitSourceDiscipline From(Dtos.LogligDisciplineGridRowDto r) =>
        new(r.DisciplineId, r.IsRelay, r.StyleName, r.Distance, r.Category, r.Gender);
}

/// <summary>Порция источника: что прочитано за вызов (<see cref="ISplitSourceProvider.FetchPortionAsync"/>).</summary>
/// <param name="Read">Номера дисциплин, которые больше не нужно спрашивать: разобраны, пусты или без PDF у loglig.</param>
/// <param name="Missing">Из <paramref name="Read"/> — те, у которых у loglig нет PDF промежуточных.</param>
/// <param name="Stopped">Чтение оборвал отказ потолка / 429.</param>
public sealed record SplitSourcePortion(
    SplitSource Source, IReadOnlyList<int> Read, IReadOnlyList<int> Missing, bool Stopped)
{
    /// <summary>Чтение оборвал сбой сети или разбора (не отказ): дисциплина не прочитана, остаётся в плане.</summary>
    public string? Error { get; init; }
}

/// <summary>Итог доклейки по одному дню соревнования.</summary>
public sealed record SplitAttachDay(int CompetitionId, string Name, string Date, int LegWrites, int SwimWrites);

/// <summary>Итог доклейки: отчёт сопоставления + что реально записано по дням.</summary>
public sealed record SplitAttachResult(
    bool Applied, int LogligId, IReadOnlyList<SplitAttachDay> Days, SplitAttachReport Report, string Message)
{
    /// <summary>Источник прочитан не полностью (<see cref="SplitSource.Incomplete"/>).</summary>
    public bool SourceIncomplete { get; init; }

    public static SplitAttachResult Failed(string message) =>
        new(false, 0, [], new SplitAttachReport(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), message);
}

/// <summary>
/// Доклейка промежуточных к строкам, которые УЖЕ в базе: пишет только
/// <c>RelayMembers.SplitTime</c> и <c>Results.TimeSplit</c>, ничего не создавая и не удаляя
/// (решение Влада 20.09.2026 — основной путь вместо переимпорта, см. план §1).
/// </summary>
public interface ISplitAttachService
{
    /// <param name="competitionId">Любой день старта — прогон идёт по ВСЕМ дням его события (§6-2).</param>
    /// <param name="logligId">Задан — берём его; иначе ищем по строке discovery (§6-1).</param>
    /// <param name="apply">false — сухой прогон: отчёт тот же, в базу ничего не пишем.</param>
    /// <param name="onlyDays">
    /// Ограничить прогон этими днями события (и LogligId искать только по их compID). null — все
    /// дни события (кнопка, CLI). Нужен автозапуску после импорта: в окружных чемпионатах дни
    /// одного события — разные compID с разными турнирами loglig (e1, e7, e10, e12), и чужой
    /// LogligId дал бы дню ложное «нового нет».
    /// </param>
    Task<SplitAttachResult> AttachAsync(
        int competitionId, int? logligId, bool apply, CancellationToken ct = default,
        IReadOnlyCollection<int>? onlyDays = null);

    /// <summary>
    /// Этап 3: то же сопоставление и та же запись, что в <see cref="AttachAsync"/>, но источник уже прочитан (порция
    /// ночной доклейки). Пишет только <c>Results.TimeSplit</c> и <c>RelayMembers.SplitTime</c> в существующие строки.
    /// </summary>
    Task<SplitAttachResult> AttachSourceAsync(
        int competitionId, int logligId, SplitSource source, bool apply, CancellationToken ct = default,
        IReadOnlyCollection<int>? onlyDays = null);
}
