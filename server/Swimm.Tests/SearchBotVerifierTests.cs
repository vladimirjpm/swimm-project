using System.Net;
using Swimm.API.Hosting;
using Swimm.Application.Abstractions;
using Xunit;

namespace Swimm.Tests;

/// <summary>Проверка поисковых роботов (З3а) на подставном DNS: без сети.</summary>
public class SearchBotVerifierTests
{
    internal const string GoogleUa = "Mozilla/5.0 (compatible; Googlebot/2.1; +http://www.google.com/bot.html)";
    internal const string BingUa = "Mozilla/5.0 (compatible; bingbot/2.0; +http://www.bing.com/bingbot.htm)";
    private const string Browser = "Mozilla/5.0 (Windows NT 10.0) Chrome/120 Safari/537.36";

    /// <summary>DNS из словарей; <see cref="Hold"/> — ответы ждут, пока тест не отпустит.</summary>
    internal sealed class FakeDns : ISearchBotDns
    {
        public readonly Dictionary<string, string> Ptr = [];
        public readonly Dictionary<string, IPAddress[]> A = new(StringComparer.OrdinalIgnoreCase);
        public int ReverseCalls;
        public TaskCompletionSource? Hold;
        public bool Hang;

        public async Task<string?> ReverseAsync(IPAddress address, CancellationToken ct)
        {
            Interlocked.Increment(ref ReverseCalls);
            if (Hang) await Task.Delay(Timeout.Infinite, ct);
            if (Hold is not null) await Hold.Task;
            return Ptr.TryGetValue(address.ToString(), out var host) ? host : throw new System.Net.Sockets.SocketException(11001);
        }

        public Task<IReadOnlyList<IPAddress>> ForwardAsync(string host, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(A.TryGetValue(host, out var list) ? list : []);

        /// <summary>Настоящий Googlebot: PTR и A сходятся.</summary>
        public FakeDns Google(string ip, string host = "crawl-66-249-66-1.googlebot.com")
        {
            Ptr[ip] = host;
            A[host] = [IPAddress.Parse(ip)];
            return this;
        }
    }

    private static SearchBotVerifier Make(FakeDns dns, int max = 100, int timeoutMs = 2000) =>
        new(dns, TimeProvider.System, max, TimeSpan.FromMilliseconds(timeoutMs));

    private static readonly IPAddress Ip = IPAddress.Parse("66.249.66.1");

    [Fact]
    public void Real_googlebot_is_verified_and_cached()
    {
        var dns = new FakeDns().Google("66.249.66.1");
        var v = Make(dns);

        Assert.Equal(SearchBotStatus.Verified, v.Check(Ip, GoogleUa));
        Assert.Equal(SearchBotStatus.Verified, v.Check(Ip, GoogleUa));
        Assert.Equal(1, dns.ReverseCalls);
    }

    [Fact]
    public void Ipv4_mapped_address_is_the_same_bot()
    {
        var v = Make(new FakeDns().Google("66.249.66.1"));
        Assert.Equal(SearchBotStatus.Verified, v.Check(IPAddress.Parse("::ffff:66.249.66.1"), GoogleUa));
    }

    [Fact]
    public void Browser_is_not_checked_at_all()
    {
        var dns = new FakeDns();
        Assert.Equal(SearchBotStatus.NotClaimed, Make(dns).Check(Ip, Browser));
        Assert.Equal(0, dns.ReverseCalls);
    }

    [Fact]
    public void Fake_googlebot_from_foreign_host_is_rejected()
    {
        var dns = new FakeDns();
        dns.Ptr["203.0.113.7"] = "vm-1.bc.googleusercontent.com";
        dns.A["vm-1.bc.googleusercontent.com"] = [IPAddress.Parse("203.0.113.7")];
        Assert.Equal(SearchBotStatus.Rejected, Make(dns).Check(IPAddress.Parse("203.0.113.7"), GoogleUa));
    }

    [Fact]
    public void Ptr_that_lies_is_rejected_by_forward_lookup()
    {
        // Владелец адреса сам пишет себе PTR «googlebot.com», но прямой DNS Google ведёт на другой адрес.
        var dns = new FakeDns();
        dns.Ptr["203.0.113.7"] = "crawl-66-249-66-1.googlebot.com";
        dns.A["crawl-66-249-66-1.googlebot.com"] = [Ip];
        Assert.Equal(SearchBotStatus.Rejected, Make(dns).Check(IPAddress.Parse("203.0.113.7"), GoogleUa));
    }

    [Fact]
    public void Googlebot_ua_with_bing_host_is_rejected_and_bing_is_verified()
    {
        var dns = new FakeDns();
        dns.Ptr["157.55.39.1"] = "msnbot-157-55-39-1.search.msn.com";
        dns.A["msnbot-157-55-39-1.search.msn.com"] = [IPAddress.Parse("157.55.39.1")];
        var v = Make(dns);
        Assert.Equal(SearchBotStatus.Rejected, v.Check(IPAddress.Parse("157.55.39.1"), GoogleUa));
        Assert.Equal(SearchBotStatus.Verified, v.Check(IPAddress.Parse("157.55.39.1"), BingUa));
    }

    [Fact]
    public void No_ptr_is_rejected_and_cached()
    {
        var dns = new FakeDns();
        var v = Make(dns);
        Assert.Equal(SearchBotStatus.Rejected, v.Check(Ip, GoogleUa));
        Assert.Equal(SearchBotStatus.Rejected, v.Check(Ip, GoogleUa));
        Assert.Equal(1, dns.ReverseCalls);
    }

    [Fact]
    public async Task Pending_until_dns_answers_then_verified()
    {
        var dns = new FakeDns().Google("66.249.66.1");
        dns.Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var v = Make(dns);

        Assert.Equal(SearchBotStatus.Pending, v.Check(Ip, GoogleUa));
        Assert.Equal(SearchBotStatus.Pending, v.Check(Ip, GoogleUa));
        Assert.Equal(1, dns.ReverseCalls); // второй запрос проверку не дублирует

        dns.Hold.SetResult();
        await Eventually(() => v.Check(Ip, GoogleUa) == SearchBotStatus.Verified);
    }

    [Fact]
    public async Task Dns_timeout_is_rejected()
    {
        var dns = new FakeDns { Hang = true };
        var v = Make(dns, timeoutMs: 50);
        Assert.Equal(SearchBotStatus.Pending, v.Check(Ip, GoogleUa));
        await Eventually(() => v.Check(Ip, GoogleUa) == SearchBotStatus.Rejected);
    }

    [Fact]
    public void Full_cache_does_not_call_dns()
    {
        var dns = new FakeDns();
        var v = Make(dns, max: 2);
        v.Check(IPAddress.Parse("203.0.113.1"), GoogleUa);
        v.Check(IPAddress.Parse("203.0.113.2"), GoogleUa);
        Assert.Equal(SearchBotStatus.Rejected, v.Check(IPAddress.Parse("203.0.113.3"), GoogleUa));
        Assert.Equal(2, dns.ReverseCalls);
        Assert.Equal(2, v.Count);
    }

    internal static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }
}
