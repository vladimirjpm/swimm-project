using Swimm.Application.Abstractions;

namespace Swimm.Application.Mapping;

/// <summary>Чем кончилась доклейка промежуточных (у дня или у всего прогона).</summary>
public enum SplitAutoKind
{
    /// <summary>Записано хоть что-то: личные строки или ноги эстафет.</summary>
    Attached,
    /// <summary>
    /// Записано, но часть источника не прочиталась (эстафеты легли, личные — 504): у дня может не
    /// хватать промежуточных, повторить кнопкой.
    /// </summary>
    Partial,
    /// <summary>У loglig промежуточных нет: в источнике ни команд, ни личных заплывов.</summary>
    NothingOnLoglig,
    /// <summary>В источнике есть, но писать нечего: уже стоят или не сопоставились.</summary>
    NothingNew,
    /// <summary>Не удалось: нет LogligId, сайт лёг, таймаут — повторять кнопкой.</summary>
    Failed,
}

/// <summary>
/// Правила автодоклейки промежуточных после импорта (решение Влада 23.11.2026): тумблер,
/// классификация исхода, подписи шага 9 чек-листа и текст аудита. Чистые функции — тесты
/// <c>SplitAutoAttachRulesTests</c>.
/// </summary>
public static class SplitAutoAttachRules
{
    /// <summary>Тумблер в /Admin/Settings, по умолчанию включён.</summary>
    public const string SettingKey = "SplitAttachOnImport";

    /// <summary>Код аудита — тот же, что у кнопки «Промежуточные»: история доклеек одна.</summary>
    public const string AuditAction = "competition.attach-splits";

    /// <summary>
    /// Актор автозапуска в аудите (кнопка пишет email админа, CLI — «cli»). По нему шаг 9 и
    /// страница аудита отличают «само после импорта» от ручного прогона.
    /// </summary>
    public const string ActorName = "auto:import";

    /// <summary>Признак автозапуска в DetailsJson аудита.</summary>
    public const string Trigger = "import";

    /// <summary>
    /// Потолок одной доклейки. У чемпионата источник — 115 запросов: при общей паузе loglig
    /// 6 с (<c>LogligRequestGapMs</c>, с 06.12.2026) это ~11,5 мин, при 10 с — ~19 мин, и в той же
    /// очереди стоят соседние шаги импорта. До 06.12.2026 было 15 минут под прежний темп (2 с) —
    /// чемпионат обрывался бы впритык; 45 минут держат паузу до ~20 с. Дольше — прерываем:
    /// следующий импорт пачки не должен ждать вечно.
    /// </summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromMinutes(45);

    /// <summary>Исход одного прогона <see cref="ISplitAttachService.AttachAsync"/>.</summary>
    public static SplitAutoKind Classify(SplitAttachResult r)
    {
        if (!r.Applied) return SplitAutoKind.Failed;
        var wrote = r.Report.LegWrites > 0 || r.Report.SwimWrites > 0;
        // Часть источника не прочиталась (504 loglig): записанное — только часть, а пустой ответ —
        // «не знаем», а не «промежуточных нет» (живой случай compID 16917, 23.11.2026).
        if (r.SourceIncomplete) return wrote ? SplitAutoKind.Partial : SplitAutoKind.Failed;
        if (wrote) return SplitAutoKind.Attached;
        return r.Report.Teams == 0 && r.Report.Swims == 0 ? SplitAutoKind.NothingOnLoglig : SplitAutoKind.NothingNew;
    }

    /// <summary>
    /// Исход дня: записанное у дня — «доклеено»; иначе исход прогона, но «доклеено» у соседнего дня
    /// для этого дня значит «нового нет». «Частично» остаётся «частично» у всех дней: какой день
    /// недополучил промежуточные, по отчёту не понять.
    /// </summary>
    public static SplitAutoKind DayKind(SplitAutoKind run, int dayWrites) => run switch
    {
        SplitAutoKind.Partial => SplitAutoKind.Partial,
        _ when dayWrites > 0 => SplitAutoKind.Attached,
        SplitAutoKind.Attached => SplitAutoKind.NothingNew,
        _ => run,
    };

    /// <summary>Исход нескольких прогонов (у compID бывает больше одного события): сбой важнее всего.</summary>
    public static SplitAutoKind Combine(IEnumerable<SplitAutoKind> kinds)
    {
        var list = kinds.ToList();
        if (list.Count == 0 || list.Contains(SplitAutoKind.Failed)) return SplitAutoKind.Failed;
        if (list.Contains(SplitAutoKind.Partial)) return SplitAutoKind.Partial;
        if (list.Contains(SplitAutoKind.Attached)) return SplitAutoKind.Attached;
        return list.Contains(SplitAutoKind.NothingNew) ? SplitAutoKind.NothingNew : SplitAutoKind.NothingOnLoglig;
    }

    /// <summary>Исход, после которого нужен повтор кнопкой: шаг 9 — «!».</summary>
    public static bool NeedsRetry(SplitAutoKind kind) => kind is SplitAutoKind.Failed or SplitAutoKind.Partial;

    /// <summary>
    /// Дню нужен повтор доклейки: последняя не удалась или прошла частично И доклейка не идёт прямо
    /// сейчас (очередь импорта). Одно правило на шаг 9 чек-листа, значок строки, фильтр «С ошибками»
    /// и блок «Что не так» /Admin/Competitions — иначе пока доклейка идёт, строка в фильтре была бы,
    /// а в карточке причины нет.
    /// </summary>
    public static bool DayNeedsRetry(SplitAttachNote? note, bool pending) =>
        !pending && note is { } n && NeedsRetry(n.Kind);

