namespace Swimm.Application.Mapping;

/// <summary>Карточка пловца глазами склейки по игроку loglig (Р137).</summary>
/// <param name="NameTokens">Нормализованные токены имени — иврит и английский вместе.</param>
/// <param name="RowPlayerIds">Разные <c>Results.LogligPlayerId</c> его личных строк, во всех соревнованиях.</param>
public sealed record RowPlayerTwinCard(
    int SwimmerId, int? LogligId, string? LogligIdStatus, IReadOnlyCollection<string> NameTokens,
    int BirthYear, string? Gender, IReadOnlyCollection<int> RowPlayerIds);

/// <summary>Итог правила: склеивать (<see cref="Merge"/>) или почему нет.</summary>
public sealed record RowPlayerTwinVerdict(bool Merge, string? Reason)
{
    public static RowPlayerTwinVerdict Yes { get; } = new(true, null);
    public static RowPlayerTwinVerdict No(string reason) => new(false, reason);
}

/// <summary>
/// Р137: дубль пловца по игроку loglig. Импорт ищет пловца по имени, и опечатка в протоколе
/// («אלכנסדר» вместо «אלכסנדר») заводит новую карточку. Шаг игроков (Р122) пишет у строк игрока loglig по
/// заплыву, дорожке и времени — БЕЗ имени, поэтому опечатка ему не мешает. Если у строк свежей карточки
/// игрок тот же, что подтверждённый loglig-id старой, — это один человек: свежая (<paramref name="duplicate"/>)
/// вливается в старую (<paramref name="holder"/>). Чистая функция.
/// <para>Склеиваем, только если ВСЁ:
/// (а) у дубля loglig-id нет, а у его личных строк игрок ровно один — тот, что у держателя (строки без игрока
///     допустимы: неявки и несведённые строки игрока не получают);
/// (б) у держателя этот loglig-id в статусе Verified (Suggested — ещё не проверен, Rejected — «не он»), и у его
///     строк нет чужого игрока;
/// (в) год рождения совпал, пол не расходится (у кого не указан — не мешает);
/// (г) имена делят хотя бы одно слово (иврит или английский) — опечатка бывает в одном слове, а у ошибочно
///     привязанного держателя общих слов обычно нет. Держатель без имени вовсе — сверяем с именем игрока на
///     loglig (склейка дозаполнит имя из дубля).</para>
/// Общий заплыв у пары и две живые привязки ловит сама склейка (<c>SwimmerMergeService</c>) — пара уходит
/// в отчёт как конфликт.
/// </summary>
public static class RowPlayerTwinRule
{
    /// <summary>Действие аудита — строка на каждую склейку.</summary>
    public const string AuditAction = "swimmer.auto-merge-row-player-twin";

    /// <summary>Тумблер /Admin/Settings: склеивать дубли по игроку loglig в конце шага игроков.</summary>
    public const string SettingKey = "RowPlayerTwinAutoMerge";

    /// <param name="playerNameTokens">Токены имени игрока на loglig (<c>Sys_LogligPlayers</c>); пусто — неизвестно.</param>
    public static RowPlayerTwinVerdict Decide(
        RowPlayerTwinCard duplicate, RowPlayerTwinCard holder, IReadOnlyCollection<string> playerNameTokens)
    {
        if (duplicate.SwimmerId == holder.SwimmerId) return RowPlayerTwinVerdict.No("та же карточка");
        if (duplicate.LogligId is not null) return RowPlayerTwinVerdict.No("у дубля уже есть loglig-id");
        if (duplicate.RowPlayerIds.Count != 1)
            return RowPlayerTwinVerdict.No(duplicate.RowPlayerIds.Count == 0
                ? "у строк нет игрока loglig"
                : $"у строк дубля игроки {string.Join(", ", duplicate.RowPlayerIds.Order())} — решает человек");

        var player = duplicate.RowPlayerIds.First();
        if (holder.LogligId != player) return RowPlayerTwinVerdict.No($"у держателя другой loglig-id ({holder.LogligId})");
        if (holder.LogligIdStatus != "Verified")
            return RowPlayerTwinVerdict.No($"loglig-id держателя в статусе {holder.LogligIdStatus ?? "—"}, не Verified");
        if (holder.RowPlayerIds.Any(p => p != player))
            return RowPlayerTwinVerdict.No($"у строк держателя чужой игрок ({string.Join(", ", holder.RowPlayerIds.Where(p => p != player).Order())})");

        if (duplicate.BirthYear != holder.BirthYear)
            return RowPlayerTwinVerdict.No($"год рождения: {duplicate.BirthYear} и {holder.BirthYear}");
        if (!string.IsNullOrEmpty(duplicate.Gender) && !string.IsNullOrEmpty(holder.Gender)
            && !string.Equals(duplicate.Gender, holder.Gender, StringComparison.OrdinalIgnoreCase))
            return RowPlayerTwinVerdict.No($"пол: {duplicate.Gender} и {holder.Gender}");

        var reference = holder.NameTokens.Count > 0 ? holder.NameTokens : playerNameTokens;
        if (reference.Count == 0) return RowPlayerTwinVerdict.No("у держателя нет имени, имени игрока на loglig у нас нет");
        if (!duplicate.NameTokens.Any(reference.Contains))
            return RowPlayerTwinVerdict.No("в именах нет ни одного общего слова");
        return RowPlayerTwinVerdict.Yes;
    }
}
