using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using PrinterMelody.App;
using PrinterMelody.Core;

namespace PrinterMelody.Tests;

public class DiscoveryTests
{
    private const string Info = """{"result":{"moonraker_version":"v0.9","klippy_connected":true}}""";
    private static IPAddress Ip(string value) => IPAddress.Parse(value);
    private static readonly LocalLan Wifi = new(Ip("192.168.12.9"), 29);
    private static readonly LocalLan Ethernet = new(Ip("10.0.1.5"), 30);

    private sealed class FakeMoonraker(Func<Uri, string?> respond) : HttpMessageHandler
    {
        internal ConcurrentBag<Uri> Calls { get; } = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Headers.Authorization);
            Assert.Null(request.Content);
            var uri = request.RequestUri!;
            Assert.Equal(7125, uri.Port);
            Assert.Contains(uri.AbsolutePath, new[] { "/server/info", "/printer/info", "/machine/system_info" });
            Calls.Add(uri);
            string? json = respond(uri);
            return Task.FromResult(new HttpResponseMessage(json == null ? HttpStatusCode.NotFound : HttpStatusCode.OK)
            {
                Content = new StringContent(json ?? ""),
            });
        }
    }

    private static string? Reply(Uri uri, string name, string mac) => uri.AbsolutePath switch
    {
        "/server/info" => Info,
        "/printer/info" => JsonSerializer.Serialize(new { result = new { hostname = name } }),
        "/machine/system_info" => JsonSerializer.Serialize(new
        {
            result = new
            {
                system_info = new
                {
                    network = new
                    {
                        eth0 = new { mac_address = "02:00:00:00:00:01", ip_addresses = new[] { new { address = "10.0.0.9" } } },
                        wlan0 = new { mac_address = mac, ip_addresses = new[] { new { address = uri.Host } } }
                    }
                }
            }
        }),
        _ => null,
    };

    [Fact]
    public async Task DhcpReassignment_PrefersMatchingPrinterOnOtherAdapter_EvenWhenBothHaveSameName()
    {
        var prior = new PrinterEndpoint("192.168.12.10", "sparkx", "021234567890");
        var stub = new FakeMoonraker(uri => uri.Host switch
        {
            "192.168.12.10" => Reply(uri, "sparkx", "02:01:02:03:04:05"),
            "10.0.1.6" => Reply(uri, "sparkx", "02:12:34:56:78:90"),
            _ => null,
        });
        using var http = new HttpClient(stub);
        var discovery = new DiscoveryHelper(http, () => [Wifi, Ethernet],
            (lan, _) => Task.FromResult<IPAddress[]>(lan == Ethernet
                ? [Ip("10.0.1.6"), Ip("10.0.1.6"), Ip("203.0.113.1"), Ip("10.99.9.9")] : []));
        var choices = await discovery.FindAsync(prior, false, CancellationToken.None);
        var picked = DiscoveryHelper.Match(prior, choices);
        Assert.Equal(prior with { Address = "10.0.1.6" }, picked);
        Assert.Equal(2, choices.Count);
        Assert.Equal(6, stub.Calls.Count);
        Assert.All(stub.Calls, uri => Assert.Contains(uri.Host, new[] { prior.Address, "10.0.1.6" }));
    }

    [Fact]
    public async Task SavedLocalName_FindsNewLeaseAcrossAWiderLanWithoutEnumeratingTheWholeLan()
    {
        var lan = new LocalLan(Ip("192.168.12.7"), 23);
        var prior = new PrinterEndpoint("192.168.12.10", "sparkx");
        var stub = new FakeMoonraker(uri => uri.Host == "192.168.13.190"
            ? Reply(uri, "sparkx", "02:12:34:56:78:90") : null);
        using var http = new HttpClient(stub);
        var discovery = new DiscoveryHelper(http, () => [lan], (_, _) => Task.FromResult(Array.Empty<IPAddress>()),
            (name, _) =>
            {
                Assert.Equal("sparkx", name);
                return Task.FromResult(new[] { Ip("192.168.13.190"), Ip("192.168.15.80") });
            });
        var found = await discovery.FindAsync(prior, false, CancellationToken.None);
        Assert.Equal("192.168.13.190", Assert.Single(found).Address);
        Assert.Equal(4, stub.Calls.Count);
    }

    [Fact]
    public async Task KnownAddress_RequiresNoOtherProbes()
    {
        var prior = new PrinterEndpoint("192.168.12.10", "printer", "021234567890");
        var stub = new FakeMoonraker(uri => Reply(uri, "printer", "02:12:34:56:78:90"));
        using var http = new HttpClient(stub);
        var discovery = new DiscoveryHelper(http, () => [Wifi], (_, _) => throw new Exception("Unnecessary mDNS"));
        var choices = await discovery.FindAsync(prior, false, CancellationToken.None);
        Assert.Equal(prior, Assert.Single(choices));
        Assert.All(stub.Calls, uri => Assert.Equal(prior.Address, uri.Host));
    }

    [Fact]
    public async Task NoMulticast_FallsBackToPrivateConnectedHostsOnly_RejectsUnrelatedJson()
    {
        var stub = new FakeMoonraker(uri => uri.Host switch
        {
            "192.168.12.10" => "{\"result\":{}}",
            "192.168.12.11" => "not json",
            "192.168.12.12" => throw new HttpRequestException("Wi-Fi handoff"),
            "10.0.1.6" => uri.AbsolutePath == "/server/info" ? Info : null,
            _ => null,
        });
        using var http = new HttpClient(stub);
        var discovery = new DiscoveryHelper(http, () => [Wifi, Ethernet, Wifi], (_, _) => Task.FromResult(Array.Empty<IPAddress>()));
        var choices = await discovery.FindAsync(null, false, CancellationToken.None);
        Assert.Equal("10.0.1.6", Assert.Single(choices).Address);
        var probed = stub.Calls.Where(uri => uri.AbsolutePath == "/server/info").ToArray();
        Assert.Equal(6, probed.Length);
        Assert.Equal(6, probed.Select(uri => uri.Host).Distinct().Count());
        Assert.All(probed, uri => Assert.True(Wifi.ContainsHost(Ip(uri.Host)) || Ethernet.ContainsHost(Ip(uri.Host))));
    }

    [Fact]
    public async Task ExplicitFind_ListsMultiplePrinters_AndNeverChoosesFirstArbitrarily()
    {
        var stub = new FakeMoonraker(uri => uri.Host is "192.168.12.10" or "192.168.12.11" && uri.AbsolutePath == "/server/info" ? Info : null);
        using var http = new HttpClient(stub);
        var discovery = new DiscoveryHelper(http, () => [Wifi], (_, _) => Task.FromResult(new[] { Ip("192.168.12.10") }));
        var choices = await discovery.FindAsync(null, true, CancellationToken.None);
        Assert.Equal(2, choices.Count);
        Assert.Null(DiscoveryHelper.Match(null, choices));
        Assert.Null(DiscoveryHelper.Match(new PrinterEndpoint("192.168.12.12"), choices));
    }

    [Fact]
    public void KnownMismatch_IsNotAnAutomaticMatch_EvenAtTheSameIp()
    {
        var old = new PrinterEndpoint("192.168.12.10", "sparkx", "020000123456");
        Assert.Null(DiscoveryHelper.Match(old, [old with { Mac = "020000999999" }]));
        Assert.Null(DiscoveryHelper.Match(old, [old, old with { Address = "192.168.12.11" }]));
        var unnamed = new PrinterEndpoint("192.168.12.14");
        Assert.Equal(unnamed, DiscoveryHelper.Match(new PrinterEndpoint("192.168.12.10"), [unnamed]));
    }

    [Fact]
    public async Task CancelledDiscovery_DoesNotTouchTheNetwork()
    {
        using var http = new HttpClient(new FakeMoonraker(_ => throw new Exception("Should not run")));
        var discovery = new DiscoveryHelper(http, () => [Wifi], (_, _) => throw new Exception("Should not run"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => discovery.FindAsync(null, false, new CancellationToken(true)));
    }

    [Fact]
    public void SubnetRules_ExcludeSelfNetworkBroadcastAndPublicHosts_AndBoundLargeNetworks()
    {
        Assert.False(Wifi.ContainsHost(Wifi.Address));
        Assert.False(Wifi.ContainsHost(Ip("192.168.12.8")));
        Assert.False(Wifi.ContainsHost(Ip("192.168.12.15")));
        Assert.False(Wifi.ContainsHost(Ip("192.168.12.16")));
        Assert.False(LocalLan.IsPrivate(IPAddress.Loopback));
        Assert.False(LocalLan.IsPrivate(IPAddress.IPv6Loopback));
        Assert.Empty(new LocalLan(Ip("203.0.113.1"), 24).Neighbors());
        Assert.Equal(253, new LocalLan(Ip("172.16.40.3"), 16).Neighbors().Count());
    }

    [Fact]
    public void DnsSdQuery_AsksOnlyForTheMoonrakerPtrRecord()
    {
        byte[] body = DiscoveryHelper.MoonrakerQuestion(1234);
        Assert.Equal(new byte[] { 4, 210, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0 }, body[..12]);
        Assert.Equal("\n_moonraker\u0004_tcp\u0005local\0", System.Text.Encoding.ASCII.GetString(body[12..^4]));
        Assert.Equal(new byte[] { 0, 12, 0, 1 }, body[^4..]);
    }

    [Fact]
    public void PairedKeyCannotBeReplacedByDiscovery_OrSentToFirstUsePrompt()
    {
        Assert.False(PrinterClient.TrustsHostKey("previous", "other", _ => throw new Exception("No re-pair prompt")));
        Assert.True(PrinterClient.TrustsHostKey("previous", "previous", null));
        Assert.False(PrinterClient.TrustsHostKey(null, "first", null));
        Assert.True(PrinterClient.TrustsHostKey(null, "first", fingerprint => fingerprint == "first"));
    }

    [Fact]
    public void Pairing_RemembersTheDeviceButNoLoginCredentials()
    {
        string file = Path.Combine(AppContext.BaseDirectory, $"pair-{Guid.NewGuid():N}.json");
        try
        {
            var pair = new PrinterPair(new PrinterEndpoint("192.168.12.11", "sparkx"), "first-key");
            pair.Save(file);
            var moved = pair with { Printer = pair.Printer with { Address = "192.168.12.12" } };
            moved.Save(file);
            Assert.Equal(moved, PrinterPair.Load(file));
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            Assert.Equal(new[] { "Printer", "HostKey" }, doc.RootElement.EnumerateObject().Select(p => p.Name));
            Assert.Equal(new[] { "Address", "Name", "Mac" }, doc.RootElement.GetProperty("Printer").EnumerateObject().Select(p => p.Name));
        }
        finally { File.Delete(file); }
    }
}
