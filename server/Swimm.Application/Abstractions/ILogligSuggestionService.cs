namespace Swimm.Application.Abstractions;

/// <summary>Результат предложения привязки пользователем: принято в очередь либо причина отказа.</summary>
public sealed record LogligSuggestResult(bool Accepted, string? Error);

/// <summary>Итог ночной верификации предложений (для лога/мониторинга).</summary>
/// <param name="Checked">Проверено — по карточке на каждого, это и число запросов к loglig.</param>
/// <param name="NotReached">Этап 2б: не дошли — лимит ночи или отказ :2053; остаются Suggested.</param>
/// <param name="Stopped">Текст отказа :2053 (потолок / 429), если был.</param>
public sealed record LogligSuggestionVerifyReport(int Checked, int Verified, int Rejected, int Skipped,
    int NotReached = 0, string? Stopped = null);

/// <summary>Публичный статус привязки. ProfileUrl (ссылка на публичную карточку loglig.com
/// с актуальным сезоном) заполняется только при Verified — для Suggested/Rejected null,
/// как и аудит.</summary>
public sealed record LogligStatusResult(string? Status, string? ProfileUrl);

/// <summary>
/// Краудсорс-привязка Loglig ID (docs/loglig-id-plan.md, шаг 6): залогиненный пользователь
/// предлагает ID (пишется как Suggested без синхронной проверки), ночной джоб верифицирует
/// по имени + году рождения (спорные — полной сверкой результатов) → Verified / Rejected.
/// Привязка — только обогащение данных, прав не даёт.
/// </summary>
public interface ILogligSuggestionService
{
    /// <summary>Предложить привязку. Анти-SSRF: принимается только числовой loglig ID.</summary>
    Task<LogligSuggestResult> SuggestAsync(int swimmerId, int logligId, int userId, CancellationToken ct = default);

    /// <summary>Проверить все Suggested-привязки (вызывается ночным джобом).</summary>
    /// <param name="maxRequests">Ночь (этап 2б): не больше стольких карточек, старые предложения первыми. null — как раньше.</param>
    Task<LogligSuggestionVerifyReport> VerifySuggestedAsync(CancellationToken ct = default, int? maxRequests = null);

    /// <summary>Статус привязки для публичного показа (LogligId — только при Verified,
    /// без аудита). Null-статус и для несуществующего пловца — не палим существование.</summary>
    Task<LogligStatusResult> GetStatusAsync(int swimmerId, CancellationToken ct = default);
}
