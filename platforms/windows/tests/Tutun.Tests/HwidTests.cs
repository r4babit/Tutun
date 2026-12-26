using System.Net;
using Tutun.Core;
using Xunit;

namespace Tutun.Tests;

public class HwidTests
{
    readonly Subscription sub = new() { Url = "https://example.org/private" };
    readonly FetchOptions options = new("test-id", false, "", TimeSpan.FromSeconds(5), true);

    sealed class Fake(params HttpResponseMessage[] replies) : HttpMessageHandler
    {
        public List<bool> Sent { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var sent = req.Headers.Contains("X-HWID");
            Assert.Equal(sent, req.Headers.Contains("X-Device-OS"));
            if (sent) Assert.Equal("test-id", req.Headers.GetValues("X-HWID").Single());
            Sent.Add(sent);
            return Task.FromResult(replies[Sent.Count - 1]);
        }
    }

    static HttpResponseMessage Reply(string? flag = null, int status = 200)
    {
        var r = new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent("socks://dXNlcjpwYXNz@s.example.com:1080#SOCKS")
        };
        if (flag != null) r.Headers.Add(flag, "True");
        return r;
    }

    [Theory]
    [InlineData("x-hwid-not-supported", 200)]
    [InlineData("x-hwid-required", 403)]
    public async Task ConsentIsScoped(string flag, int status)
    {
        var fake = new Fake(Reply(flag, status), Reply(), Reply(), Reply());
        var grants = new HashSet<string>();
        var prompts = 0;
        async Task Fetch(Subscription s)
        {
            var key = SubscriptionFetcher.PermissionKey(s);
            await SubscriptionFetcher.FetchAsync(s, options with { SendHWID = grants.Contains(key) },
                confirmDevice: host => { Assert.Equal("example.org", host); prompts++; return grants.Add(key); }, transport: fake);
        }
        await Fetch(sub);
        await Fetch(sub.Copy());
        Assert.DoesNotContain("private", grants.Single());
        Assert.DoesNotContain(SubscriptionFetcher.PermissionKey(new Subscription { Url = sub.Url }), grants);
        sub.Url += "2";
        await Fetch(sub);
        Assert.Equal(1, prompts);
        Assert.Equal(new[] { false, true, true, false }, fake.Sent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NoRetryLoop(bool allow)
    {
        var fake = new Fake(Reply("x-hwid-not-supported"), Reply("x-hwid-not-supported"));
        int prompts = 0;
        await Assert.ThrowsAnyAsync<SubscriptionException>(() => SubscriptionFetcher.FetchAsync(sub, options,
            confirmDevice: _ => { prompts++; return allow; }, transport: fake));
        Assert.Equal(1, prompts);
        Assert.Equal(allow ? new[] { false, true } : new[] { false }, fake.Sent);
    }

    [Fact]
    public async Task BackgroundDoesNotRetry()
    {
        var fake = new Fake(Reply("x-hwid-required"));
        await Assert.ThrowsAnyAsync<SubscriptionException>(() => SubscriptionFetcher.FetchAsync(sub, options, transport: fake));
        Assert.False(fake.Sent.Single());
    }

    [Theory]
    [InlineData("http://example.org/a", "x-hwid-required")]
    [InlineData("https://example.org/a", "x-hwid-max-devices-reached")]
    [InlineData("https://example.org/a", null)]
    public async Task NoPrompt(string url, string? flag)
    {
        sub.Url = url;
        var fake = new Fake(Reply(flag, 403));
        await Assert.ThrowsAnyAsync<SubscriptionException>(() => SubscriptionFetcher.FetchAsync(sub, options,
            confirmDevice: _ => throw new InvalidOperationException(), transport: fake));
        Assert.False(fake.Sent.Single());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RedirectStripsDevice(bool granted)
    {
        var redirect = Reply(null, 302);
        redirect.Headers.Location = new Uri("https://other.example.org/");
        var fake = new Fake(redirect, Reply("x-hwid-required"));
        await Assert.ThrowsAnyAsync<SubscriptionException>(() => SubscriptionFetcher.FetchAsync(sub, options with { SendHWID = granted },
            confirmDevice: _ => throw new InvalidOperationException(), transport: fake));
        Assert.Equal(new[] { granted, false }, fake.Sent);
    }
}
