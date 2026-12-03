using Swimm.Application.Validation;

namespace Swimm.Application.Mapping;

/// <summary>Пловец глазами автопривязки: что в карточке и какие игроки loglig стоят у его личных строк.</summary>
/// <param name="NameTokens">Нормализованные токены имени (как у сопоставления пола с loglig).</param>
/// <param name="RowPlayerIds">Разные <c>Results.LogligPlayerId</c> его личных строк, во всех соревнованиях.</param>
public sealed record RowPlayerLinkSwimmer(
    int SwimmerId, int? LogligId, IReadOnlyCollection<string> NameTokens, int BirthYear,
    IReadOnlyCollection<int> RowPlayerIds);

/// <summary>Игрок loglig, как его напечатала страница дисциплины (<c>Sys_LogligPlayers</c>).</summary>
public sealed record RowPlayerLinkPlayer(IReadOnlyCollection<string> NameTokens, int? BirthYear);

public enum RowPlayerLinkVerdict
{
    /// <summary>Привязывать.</summary>
    Link,
    /// <summary>У карточки уже есть loglig-id (любой статус: Verified, Suggested, Rejected) — не трогаем.</summary>
    AlreadyLinked,
    /// <summary>Ни у одной строки нет игрока.</summary>
    NoPlayer,
    /// <summary>У строк больше одного игрока: дубль игрока на loglig или слитая карточка — решает человек.</summary>
    TwoPlayers,
    /// <summary>Имени игрока у нас нет (имена не сохранились) — сверять не с чем, доберёт следующий прогон.</summary>
    PlayerUnknown,
    /// <summary>Год рождения игрока не совпал или не напечатан.</summary>
    YearMismatch,
    /// <summary>Имя не сошлось.</summary>
    NameMismatch,
}

/// <summary>
/// Р132: loglig-id карточки пловца — из игрока у его строк протокола (<c>Results.LogligPlayerId</c>, Р122).
/// Чистая функция.
///
/// Игрок у строки записан по доказанной паре «заплыв + дорожка + время» со страницы дисциплины
/// loglig, но БЕЗ имени (Р122 нарочно: так ловится слитая карточка). Поэтому для привязки к
/// доказательству заплывом добавляется личность: привязываем, только если выполнено ВСЁ —
/// (а) у карточки loglig-id нет никакого (Verified/Suggested/Rejected не перебиваем — это чьё-то решение);
/// (б) у всех личных строк пловца во всех соревнованиях игрок один и тот же;
/// (в) год рождения игрока совпал, а имя сошлось тем же сопоставлением, что у пола с loglig
///     (<see cref="TokenNameMatcher"/>: тот же набор токенов либо одно имя полнее другого).
/// Занятость id другой карточкой проверяет запись (<c>LogligLinkService</c>), не правило.
/// </summary>
public static class LogligRowPlayerLinkRule
{
    /// <summary>Источник привязки в <c>Swimmers.LogligIdSource</c>.</summary>
    public const string Source = "row-player";

    /// <summary>Действие аудита — строка на каждую привязанную карточку.</summary>
    public const string AuditAction = "swimmer.loglig-from-row-player";

    /// <param name="player">Имя и год игрока по id; null — неизвестен.</param>
    public static (RowPlayerLinkVerdict Verdict, int? LogligId) Decide(
        RowPlayerLinkSwimmer swimmer, Func<int, RowPlayerLinkPlayer?> player)
    {
        if (swimmer.LogligId is not null) return (RowPlayerLinkVerdict.AlreadyLinked, null);
        if (swimmer.RowPlayerIds.Count == 0) return (RowPlayerLinkVerdict.NoPlayer, null);
        if (swimmer.RowPlayerIds.Count > 1) return (RowPlayerLinkVerdict.TwoPlayers, null);

        var id = swimmer.RowPlayerIds.First();
        if (player(id) is not { } p || p.NameTokens.Count == 0) return (RowPlayerLinkVerdict.PlayerUnknown, null);
        // Год обязателен: без него совпадение имени — слишком слабый признак (тёзки среди детей).
        if (p.BirthYear is not int year || year != swimmer.BirthYear) return (RowPlayerLinkVerdict.YearMismatch, null);
        if (swimmer.NameTokens.Count == 0) return (RowPlayerLinkVerdict.NameMismatch, null);

        var same = TokenNameMatcher.ResolveSingle<bool>([(p.NameTokens, p.BirthYear, true)], swimmer.NameTokens, swimmer.BirthYear);
        return same ? (RowPlayerLinkVerdict.Link, id) : (RowPlayerLinkVerdict.NameMismatch, null);
    }
}
