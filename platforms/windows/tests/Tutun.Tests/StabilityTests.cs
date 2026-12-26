using System.Text;
using Tutun.Core;
using Tutun.Service;
using Xunit;

namespace Tutun.Tests;

public class StabilityTests
{
    [Fact]
    public void SlowProbeSurvivesTimerTicks()
    {
        var slot = new ProbeSlot();
        Assert.True(slot.TryBegin(out var first));
        for (var i = 0; i < 3; i++) Assert.False(slot.TryBegin(out _));
        Assert.False(first.IsCancellationRequested);
        Assert.True(slot.Complete(first));
        Assert.True(slot.TryBegin(out _));
        slot.Cancel();
    }

    [Fact]
    public void LateFailoverCannotReplaceNewConnection()
    {
        var slot = new ProbeSlot();
        Assert.True(slot.TryBegin(out var old));
        slot.Cancel();
        Assert.True(old.IsCancellationRequested);
        Assert.True(slot.TryBegin(out var current));
        Assert.False(slot.Complete(old));
        Assert.False(slot.TryBegin(out _));
        Assert.True(slot.Complete(current));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(65536)]
    [InlineData(65537)]
    public async Task IpcLimitsPayloadEvenAcrossChunks(int size)
    {
        var body = new string('a', size);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(body + "\nignored"));
        Assert.Equal(body, Encoding.UTF8.GetString(await Ipc.ReadLineAsync(stream, default, size)));
        stream.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => Ipc.ReadLineAsync(stream, default, size - 1));
    }

    [Fact]
    public async Task IpcRejectsIncompleteCommand()
    {
        using var stream = new MemoryStream("{}"u8.ToArray());
        await Assert.ThrowsAsync<EndOfStreamException>(() => Ipc.ReadLineAsync(stream, default));
    }

    [Fact]
    public async Task SubscriptionHandlesBadExpiryAndOmitsDeviceOnHttp()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
        var request = SubscriptionFetcher.FetchAsync(new Subscription { Url = $"http://{listener.LocalEndpoint}/test" },
            new FetchOptions("device-test", true, "", TimeSpan.FromSeconds(5), AllowHttp: true), timeout.Token);
        using var client = await listener.AcceptTcpClientAsync(timeout.Token);
        using var stream = client.GetStream();
        using var reader = new StreamReader(stream);
        while (await reader.ReadLineAsync(timeout.Token) is { Length: > 0 } header)
            Assert.DoesNotContain("X-HWID", header, StringComparison.OrdinalIgnoreCase);
        const string body = "socks://dXNlcjpwYXNz@s.example.com:1080#SOCKS";
        var reply = $"HTTP/1.1 200 OK\r\nContent-Length: {body.Length}\r\nsubscription-userinfo: expire=9223372036854775807; upload=42\r\nConnection: close\r\n\r\n{body}";
        await stream.WriteAsync(Encoding.ASCII.GetBytes(reply), timeout.Token);
        var result = await request;
        Assert.Single(result.Servers);
        Assert.Null(result.Meta.Expire);
        Assert.Equal(42L, result.Meta.Upload);
    }

    [Fact]
    public async Task UserCancellationDoesNotBecomeSubscriptionTimeout()
    {
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            SubscriptionFetcher.FetchAsync(new Subscription { Url = "https://127.0.0.1:9/test" },
                new FetchOptions("", false, "", TimeSpan.FromSeconds(2)), cancel.Token));
    }
}
