namespace Swimm.Application.Dtos;

/// <summary>
/// Статистика обращений к loglig.com / isr.org.il за неделю — блок «Темп запросов к loglig» на
/// /Admin/Jobs. Источник — телеметрия исходящих запросов обоих процессов (Log Analytics,
/// <c>AppDependencies</c>), поэтому видно и прод, и ProdAdmin. Нужна, чтобы нащупать порог loglig:
/// сколько запросов проходило и на скольких приходил отказ.
/// </summary>
/// <param name="Connection">Состояние чтения из Azure — как у /Admin/AppInsights (не настроено, нет входа az…).</param>
/// <param name="Blocks">Отказы 429, свежие первыми.</param>
/// <param name="Days">По дням и процессам, свежие первыми.</param>
/// <param name="JobCosts">Запросов за заход каждой задачи расписания (самый лёгкий / тяжёлый) — для прогноза на 24 ч.</param>
public sealed record LogligPaceStats(
    AppInsightsConnection Connection,
    int Days7,
    IReadOnlyList<LogligPaceBlock> Blocks,
    IReadOnlyList<LogligPaceDay> Days,
    DateTime GeneratedAt,
    IReadOnlyList<LogligPaceJobCost>? JobCosts = null);

/// <summary>Один отказ: серия ответов 429 в шестичасовом окне.</summary>
/// <param name="Role">prod | prodadmin | имя роли как есть.</param>
/// <param name="BlockAt">Первый ответ 429.</param>
/// <param name="Refused">Сколько запросов получили 429 (повторы после отказа).</param>
/// <param name="LastRefusedAt">Последний ответ 429 серии.</param>
/// <param name="Before5">Успешных запросов за 5 минут до отказа — самая прямая оценка порога.</param>
/// <param name="NextOkAt">Первый успешный запрос после серии; null — после отказа процесс туда ещё не ходил.</param>
/// <param name="RetryAfter">Заголовок <c>Retry-After</c> первого 429 серии из лога («300 с», «нет»…); пусто — записи нет (серии до 09.12.2026).</param>
public sealed record LogligPaceBlock(
    string Role, DateTime BlockAt, long Refused, DateTime LastRefusedAt,
    long Before5, long Before10, long Before30, long Before60, DateTime? NextOkAt, string RetryAfter = "");

/// <summary>Сутки (UTC) одного процесса.</summary>
/// <param name="OtherFailed">Отказы кроме 429 (таймаут, 403, 5xx…) — «другие блоки».</param>
/// <param name="OtherCodes">Их коды через запятую.</param>
public sealed record LogligPaceDay(
    DateTime Day, string Role, long Requests, long PeakPerMinute, long PeakPer10Min,
    long Refused429, long OtherFailed, string OtherCodes);
