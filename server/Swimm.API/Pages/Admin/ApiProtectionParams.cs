using System.Globalization;
using Swimm.Application.Abstractions;
using Swimm.Application.Mapping;

namespace Swimm.API.Pages.Admin;

/// <summary>Строка блока «Параметры защиты» на /Admin/ApiProtection.</summary>
/// <param name="Key">Ключ так, как его вводят: в /Admin/Settings — имя параметра, в App Service — <c>ReadApi__…</c>.</param>
/// <param name="InSettings">true — меняется в /Admin/Settings (действует сразу), false — настройка App Service в Azure.</param>
/// <param name="Default">Умолчание кода.</param>
/// <param name="Current">Значение сейчас — только у параметров /Admin/Settings (App Service страница не видит).</param>
/// <param name="What">Что делает, коротко.</param>
public sealed record ApiProtectionParam(string Key, bool InSettings, string Default, string? Current, string What);

/// <summary>
/// Перечень параметров защиты читающего API (З1–З3в) для страницы — один список вместо россыпи по докам.
/// Умолчания — константы <see cref="ReadApiRules"/>; текущие значения App Service процессу админки не видны
/// (ProdAdmin и прод конфигурируются порознь), поэтому у них только умолчание.
/// </summary>
public static class ApiProtectionParams
{
    private static string N(int v) => v.ToString("N0", CultureInfo.InvariantCulture).Replace(",", " ");

