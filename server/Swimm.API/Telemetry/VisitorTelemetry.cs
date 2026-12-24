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
/// <item><b>Свои не считаются</b> (решение Влада 24.12.2026). Администратор — не «живой» и не «вошедший»; с
///   ним до конца дня не считаются браузеры компьютеров с того же адреса: наши проверки без входа. Чужие
///   ТЕЛЕФОНЫ с этого адреса считаются — Wi-Fi бассейна и мобильный оператор дают один адрес многим.
///   Кого успели посчитать до входа администратора, вычитает <see cref="HumanUndoTag"/> = сколько.</item>
/// <item><b>Люди по соревнованиям</b> (решение Влада 24.12.2026) — <see cref="VisitTag"/> = ключ соревнования
///   (<c>e87</c>) на первом за день его запросе от этого посетителя (<see cref="CompetitionVisits"/>). Метка
///   говорит только «ещё один человек», кто и что он смотрел раньше — нет. Своих вычитает
///   <see cref="VisitUndoTag"/> = <c>e87:2,c5:1</c>.</item>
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
    /// <summary>Сколько уже отданных за сегодня меток <see cref="HumanTag"/> оказались своими — вычесть.</summary>
    internal const string HumanUndoTag = "swimm.human_undo";
    internal const string VisitTag = "swimm.visit";
    internal const string VisitUndoTag = "swimm.visit_undo";
    internal const string SignedInTag = "swimm.signed_in";
    internal const string New = "new";
    private const string AdminRole = "Admin";

    /// <summary>Общий учёт процесса — им пользуется обогащение запроса (SwimmTelemetryExtensions).</summary>
    internal static readonly DailyVisitors Shared = new(TimeProvider.System);

    /// <summary>Метки ответа: настоящий адрес, первый за день живой заход, первый за день вход.</summary>
    internal static void Enrich(
        Activity activity, HttpContext http, DailyVisitors visitors, CompetitionVisits? competitions = null)
    {
        var ip = Normalize(http.Connection.RemoteIpAddress);
        if (ip is not null) activity.SetTag(ClientAddressTag, ip);

        var userAgent = http.Request.Headers.UserAgent.ToString();
        if (http.User.Identity?.IsAuthenticated == true && http.User.IsInRole(AdminRole))
        {
            if (ip is not null && visitors.MarkOwn(ip, userAgent) is { } counted)
            {
                activity.SetTag(HumanUndoTag, counted.Humans);
                if (counted.Visits.Count > 0)
                    activity.SetTag(VisitUndoTag, string.Join(',', counted.Visits.Select(v => $"{v.Key}:{v.Value}")));
            }
            return;
        }

        if (activity.GetTagItem(RequestSource.Tag) as string == RequestSource.Visitor
            && activity.GetTagItem(RequestReferrer.PageTag) is string page
            && ip is not null)
        {
            if (visitors.FirstHumanToday(ip, userAgent)) activity.SetTag(HumanTag, New);
            if (http.Response.StatusCode < 400 && competitions?.Key(http.Request, page) is { } competition
                && visitors.FirstVisitToday(ip, userAgent, competition))
                activity.SetTag(VisitTag, competition);
        }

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
/// Кто уже был сегодня (день — по Израилю). Хранит только хеши с солью этого дня; в полночь соль и все
/// списки выбрасываются, поэтому вчерашний хеш нельзя ни сверить с сегодняшним, ни подобрать по адресу.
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
    private readonly HashSet<string> _visits = [];
    /// <summary>Свои: адреса администратора (для компьютеров) и его телефоны (адрес + браузер) — см. <see cref="Owner"/>.</summary>
    private readonly HashSet<string> _own = [];
    /// <summary>Что уже посчитано по владельцу — вычесть, если он окажется своим.</summary>
    private readonly Dictionary<string, Counted> _counted = [];

    /// <summary>Посчитанное за сегодня: живые и посетители по ключам соревнований.</summary>
    internal sealed class Counted
    {
        internal int Humans { get; set; }
        internal Dictionary<string, int> Visits { get; } = [];
    }

    /// <returns>true — этот адрес с этим браузером сегодня ещё не отмечался живым и он не свой.</returns>
    internal bool FirstHumanToday(string ip, string? userAgent)
    {
        lock (_gate)
        {
            StartDay();
            var owner = Owner(ip, userAgent);
            if (_own.Contains(owner)) return false;
            if (_humans.Count >= MaxPerDay || !_humans.Add(Visitor(ip, userAgent))) return false;
            CountedBy(owner).Humans++;
            return true;
        }
    }

    /// <returns>true — этот посетитель сегодня это соревнование ещё не смотрел и он не свой.</returns>
    internal bool FirstVisitToday(string ip, string? userAgent, string competition)
    {
        lock (_gate)
        {
            StartDay();
            var owner = Owner(ip, userAgent);
            if (_own.Contains(owner)) return false;
            if (_visits.Count >= MaxPerDay || !_visits.Add(Hash($"v|{ip}|{userAgent}|{competition}"))) return false;
            var visits = CountedBy(owner).Visits;
            visits[competition] = visits.GetValueOrDefault(competition) + 1;
            return true;
        }
    }

    /// <summary>
    /// Запрос администратора: с этого адреса до конца дня не считаем компьютеры, с телефона — только сам этот
    /// телефон.
    /// </summary>
    /// <returns>Что из посчитанного сегодня надо вычесть; нечего или уже вычтено — null.</returns>
    internal Counted? MarkOwn(string ip, string? userAgent)
    {
        lock (_gate)
        {
            StartDay();
            var owner = Owner(ip, userAgent);
            return _own.Add(owner) && _counted.Remove(owner, out var counted) ? counted : null;
        }
    }

    /// <returns>true — этот пользователь сегодня ещё не отмечался.</returns>
    internal bool FirstSignedInToday(string userId)
    {
        lock (_gate)
        {
            StartDay();
            return _signedIn.Count < MaxPerDay && _signedIn.Add(Hash($"u|{userId}"));
        }
    }

    /// <summary>Телефон или планшет. iPad в режиме «как компьютер» представляется маком — он сойдёт за компьютер.</summary>
    private static bool IsPhone(string? userAgent) =>
        userAgent is not null
        && (userAgent.Contains("Mobi", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("Android", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("iPhone", StringComparison.OrdinalIgnoreCase)
            || userAgent.Contains("iPad", StringComparison.OrdinalIgnoreCase));

    private string Visitor(string ip, string? userAgent) => Hash($"h|{ip}|{userAgent}");

    /// <summary>Чьим считать запрос: телефон — сам по себе, компьютер — по адресу вместе с соседними.</summary>
    private string Owner(string ip, string? userAgent) =>
        IsPhone(userAgent) ? Visitor(ip, userAgent) : Hash($"a|{ip}");

    private Counted CountedBy(string owner) =>
        _counted.TryGetValue(owner, out var counted) ? counted : _counted[owner] = new Counted();

    private string Hash(string raw) =>
        Convert.ToBase64String(HMACSHA256.HashData(_salt, Encoding.UTF8.GetBytes(raw)), 0, 16);

    /// <summary>Новый израильский день — новая соль и пустые списки. Вызывать под <see cref="_gate"/>.</summary>
    private void StartDay()
    {
        var today = DateOnly.FromDateTime(IsraelTime.ToLocal(time.GetUtcNow().UtcDateTime));
        if (today == _day) return;
        _day = today;
        _salt = RandomNumberGenerator.GetBytes(32);
        _humans.Clear();
        _signedIn.Clear();
        _own.Clear();
        _counted.Clear();
        _visits.Clear();
    }
}
