using System.Globalization;
using Swimm.Application.Constants;

namespace Swimm.Application.Mapping;

/// <summary>
/// Суточный лимит чтения на конкретные адреса (З3г, <c>docs/plans/api-scrape-protection-plan.md</c>; Влад 08.12.2026:
/// «свой лимит на конкретный IP — 100 в день»). Список «адрес или подсеть = лимит» — параметр /Admin/Settings
/// <see cref="SettingKey"/>, счёт за израильские сутки — в базе (<c>Sys_ReadApiIpQuotaCounts</c>): выкат и
/// перезапуск сайта его не обнуляют.
/// <para>Подсеть считается одним кошельком: <c>203.0.113.0/24=100</c> — сто запросов на всю подсеть, а не на
/// каждый адрес (вор с пачкой адресов иначе умножил бы лимит). Счёт по адресу, вошёл клиент или нет:
/// правило ставит человек про конкретный адрес. Лимит <c>0</c> — с этого адреса не читать вовсе.</para>
/// </summary>
public static class ReadApiIpQuotaRules
{
    /// <summary>Параметр /Admin/Settings со списком: <c>141.226.13.176=100; 203.0.113.0/24=0</c>.</summary>
    public const string SettingKey = "ReadApiIpDailyLimits";

    /// <summary>Потолок лимита в правиле (больше — уже не «свой лимит», а общий З1 в 15 000).</summary>
    public const int MaxLimit = 1_000_000;

    /// <summary>Как часто счёт уходит в базу (секунды): между сбросами отказ считается по памяти.</summary>
    public static readonly TimeSpan FlushInterval = TimeSpan.FromSeconds(15);

    /// <summary>Сколько суток хранить счёт (для истории на /Admin/ApiProtection).</summary>
    public const int KeepDays = 30;

    /// <summary>Одно правило: подсеть и её лимит в сутки. <see cref="Key"/> — каноничная запись сети, ключ счёта.</summary>
    public sealed record Rule(IpRange Range, int Limit)
    {
        public string Key => Range.ToString();
    }

    /// <summary>Разобранный список; <see cref="Invalid"/> — элементы, что не разобрались.</summary>
    public sealed record RuleSet(IReadOnlyList<Rule> Rules, IReadOnlyList<string> Invalid)
    {
        public static RuleSet Empty { get; } = new([], []);

        /// <summary>
        /// Правило для адреса: самое узкое из подходящих (адрес точнее своей подсети), при равной ширине —
        /// первое в списке. <c>null</c> — адрес ни под одно правило не попал.
        /// </summary>
        public Rule? Match(System.Net.IPAddress? ip)
        {
            if (ip is null || Rules.Count == 0) return null;
            Rule? best = null;
            foreach (var r in Rules)
                if (r.Range.Contains(ip) && (best is null || r.Range.Bits > best.Range.Bits))
                    best = r;
            return best;
        }
    }

    /// <summary>
    /// Разбор значения параметра. Элементы — через <c>;</c>, запятую, пробел или перевод строки; элемент —
    /// <c>адрес=лимит</c> или <c>подсеть/длина=лимит</c> (пробелы вокруг <c>=</c> допустимы). Повтор той же сети
    /// — побеждает последний (правят дописыванием в конец).
    /// </summary>
    public static RuleSet Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return RuleSet.Empty;
        // «1.2.3.4 = 100» → «1.2.3.4=100»: пробел внутри элемента не должен рвать его на части.
        var normalized = System.Text.RegularExpressions.Regex.Replace(text, @"\s*=\s*", "=");
        var byKey = new Dictionary<string, Rule>(StringComparer.Ordinal);
        var order = new List<string>();
        var invalid = new List<string>();
        foreach (var raw in normalized.Split([';', ',', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = raw.IndexOf('=');
            if (eq <= 0
                || !IpRange.TryParse(raw[..eq], out var range)
                || !int.TryParse(raw.AsSpan(eq + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var limit)
                || limit > MaxLimit)
            {
                invalid.Add(raw);
                continue;
            }
            var rule = new Rule(range, limit);
            if (!byKey.ContainsKey(rule.Key)) order.Add(rule.Key);
            byKey[rule.Key] = rule;
        }
        return order.Count == 0 && invalid.Count == 0
            ? RuleSet.Empty
            : new RuleSet(order.Select(k => byKey[k]).ToList(), invalid);
    }

    /// <summary>Годится ли значение для сохранения в /Admin/Settings: пусто или всё разобралось.</summary>
    public static bool IsValidSetting(string? text) => Parse(text).Invalid.Count == 0;

    /// <summary>Израильские сутки момента — граница счёта (полночь по Израилю, как у остальных суток сайта).</summary>
    public static DateOnly Day(DateTimeOffset utcNow) => DateOnly.FromDateTime(IsraelTime.ToLocal(utcNow.UtcDateTime));

    /// <summary>Сколько ждать до израильской полуночи — <c>Retry-After</c> отказа.</summary>
    public static TimeSpan UntilNextDay(DateTimeOffset utcNow)
    {
        var local = IsraelTime.ToLocal(utcNow.UtcDateTime);
        var nextUtc = IsraelTime.ToUtc(local.Date.AddDays(1)) ?? utcNow.UtcDateTime.AddHours(1);
        var wait = new DateTimeOffset(DateTime.SpecifyKind(nextUtc, DateTimeKind.Utc)) - utcNow;
        return wait > TimeSpan.Zero ? wait : TimeSpan.FromMinutes(1);
    }

    /// <summary>Пропустить ли запрос: счёт ДО него меньше лимита.</summary>
    public static bool Allows(int usedBefore, int limit) => usedBefore < limit;
}
