using Swimm.Application.Constants;

namespace Swimm.API.Hosting.Warmup;

/// <summary>
/// Когда заново посчитать лидеров сезона (решение Влада 22.12.2026). Импорт и любая правка результатов сбрасывают
/// их запись кэша, и следующий посетитель страницы клуба ждал бы расчёт. <see cref="StartupWarmupService"/> раз в
/// <see cref="PollEvery"/> смотрит, на месте ли запись, и спрашивает этот класс.
///
/// Смотрим на саму запись, а не на событие «импорт»: сброс из ProdAdmin приходит мостом кэша, запись может истечь по
/// сроку, а сброс посреди сборки не даёт ей лечь в кэш — во всех случаях её просто нет.
/// </summary>
internal sealed class SeasonLeadersKeeper
{
    public static readonly TimeSpan PollEvery = TimeSpan.FromSeconds(15);

    /// <summary>Сколько записи должно не быть: правки идут пачкой, первый же сброс считать рано.</summary>
    public static readonly TimeSpan MissingFor = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Не чаще: расчёт поднимает ~70 тысяч заплывов, и непрерывные правки не должны занять им базу.
    /// </summary>
    public static readonly TimeSpan MinGap = TimeSpan.FromMinutes(2);

    private DateTimeOffset? _missingSince;
    private DateTimeOffset? _lastWarm;

    /// <summary>Запись, которую берут обзор клуба и season best без фильтра бассейна.</summary>
    public static bool IsLeadersKey(string key) =>
        key.StartsWith(CacheKeys.ClubSeasonLeaders, StringComparison.Ordinal) && key.Contains(":all:", StringComparison.Ordinal);

    /// <summary>true — греть сейчас (и считать, что прогрев начат).</summary>
    public bool ShouldWarm(bool present, DateTimeOffset now)
    {
        if (present)
        {
            _missingSince = null;
            return false;
        }
        _missingSince ??= now;
        if (now - _missingSince < MissingFor || now - _lastWarm < MinGap) return false;
        _lastWarm = now;
        return true;
    }
}
