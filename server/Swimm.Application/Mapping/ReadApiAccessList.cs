using System.Net;
using System.Net.Sockets;

namespace Swimm.Application.Mapping;

/// <summary>
/// Ручной список ступеней (этап З3а, <c>docs/plans/api-scrape-protection-plan.md</c>): адреса, подсети CIDR
/// (IPv4 и IPv6) и пользователи <c>u:{userId}</c>. Живёт в конфиге App Service, а не в базе (§5 п.6): там
/// настройки плоские, поэтому элемент — строка массива (<c>ReadApi__Degrade__AlwaysAllow__0</c>), и в одной
/// строке можно перечислить несколько через запятую, точку с запятой или пробел.
/// <para>Сырой адрес, а не хэш: хэш клиента суточный, по нему блокировать нечего. Адрес подозрительного
/// берётся из записи <c>scrape-suspect</c> / <c>read-api-degrade</c> (поле <c>Ip</c>).</para>
/// </summary>
public sealed class ReadApiAccessList
{
    private readonly List<IpRange> _ranges;
    private readonly HashSet<string> _users;

    private ReadApiAccessList(List<IpRange> ranges, HashSet<string> users, List<string> invalid)
    {
        _ranges = ranges;
        _users = users;
        Invalid = invalid;
    }

    /// <summary>Пустой список.</summary>
    public static ReadApiAccessList Empty { get; } = new([], new HashSet<string>(StringComparer.Ordinal), []);

    /// <summary>Элементы, которые не разобрались (опечатка в настройке) — их пишем в лог при старте.</summary>
    public IReadOnlyList<string> Invalid { get; }

    /// <summary>Пуст ли список (нечего проверять — быстрый путь).</summary>
    public bool IsEmpty => _ranges.Count == 0 && _users.Count == 0;

    /// <summary>Разбирает элементы настройки; пустые пропускает, неверные складывает в <see cref="Invalid"/>.</summary>
    public static ReadApiAccessList Parse(IEnumerable<string?>? values)
    {
        var ranges = new List<IpRange>();
        var users = new HashSet<string>(StringComparer.Ordinal);
        var invalid = new List<string>();
        if (values is null) return Empty;

        foreach (var value in values)
        {
            if (string.IsNullOrWhiteSpace(value)) continue;
            foreach (var raw in value.Split([',', ';', ' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                if (raw.StartsWith("u:", StringComparison.Ordinal) && raw.Length > 2) users.Add(raw);
                else if (IpRange.TryParse(raw, out var range)) ranges.Add(range);
                else invalid.Add(raw);
            }
        }
        return ranges.Count == 0 && users.Count == 0 && invalid.Count == 0 ? Empty : new(ranges, users, invalid);
    }

    /// <summary>Ключ клиента — вошедший из списка (<c>u:{userId}</c>, ровно как ключ лимитера).</summary>
    public bool HasUser(string? key) => key is not null && _users.Count > 0 && _users.Contains(key);

    /// <summary>Адрес попадает в один из адресов или подсетей списка.</summary>
    public bool HasAddress(IPAddress? ip)
    {
        if (ip is null || _ranges.Count == 0) return false;
        foreach (var r in _ranges)
            if (r.Contains(ip)) return true;
        return false;
    }
}

/// <summary>
/// Адрес или подсеть CIDR. Биты адреса за префиксом обнуляются (<c>203.0.113.7/24</c> — то же, что
/// <c>203.0.113.0/24</c>): в настройку часто вставляют адрес из лога с маской, и отказ из-за этого был бы
/// неожиданностью. Адрес без маски — один адрес (/32 или /128). IPv4, пришедший как IPv6
/// (<c>::ffff:1.2.3.4</c>), сравнивается как IPv4 — с обеих сторон.
/// </summary>
public readonly record struct IpRange
{
    private readonly byte[] _prefix;

    /// <summary>Семейство адресов (IPv4 / IPv6).</summary>
    public AddressFamily Family { get; }

    /// <summary>Длина префикса в битах.</summary>
    public int Bits { get; }

    private IpRange(byte[] prefix, int bits, AddressFamily family)
    {
        _prefix = prefix;
        Bits = bits;
        Family = family;
    }

    /// <summary>Сеть в каноничном виде: <c>203.0.113.0/24</c>.</summary>
    public override string ToString() => _prefix is null ? "" : new IPAddress(_prefix) + "/" + Bits.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Разбор <c>адрес</c> или <c>адрес/длина</c>; без исключений.</summary>
    public static bool TryParse(string? text, out IpRange range)
    {
        range = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var s = text.Trim();
        var slash = s.IndexOf('/');
        var addressPart = slash < 0 ? s : s[..slash];
        if (!IPAddress.TryParse(addressPart, out var address)) return false;
        // IPAddress.TryParse принимает и «12» (как 0.0.0.12) — требуем точку или двоеточие, иначе опечатка.
        if (!addressPart.Contains('.') && !addressPart.Contains(':')) return false;
        address = Canonical(address);
        var bytes = address.GetAddressBytes();
        var max = bytes.Length * 8;

        int bits;
        if (slash < 0) bits = max;
        else if (!int.TryParse(s.AsSpan(slash + 1), System.Globalization.NumberStyles.None,
                     System.Globalization.CultureInfo.InvariantCulture, out bits) || bits > max)
            return false;

        Mask(bytes, bits);
        range = new IpRange(bytes, bits, address.AddressFamily);
        return true;
    }

    /// <summary>Адрес в сети.</summary>
    public bool Contains(IPAddress? ip)
    {
        if (ip is null || _prefix is null) return false;
        ip = Canonical(ip);
        if (ip.AddressFamily != Family) return false;
        var bytes = ip.GetAddressBytes();
        var full = Bits / 8;
        for (var i = 0; i < full; i++)
            if (bytes[i] != _prefix[i]) return false;
        var rest = Bits % 8;
        if (rest == 0) return true;
        var mask = (byte)(0xFF << (8 - rest));
        return (bytes[full] & mask) == _prefix[full];
    }

    private static IPAddress Canonical(IPAddress ip) => ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;

    private static void Mask(byte[] bytes, int bits)
    {
        for (var i = 0; i < bytes.Length; i++)
        {
            var keep = Math.Clamp(bits - i * 8, 0, 8);
            bytes[i] &= (byte)(0xFF << (8 - keep));
        }
    }
}
