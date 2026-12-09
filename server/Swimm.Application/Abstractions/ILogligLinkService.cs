namespace Swimm.Application.Abstractions;

/// <summary>Кандидат на привязку loglig ID с результатом сверки (для выбора админом).</summary>
public sealed record LogligCandidateInfo(
    int LogligId, string FullName, int? BirthYear, string? ClubName,
    LogligMatchDecision Decision, bool BirthYearMatch, bool ClubNameMatch, int MatchedResultCount);

/// <summary>Результат операции привязки/поиска loglig ID.</summary>
public sealed record LogligLinkResult(
    bool Linked,                 // true — привязка сохранена
    string? Error,               // человекочитаемая ошибка (уже привязан, карточка недоступна…)
    bool SearchConfigured,       // false — поисковый провайдер без ключа
    IReadOnlyList<LogligCandidateInfo> Candidates); // кандидаты для выбора админом

/// <summary>Строка админ-таблицы пловцов для страницы привязки Loglig ID.</summary>
public sealed record LogligSwimmerRow(
    int SwimmerId, string LastName, string FirstName, int BirthYear, string? ClubName,
    int? LogligId, string? Status, string? Source, DateTime? VerifiedAt);

/// <summary>
/// Оркестрация привязки профиля loglig.com к пловцу (docs/loglig-id-plan.md, шаг 5):
/// автопоиск + сверка либо ручная привязка админом.
/// </summary>
public interface ILogligLinkService
{
    /// <summary>Пловцы для админ-таблицы: фильтр по подстроке имени (иврит/англ) и статусу ("linked"/"unlinked"/null=все), максимум take.</summary>
    Task<IReadOnlyList<LogligSwimmerRow>> ListAsync(string? query, string? status, int take, CancellationToken ct);

    /// <summary>Пайплайн поиска: кандидаты по имени → карточки → сверка. Ровно один AutoVerify → привязка (auto), иначе кандидаты в ответ.</summary>
    Task<LogligLinkResult> FindAndLinkAsync(int swimmerId, CancellationToken ct);

    /// <summary>Ручная привязка админом (source=admin). Карточка обязана существовать; сверка возвращается как информация.</summary>
    Task<LogligLinkResult> SetManualAsync(int swimmerId, int logligId, CancellationToken ct);

    /// <summary>Снять привязку (обнуляет все Loglig-поля).</summary>
    Task<bool> UnlinkAsync(int swimmerId, CancellationToken ct);

    /// <summary>
    /// Батч (шаг 7): прогоняет до take непривязанных пловцов через FindAndLinkAsync.
    /// Берутся пловцы с ивритским именем (по ним ищет loglig) и хотя бы одним личным
    /// результатом (без результатов сверке не с чем работать), сначала — с наибольшим
    /// числом результатов. Пловцы, у которых поиск дал кандидатов без однозначного
    /// AutoVerify, остаются непривязанными — их смотрит админ кнопкой.
    /// </summary>
    Task<LogligBatchReport> RunBatchAsync(int take, CancellationToken ct);

    /// <summary>
    /// Р132: привязать карточки по игроку loglig у их строк протокола (<c>Results.LogligPlayerId</c>) —
    /// без сети, по базе и <c>Sys_LogligPlayers</c>. Решает <see cref="Mapping.LogligRowPlayerLinkRule"/>;
    /// id, занятый другой карточкой (не Rejected), не перехватывается. Источник — <c>row-player</c>,
    /// на каждую привязку строка аудита.
    /// </summary>
    /// <param name="swimmerIds">Кого смотреть; null — всех без loglig-id, у чьих строк есть игрок (догон CLI).</param>
    /// <param name="apply">false — только посчитать (сухой прогон CLI), ничего не пишет.</param>
    Task<LogligRowPlayerLinkReport> LinkFromRowPlayersAsync(
        IReadOnlyCollection<int>? swimmerIds, bool apply, CancellationToken ct);
}

/// <summary>Итог автопривязки по игроку у строк (Р132).</summary>
/// <param name="Candidates">Карточек без loglig-id, у чьих строк есть игрок.</param>
/// <param name="Linked">Привязано (в сухом прогоне — привязалось бы).</param>
/// <param name="Taken">Id игрока уже у другой карточки — дубль пловца, решает человек.</param>
/// <param name="Notes">Кого смотреть руками: «#id имя → игрок: причина».</param>
public sealed record LogligRowPlayerLinkReport(
    int Candidates, int Linked, int TwoPlayers, int Mismatch, int PlayerUnknown, int Taken,
    IReadOnlyList<int> LinkedSwimmerIds, IReadOnlyList<string> Notes)
{
    public string Message =>
        $"карточек без loglig-id с игроком у строк {Candidates}: привязано {Linked}" +
        (TwoPlayers > 0 ? $", два игрока у строк {TwoPlayers}" : "") +
        (Mismatch > 0 ? $", имя или год не сошлись {Mismatch}" : "") +
        (PlayerUnknown > 0 ? $", имени игрока нет {PlayerUnknown}" : "") +
        (Taken > 0 ? $", id уже у другой карточки {Taken}" : "");
}

/// <summary>Итог батч-прогона (шаг 7) для лога/мониторинга.</summary>
/// <param name="Skipped">loglig.com:2053 закрыт выключателем — прогон не начинался (поиск Serper не тратился).</param>
public sealed record LogligBatchReport(int Processed, int Linked, int WithCandidates, int NothingFound, string? Skipped = null);