    /// <summary>Код исхода в DetailsJson аудита и в ответе статуса задачи.</summary>
    public static string Code(SplitAutoKind kind) => kind switch
    {
        SplitAutoKind.Attached => "attached",
        SplitAutoKind.Partial => "partial",
        SplitAutoKind.NothingOnLoglig => "none-on-loglig",
        SplitAutoKind.NothingNew => "nothing-new",
        _ => "failed",
    };

    public static SplitAutoKind ParseCode(string? code) => code switch
    {
        "attached" => SplitAutoKind.Attached,
        "partial" => SplitAutoKind.Partial,
        "none-on-loglig" => SplitAutoKind.NothingOnLoglig,
        "nothing-new" => SplitAutoKind.NothingNew,
        _ => SplitAutoKind.Failed,
    };

    /// <summary>Признак ручного прогона (кнопка «Промежуточные») в DetailsJson аудита.</summary>
    public const string ManualTrigger = "button";

    /// <summary>
    /// Признак боевого прогона из консоли (<c>--attach-splits</c>) в DetailsJson аудита. До 04.12.2026
    /// консоль итог не писала — и после неё у шага 9 оставалось «не удалось» автозапуска.
    /// </summary>
    public const string CliTrigger = "cli";

    /// <summary>Короткий итог: «доклеено: личных 340, ног эстафет 48» / «на loglig промежуточных нет» / …</summary>
    public static string Text(SplitAutoKind kind, int swimWrites, int legWrites) => kind switch
    {
        SplitAutoKind.Attached => "доклеено: " + Counts(swimWrites, legWrites),
        SplitAutoKind.Partial => "частично — " + (swimWrites + legWrites > 0 ? $"доклеено {Counts(swimWrites, legWrites)}, " : "")
                                 + "часть loglig не прочиталась, повторите кнопкой",
        SplitAutoKind.NothingOnLoglig => "на loglig промежуточных нет",
        SplitAutoKind.NothingNew => "нового нет: уже стоят или не сопоставились",
        _ => "не удалось — повторите кнопкой",
    };

    private static string Counts(int swimWrites, int legWrites) => string.Join(", ", new[]
    {
        swimWrites > 0 ? $"личных {swimWrites}" : null,
        legWrites > 0 ? $"ног эстафет {legWrites}" : null,
    }.Where(x => x != null));

    /// <summary>Сводка строки аудита: автозапуск после импорта, кнопка или консоль.</summary>
    public static string AuditSummary(int competitionId, SplitAutoKind kind, int swimWrites, int legWrites, string trigger = Trigger) =>
        $"Промежуточные {How(trigger)} (#{competitionId}): {Text(kind, swimWrites, legWrites)}";

    private static string How(string trigger) => trigger switch
    {
        Trigger => "сами после импорта",
        LogligSplitsNightRules.Trigger => "по ночам",
        CliTrigger => "из консоли",
        _ => "кнопкой",
    };

    /// <summary>
    /// Подпись шага 9 чек-листа: идёт сейчас (задача импорта ещё доклеивает) → итог последней
    /// доклейки дня из аудита → флаг <c>HasSplits</c> → null (подпись по умолчанию).
    /// </summary>
    /// <returns>
    /// Текст, подсказка (полный отчёт), красная ли подпись, зелёная ли («доклеено» — Влад, 24.11.2026:
    /// успех должен быть виден, поэтому «✓ Промежуточные: доклеено…» зелёным и жирнее обычной подписи).
    /// </returns>
    public static (string Text, string? Title, bool Danger, bool Success)? Caption(
        SplitAttachNote? note, bool hasSplits, bool pending, bool? logligHasSplits = null, DateTime? probedAt = null,
        (int Done, int Total)? nightQueue = null)
    {
        if (pending)
            return ("промежуточные доклеиваются сами после импорта…",
                "Доклейка идёт в фоне за импортом; итог появится здесь после перезагрузки страницы", false, false);
        if (nightQueue is { } q)
            return (LogligSplitsNightRules.Caption(q.Done, q.Total), "Промежуточные затягиваются по ночам порциями (остаток дня уровня 3)", false, false);
        if (note is not null)
        {
            var when = $"{Constants.IsraelTime.ToLocal(note.At):dd.MM HH:mm}";
            var who = note.Auto ? "само после импорта" : "вручную";
            var attached = note.Kind == SplitAutoKind.Attached;
            return ($"{(attached ? "✓ Промежуточные" : "промежуточные")}: {Text(note.Kind, note.SwimWrites, note.LegWrites)} · {who} {when}",
                note.Summary, NeedsRetry(note.Kind), attached);
        }
        if (hasSplits) return ("промежуточные есть", "Флаг «⏱ Есть промежуточные» у дня", false, false);
        // Проба / доклейка / рука отвечали, есть ли они на loglig (этап 2а).
        var probed = probedAt is { } at ? $" (проба {Constants.IsraelTime.ToLocal(at):dd.MM})" : "";
        return logligHasSplits switch
        {
            false => ($"на loglig промежуточных нет{probed}", "Поле «На loglig есть промежуточные» = нет", false, false),
            true => ("на loglig есть — не затянуты", "Поле «На loglig есть промежуточные» = есть; затянуть кнопкой «Промежуточные»", false, false),
            _ => null,
        };
    }
}
