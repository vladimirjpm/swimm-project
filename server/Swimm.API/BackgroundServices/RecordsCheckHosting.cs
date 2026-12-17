namespace Swimm.API.BackgroundServices;

/// <summary>
/// Какие части <see cref="RecordsCheckBackgroundService"/> идут в этом процессе (17.12.2026).
/// </summary>
/// <param name="RunsSchedule">
/// Расписание records-check (проверка источников + проба ожидающих) — точка запуска здесь
/// (<c>HostingMode.RecordsCheckScheduleEnabled</c>): прод под <c>RecordsCheckOnProd:Enabled</c> или ProdAdmin.
/// </param>
/// <param name="RunsCountryRuns">
/// Здесь живёт очередь прогона стран и включены расписания (ProdAdmin) — можно ставить
/// прогон всех стран по отметке пробы.
/// </param>
public sealed record RecordsCheckHosting(bool RunsSchedule, bool RunsCountryRuns)
{
    /// <summary>Служба нужна, если в процессе идёт хотя бы одна часть.</summary>
    public bool Any => RunsSchedule || RunsCountryRuns;
}
