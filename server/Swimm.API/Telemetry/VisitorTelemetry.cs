using System.Diagnostics;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Swimm.Application.Constants;

namespace Swimm.API.Telemetry;

/// <summary>
/// Откуда посетитель и живой ли он (решение Влада 07.12.2026) — метки на спане запроса, считает их блок
/// «Посетители» на /Admin/AppInsights (<c>IVisitorStatsReader</c>).
/// <list type="bullet">
/// <item><b>Страна и город.</b> Инструментарий видит запрос ДО <c>UseForwardedHeaders</c> и пишет в
///   <see cref="ClientAddressTag"/> адрес фронтенда App Service — Azure определял по нему место нашего же
///   сервера (Рамат-Ган). На ответе адрес соединения уже настоящий (Program.cs, ForwardedHeaders) — им метку
///   и переписываем. Azure по нему определяет страну и город, а сам адрес обнуляет (маскировка
///   <c>DisableIpMasking = false</c> на ресурсе <c>swimhub-ai</c>, проверено 07.12.2026). В
///   <c>Properties</c> эта метка не попадает: экспортёр забирает её в поле места.</item>
/// <item><b>Живой человек</b> — <see cref="HumanTag"/> = <c>new</c> на ПЕРВОМ за день запросе API, который
///   страница нашего сайта послала скриптом (есть <see cref="RequestReferrer.PageTag"/>), от посетителя,
///   не представившегося роботом. Робот без браузера скрипт не выполняет, поисковики с браузером
///   представляются (<see cref="RequestSource"/>). «Тот же посетитель» — адрес + браузер, но наружу уходит
///   только метка: ключ — хеш с солью, которая живёт в памяти процесса и меняется каждые сутки.</item>
/// <item><b>Вошедшие</b> — <see cref="SignedInTag"/> = <c>new</c> на первом за день запросе пользователя с
///   входом (ключ — его id, тоже хеш с солью).</item>
/// </list>
/// Чего метка НЕ умеет: перезапуск процесса (деплой) обнуляет память — человек, зашедший до и после, в этот
/// день посчитается дважды; два экземпляра сайта посчитали бы его каждый сам (сейчас экземпляр один).
/// Робот с настоящим браузером и чужим User-Agent посчитается человеком. Метка для статистики, прав по ней
/// не даём.
/// </summary>
internal static class VisitorTelemetry
{
    /// <summary>Атрибут OpenTelemetry, из которого экспортёр Azure берёт адрес для определения места.</summary>
    internal const string ClientAddressTag = "client.address";

    internal const string HumanTag = "swimm.human";
    internal const string SignedInTag = "swimm.signed_in";
    internal const string New = "new";

    /// <summary>Общий учёт процесса — им пользуется обогащение запроса (SwimmTelemetryExtensions).</summary>
    internal static readonly DailyVisitors Shared = new(TimeProvider.System);

    /// <summary>Метки ответа: настоящий адрес, первый за день живой заход, первый за день вход.</summary>
    internal static void Enrich(Activity activity, HttpContext http, DailyVisitors visitors)
    {
        var ip = Normalize(http.Connection.RemoteIpAddress);
        if (ip is not null) activity.SetTag(ClientAddressTag, ip);

        if (activity.GetTagItem(RequestSource.Tag) as string == RequestSource.Visitor
            && activity.GetTagItem(RequestReferrer.PageTag) is string
            && ip is not null
            && visitors.FirstHumanToday(ip, http.Request.Headers.UserAgent.ToString()))
            activity.SetTag(HumanTag, New);

        if (http.User.Identity?.IsAuthenticated == true
            && http.User.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } userId
            && visitors.FirstSignedInToday(userId))
            activity.SetTag(SignedInTag, New);
    }

    /// <summary>IPv4, пришедший как IPv6 (<c>::ffff:1.2.3.4</c>), — обычной записью; Azure ищет место по ней.</summary>
    internal static string? Normalize(IPAddress? ip) =>
        ip is null ? null : (ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip).ToString();
}

/// <summary>
/// Кто уже был сегодня (день — по Израилю). Хранит только хеши с солью этого дня; в полночь соль и оба
/// списка выбрасываются, поэтому вчерашний хеш нельзя ни сверить с сегодняшним, ни подобрать по адресу.
/// </summary>
internal sealed class DailyVisitors(TimeProvider time)
{
    /// <summary>Потолок ключей в день на каждый список — страховка памяти от наплыва ботов с разных адресов.</summary>
    internal const int MaxPerDay = 100_000;

    private readonly Lock _gate = new();
    private DateOnly _day;
    private byte[] _salt = [];
    private readonly HashSet<string> _humans = [];
    private readonly HashSet<string> _signedIn = [];

    /// <returns>true — этот адрес с этим браузером сегодня ещё не отмечался живым.</returns>
    internal bool FirstHumanToday(string ip, string? userAgent) => FirstToday(_humans, $"h|{ip}|{userAgent}");

    /// <returns>true — этот пользователь сегодня ещё не отмечался.</returns>
    internal bool FirstSignedInToday(string userId) => FirstToday(_signedIn, $"u|{userId}");

    private bool FirstToday(HashSet<string> seen, string raw)
    {
        lock (_gate)
        {
            var today = DateOnly.FromDateTime(IsraelTime.ToLocal(time.GetUtcNow().UtcDateTime));
            if (today != _day)
            {
                _day = today;
                _salt = RandomNumberGenerator.GetBytes(32);
                _humans.Clear();
                _signedIn.Clear();
            }

            if (seen.Count >= MaxPerDay) return false;
            return seen.Add(Convert.ToBase64String(HMACSHA256.HashData(_salt, Encoding.UTF8.GetBytes(raw)), 0, 16));
        }
    }
}
