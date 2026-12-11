namespace Swimm.Application.Inbox;

/// <summary>
/// Статусы строки журнала папки <c>Sys_InboxFiles</c> (docs/plans/azure-inbox-plan.md §4).
/// Список должен совпадать с CHECK <c>CK_Sys_InboxFiles_Status</c> в InboxConfigurations.
/// И1 пишет только <see cref="New"/>, <see cref="SkippedDuplicate"/> и <see cref="Failed"/>.
/// </summary>
public static class InboxFileStatuses
{
    /// <summary>Новая версия, ещё не обработана.</summary>
    public const string New = "new";

    /// <summary>Обработана (И2 и дальше).</summary>
    public const string Done = "done";

    /// <summary>Тот же хэш содержимого уже есть под любым путём.</summary>
    public const string SkippedDuplicate = "skipped-duplicate";

    /// <summary>Ждёт решения человека (И5).</summary>
    public const string WaitingHuman = "waiting-human";

    /// <summary>Отказ: слишком большой, не PDF, пустой.</summary>
    public const string Failed = "failed";

    public static readonly IReadOnlyList<string> All = [New, Done, SkippedDuplicate, WaitingHuman, Failed];
}