    public static IReadOnlyList<ApiProtectionParam> Build(ISettingsService settings)
    {
        // Пустая строка — «не задано» (список адресов по умолчанию пуст), показываем «—».
        string? Cur(string key) => settings.Get(key)?.Value is { Length: > 0 } v ? v : null;

        return
        [
            new(ReadApiIpQuotaRules.SettingKey, true, "пусто", Cur(ReadApiIpQuotaRules.SettingKey),
                "Свой лимит в сутки на адрес или подсеть: «141.226.13.176=100; 203.0.113.0/24=0». Подсеть — общий лимит, 0 — не пускать. Счёт — блок «Лимиты по адресам» ниже"),
            // /Admin/Settings — действует без перезапуска (прод перечитывает мостом кэша, страховка 5 минут).
            new(ReadApiRules.DiversityStage2Key, true, "true", Cur(ReadApiRules.DiversityStage2Key),
                "Ступень 2 по разнообразию: обошёл за час много разных пловцов или соревнований — сразу задержка и ответы без наших выводов. false — только ступени по числу запросов"),
            new(ReadApiRules.DiversitySwimmersKey, true, N(ReadApiRules.SuspectSwimmersPerHour), Cur(ReadApiRules.DiversitySwimmersKey),
                "Порог: разных пловцов за час с одного клиента (вошедшему вдвое больше)"),
            new(ReadApiRules.DiversityCompetitionsKey, true, N(ReadApiRules.SuspectCompetitionsPerHour), Cur(ReadApiRules.DiversityCompetitionsKey),
                "Порог: разных соревнований за час с одного клиента (вошедшему вдвое больше)"),
            // З3д (18.12.2026): свой потолок ботов и темп страниц.
            new(ReadApiRules.BotLimitsKey, true, "true", Cur(ReadApiRules.BotLimitsKey),
                "Свой потолок для назвавшихся роботом (curl, ClaudeBot, GPTBot…; проверенных Googlebot и Bingbot не касается). false — боты идут по общим порогам"),
            new(ReadApiRules.BotStage1Key, true, N(ReadApiRules.BotStage1PerHour), Cur(ReadApiRules.BotStage1Key),
                "Бот, ступень 1 (задержка 1–3 с) — больше стольких запросов в час"),
            new(ReadApiRules.BotStage2Key, true, N(ReadApiRules.BotStage2PerHour), Cur(ReadApiRules.BotStage2Key),
                "Бот, ступень 2 (задержка + без наших выводов) — больше стольких запросов в час"),
            new(ReadApiRules.BotStage3Key, true, N(ReadApiRules.BotStage3PerHour), Cur(ReadApiRules.BotStage3Key),
                "Бот, ступень 3 (429) — больше стольких запросов в час"),
            new(ReadApiRules.BotDiversityKey, true, N(ReadApiRules.BotDiversityPerHour), Cur(ReadApiRules.BotDiversityKey),
                "Бот: столько разных пловцов ИЛИ соревнований за час — сразу ступень 2"),
            new(ReadApiRules.BotConcurrentPerClientKey, true, N(ReadApiRules.BotConcurrentPerClient), Cur(ReadApiRules.BotConcurrentPerClientKey),
                "Одновременных запросов одного бота; лишние ждут места, затем 429"),
            new(ReadApiRules.BotConcurrentTotalKey, true, N(ReadApiRules.BotConcurrentTotal), Cur(ReadApiRules.BotConcurrentTotalKey),
                "Одновременных запросов всех ботов вместе"),
            new(ReadApiRules.BotConcurrentWaitKey, true, N(ReadApiRules.BotConcurrentWaitSeconds), Cur(ReadApiRules.BotConcurrentWaitKey),
                "Сколько секунд лишний запрос бота ждёт места до 429"),
            new(ReadApiRules.ClubOverviewConcurrentKey, true, N(ReadApiRules.ClubOverviewConcurrent), Cur(ReadApiRules.ClubOverviewConcurrentKey),
                "Сколько обзоров клубов считается одновременно (для всех посетителей); лишние ждут очереди"),
            new(ReadApiRules.PagePaceStage2Key, true, "true", Cur(ReadApiRules.PagePaceStage2Key),
                "Ступень 2 по темпу: открыл за минуту много страниц — робот, как бы ни назвался. false — темп не проверяется"),
            new(ReadApiRules.PagePacePerMinuteKey, true, N(ReadApiRules.PagePacePerMinute), Cur(ReadApiRules.PagePacePerMinuteKey),
                "Порог темпа: страниц (HTML, не запросов API) за минуту с одного клиента (вошедшему вдвое больше)"),
            new(ReadApiRules.BotKeepSeoBodyKey, true, "true", Cur(ReadApiRules.BotKeepSeoBodyKey),
                "Ступень 2 у назвавшегося роботом: страница остаётся с текстом для поиска (SEO-телом), только задержка. false — без тела"),

            // App Service — правка перезапускает сайт, счётчики часа обнуляются.
            new("ReadApi__Degrade__ForceStage2__0", false, "пусто", null,
                "Адрес, подсеть (203.0.113.0/24) или u:<id> — ступень 2 с первого запроса. Следующий — __1, __2…"),
            new("ReadApi__Degrade__ForceStage3__0", false, "пусто", null,
                "То же — сразу 429 (блок). Для явного вора"),
            new("ReadApi__Degrade__AlwaysAllow__0", false, "пусто", null,
                "Свои: бассейн, школа, клуб — ступени не трогают никогда (лимит 300 в минуту остаётся)"),
            new("ReadApi__Degrade__Stage1PerHour", false, N(ReadApiRules.Stage1PerHour), null,
                "Ступень 1 (задержка 1–3 с) — больше стольких запросов в час"),
            new("ReadApi__Degrade__Stage2PerHour", false, N(ReadApiRules.Stage2PerHour), null,
                "Ступень 2 (задержка + без наших выводов) — больше стольких запросов в час"),
            new("ReadApi__Degrade__Stage3PerHour", false, N(ReadApiRules.Stage3PerHour), null,
                "Ступень 3 (429) — больше стольких запросов в час"),
            new("ReadApi__Degrade__StripDerived", false, "true", null,
                "false — ступень 2 только задерживает, выводы не срезает"),
            new("ReadApi__Degrade__Enabled", false, "true", null,
                "false — все ступени выключены (лимит частоты и учёт остаются)"),
            new("ReadApi__Watch__SuspectCompetitionsPerHour", false, N(ReadApiRules.SuspectCompetitionsPerHour), null,
                "Порог записи «подозрительный» по соревнованиям (только запись); так же …SwimmersPerHour, …SuspectPerHour"),
            new("ReadApi__RateLimit__PerMinute", false, N(ReadApiRules.PerMinute), null,
                "Лимит частоты на адрес в минуту (вошедшему вдвое); …PerDay — в сутки (" + N(ReadApiRules.PerDay) + ")"),
        ];
    }
}
