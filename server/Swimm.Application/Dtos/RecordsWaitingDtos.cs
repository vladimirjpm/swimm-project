namespace Swimm.Application.Dtos;

/// <summary>
/// Строка пробы ожидающих: источник уже отдаёт у этого национального рекорда время быстрее
/// нашего. Время источника хранится, чтобы итог пробы не врал после Apply: применили —
/// наше время сравнялось с этим, и строка «обновлённой» больше не считается.
/// </summary>
public sealed record RecordsWaitingUpdatedRow(int RecordId, string SourceTime);

/// <summary>
/// Итог пробы ожидающих стран (хвост <c>records-check</c>, решение Влада 11.12.2026): сходили
/// в источник только за странами, чей национальный рекорд медленнее мирового своего же пловца,
/// и посмотрели, обновил ли он эти строки. Ничего не применяет и в журнал свежести не пишет
/// (правило 11-бис) — лежит JSON-ом в <c>Sys_JobRunLog.Details</c> прогона records-check.
/// </summary>
/// <param name="CheckedAt">Когда проба закончилась (UTC).</param>
/// <param name="Waiting">Сколько строк ждало на момент пробы.</param>
/// <param name="Countries">У скольких стран.</param>
/// <param name="Updated">Строки, которые источник уже обновил.</param>
/// <param name="FailedCountries">Страны, которые не скачались (остальные проверены).</param>
/// <param name="Error">Проба не состоялась целиком — текст сбоя; иначе null.</param>
/// <param name="FreshAt">
/// Когда среди обновлённых строк в последний раз появилась новая (время той пробы, UTC); null —
/// обновлённых нет. Переносится из пробы в пробу, пока находка та же: по нему ProdAdmin решает,
/// нужен ли прогон всех стран (<see cref="Swimm.Application.Mapping.RecordsWaitingAutoRun"/>).
/// </param>
public sealed record RecordsWaitingProbeResult(
    DateTime CheckedAt,
    int Waiting,
    int Countries,
    IReadOnlyList<RecordsWaitingUpdatedRow> Updated,
    IReadOnlyList<string> FailedCountries,
    string? Error = null,
    DateTime? FreshAt = null);

/// <summary>
/// Что вернула проба: итог или причина пропуска. Оба null — проба не нужна (ожидающих нет или
/// она выключена настройкой).
/// </summary>
public sealed record RecordsWaitingProbeOutcome(RecordsWaitingProbeResult? Result, string? Skipped = null)
{
    public static readonly RecordsWaitingProbeOutcome NotNeeded = new(Result: null, Skipped: null);
}

/// <summary>
/// Строка состояния «ждём национальные рекорды» для дашборда (правило —
/// <see cref="Swimm.Application.Mapping.RecordsWaitingStatus"/>).
/// </summary>
/// <param name="State">Код из <see cref="Swimm.Application.Mapping.RecordsWaitingStates"/>.</param>
/// <param name="Text">Готовый текст строки; null — показывать нечего (ожидающих нет).</param>
/// <param name="Waiting">Сколько строк ждёт сейчас.</param>
/// <param name="Countries">У скольких стран.</param>
/// <param name="Updated">Сколько из них источник уже обновил (по последней пробе).</param>
/// <param name="CheckedAt">Когда была последняя проба; null — не шла.</param>
/// <param name="Link">Куда вести по клику (у <c>ready</c>); иначе null.</param>
public sealed record RecordsWaitingStatusDto(
    string State, string? Text, int Waiting, int Countries, int Updated, DateTime? CheckedAt, string? Link);
