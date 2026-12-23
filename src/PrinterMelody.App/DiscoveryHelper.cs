using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;

namespace PrinterMelody.App;

// Names and MAC addresses are discovery hints, never a substitute for the SSH host key.
internal sealed record PrinterEndpoint(string Address, string? Name = null, string? Mac = null)
{
    public override string ToString() => string.IsNullOrEmpty(Name) ? Address : $"{Name} ({Address})";
}

internal sealed record LocalLan(IPAddress Address, int PrefixLength)
{
    public static bool IsPrivate(IPAddress ip) => ip.GetAddressBytes() switch
    {
        [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _] => true,
        _ => false,
    };

    public bool ContainsHost(IPAddress ip)
    {
        if (PrefixLength is < 1 or > 30 || !IsPrivate(Address) || !IsPrivate(ip) || ip.Equals(Address))
            return false;
        uint mask = uint.MaxValue << (32 - PrefixLength);
        uint network = BinaryPrimitives.ReadUInt32BigEndian(Address.GetAddressBytes()) & mask;
        uint host = BinaryPrimitives.ReadUInt32BigEndian(ip.GetAddressBytes());
        return (host & mask) == network && host != network && host != (network | ~mask);
    }

    // Some firmware has no Zeroconf. Limit fallback to this adapter's local /24 or smaller.
    public IEnumerable<IPAddress> Neighbors()
    {
        byte[] bytes = Address.GetAddressBytes();
        for (int n = 1; n < 255; n++)
        {
            bytes[3] = (byte)n;
            var ip = new IPAddress(bytes);
            if (ContainsHost(ip)) yield return ip;
        }
    }

    public static LocalLan[] Active()
    {
        var networks = new HashSet<LocalLan>();
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (nic.OperationalStatus != OperationalStatus.Up || nic.IsReceiveOnly ||
                nic.NetworkInterfaceType is not (NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet
                    or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetFx
                    or NetworkInterfaceType.FastEthernetT)) continue;
            try
            {
                foreach (var entry in nic.GetIPProperties().UnicastAddresses)
                {
                    if (IsPrivate(entry.Address) && entry.PrefixLength is >= 1 and <= 30)
                        networks.Add(new LocalLan(entry.Address, entry.PrefixLength));
                }
            }
            catch (NetworkInformationException) { /* Adapter disappeared during a Wi-Fi handoff. */ }
        }
        return networks.ToArray();
    }
}

/// <summary>Read-only discovery. Never uses SSH, credentials, a proxy or HTTP redirects.</summary>
internal sealed class DiscoveryHelper
{
    private static readonly HttpClient LocalHttp = new(new HttpClientHandler
    {
        UseProxy = false,
        UseCookies = false,
        AllowAutoRedirect = false,
    }) { MaxResponseContentBufferSize = 128 * 1024 };

    private readonly HttpClient _http;
    private readonly Func<LocalLan[]> _interfaces;
    private readonly Func<LocalLan, CancellationToken, Task<IPAddress[]>> _advertisements;

    private readonly Func<string, CancellationToken, Task<IPAddress[]>>? _resolveLocalName;

    public DiscoveryHelper() : this(LocalHttp, LocalLan.Active, QueryMoonrakerAsync, ResolveLocalNameAsync) { }

    internal DiscoveryHelper(HttpClient http, Func<LocalLan[]> interfaces,
        Func<LocalLan, CancellationToken, Task<IPAddress[]>> advertisements,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolveLocalName = null)
    {
        _http = http;
        _interfaces = interfaces;
        _advertisements = advertisements;
        _resolveLocalName = resolveLocalName;
    }

    internal static PrinterEndpoint? Match(PrinterEndpoint? previous, IReadOnlyList<PrinterEndpoint> found)
    {
        if (previous == null) return found.Count == 1 ? found[0] : null;
        if (previous.Mac != null)
        {
            var same = found.Where(p => p.Mac == previous.Mac).ToArray();
            if (same.Length > 0) return same.Length == 1 ? same[0] : null;
        }

        var compatible = found.Where(p => previous.Mac == null || p.Mac == null).ToArray();
        if (previous.Name != null)
        {
            var named = compatible.Where(p => string.Equals(previous.Name, p.Name, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (named.Length > 0) return named.Length == 1 ? named[0] : null;
        }
        // Older builds may expose neither hostname nor MAC. A unique address is only a
        // candidate: connecting still requires the paired SSH key or explicit first-use trust.
        var uncertain = compatible.Where(p => previous.Name == null || p.Name == null).ToArray();
        return uncertain.FirstOrDefault(p => p.Address == previous.Address)
            ?? (found.Count == 1 && uncertain.Length == 1 ? uncertain[0] : null);
    }

    public async Task<IReadOnlyList<PrinterEndpoint>> FindAsync(PrinterEndpoint? previous, bool listAll, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var lans = _interfaces();
        var local = lans.Select(n => n.Address).ToHashSet();
        var tried = new HashSet<IPAddress>();
        var found = new ConcurrentBag<PrinterEndpoint>();
        bool OnLan(IPAddress ip) => !local.Contains(ip) && lans.Any(lan => lan.ContainsHost(ip));

        // Try the exact previously chosen address even on a routed private VLAN. Only
        // the locally attached networks below are eligible for automatic enumeration.
        if (previous != null && IPAddress.TryParse(previous.Address, out var saved) && !local.Contains(saved))
        {
            var direct = await ProbeAsync(saved, ct).ConfigureAwait(false);
            if (direct != null)
            {
                tried.Add(saved);
                found.Add(direct);
                if (!listAll && Match(previous, [direct]) != null) return [direct];
            }
        }

        if (lans.Length == 0 && found.IsEmpty)
            throw new InvalidOperationException(PrinterMelody.Core.Localizer.T("No active private Wi-Fi or Ethernet LAN. Check your connection."));
        var queries = lans.Select(lan => _advertisements(lan, ct)).ToList();
        if (_resolveLocalName != null && previous?.Name is { } hostname)
            queries.Add(_resolveLocalName(hostname, ct));
        var advertised = await Task.WhenAll(queries).ConfigureAwait(false);
        await CheckAsync(advertised.SelectMany(group => group).Where(OnLan), 2000).ConfigureAwait(false);
        if (!listAll && Match(previous, found.ToArray()) != null) return found.ToArray();

        // Interleave interfaces so an offline Ethernet link cannot starve Wi-Fi.
        var neighbors = lans.SelectMany(lan => lan.Neighbors()).Where(ip => !local.Contains(ip))
            .OrderBy(ip => ip.GetAddressBytes()[3]);
        await CheckAsync(neighbors, 850).ConfigureAwait(false);
        return found.OrderBy(p => p.Address, StringComparer.Ordinal).ToArray();

        Task CheckAsync(IEnumerable<IPAddress> candidates, int timeoutMs)
        {
            var targets = candidates.Where(tried.Add).ToArray();
            var options = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 20 };
            return Parallel.ForEachAsync(targets, options, async (ip, token) =>
            {
                var printer = await ProbeAsync(ip, token, timeoutMs);
                if (printer != null) found.Add(printer);
            });
        }
    }

    // A known .local name can move outside the bounded fallback range on a larger LAN.
    private static async Task<IPAddress[]> ResolveLocalNameAsync(string hostname, CancellationToken ct)
    {
        string label = hostname.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ? hostname[..^6] : hostname;
        if (label.Length is 0 or > 63 || label.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-')) return [];
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(1500);
        try
        {
            return await Dns.GetHostAddressesAsync($"{label}.local.", AddressFamily.InterNetwork, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return []; }
        catch (SocketException) { return []; }
    }

    // A legacy unicast-response mDNS question avoids taking over the system's port 5353.
    // Only the local responder address is used; advertised URLs and ports are not followed.
    internal static byte[] MoonrakerQuestion(ushort id)
    {
        byte[] question = [0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0,
            10, .. "_moonraker"u8, 4, .. "_tcp"u8, 5, .. "local"u8, 0, 0, 12, 0, 1];
        BinaryPrimitives.WriteUInt16BigEndian(question, id);
        return question;
    }

    private static async Task<IPAddress[]> QueryMoonrakerAsync(LocalLan lan, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(1250);
        var addresses = new HashSet<IPAddress>();
        try
        {
            using var udp = new UdpClient(new IPEndPoint(lan.Address, 0));
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, lan.Address.GetAddressBytes());
            udp.Client.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 1);
            ushort id = (ushort)Random.Shared.Next(1, 65536);
            var group = new IPEndPoint(IPAddress.Parse("224.0.0.251"), 5353);
            await udp.SendAsync(MoonrakerQuestion(id), group, timeout.Token).ConfigureAwait(false);
            while (addresses.Count < 32)
            {
                var reply = await udp.ReceiveAsync(timeout.Token).ConfigureAwait(false);
                var bytes = reply.Buffer;
                if (reply.RemoteEndPoint.Port != 5353 || bytes.Length < 12 || (bytes[2] & 0x80) == 0) continue;
                if (BinaryPrimitives.ReadUInt16BigEndian(bytes) != id || (bytes[6] | bytes[7]) == 0) continue;
                if (lan.ContainsHost(reply.RemoteEndPoint.Address)) addresses.Add(reply.RemoteEndPoint.Address);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
        catch (SocketException) { /* Multicast disabled: fall back to Moonraker HTTP. */ }
        ct.ThrowIfCancellationRequested();
        return addresses.ToArray();
    }

    internal async Task<PrinterEndpoint?> ProbeAsync(IPAddress ip, CancellationToken ct, int timeoutMs = 2000,
        bool reportAuth = false)
    {
        ct.ThrowIfCancellationRequested();
        if (!LocalLan.IsPrivate(ip)) return null;
        var info = await ReadResultAsync(ip, "server/info", timeoutMs, reportAuth, ct).ConfigureAwait(false);
        if (info is not { } server || !server.TryGetProperty("klippy_connected", out var connected) ||
            connected.ValueKind is not (JsonValueKind.True or JsonValueKind.False) ||
            (GetString(server, "moonraker_version") == null && GetString(server, "klippy_state") == null)) return null;

        var printerTask = ReadResultAsync(ip, "printer/info", 1500, false, ct);
        var machineTask = ReadResultAsync(ip, "machine/system_info", 1500, false, ct);
        await Task.WhenAll(printerTask, machineTask).ConfigureAwait(false);
        string? hostname = GetString(await printerTask.ConfigureAwait(false), "hostname");
        if (hostname is not { Length: > 0 and <= 64 } || hostname.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not ('-' or '_' or '.')))
            hostname = null;
        return new PrinterEndpoint(ip.ToString(), hostname, FindMac(await machineTask.ConfigureAwait(false), ip));
    }

    private static string? GetString(JsonElement? obj, string key) =>
        obj is { ValueKind: JsonValueKind.Object } value && value.TryGetProperty(key, out var field)
            && field.ValueKind == JsonValueKind.String ? field.GetString() : null;

    private static string? FindMac(JsonElement? machine, IPAddress ip)
    {
        if (machine is not { } result || !result.TryGetProperty("system_info", out var system) ||
            system.ValueKind != JsonValueKind.Object || !system.TryGetProperty("network", out var network) ||
            network.ValueKind != JsonValueKind.Object) return null;
        foreach (var nic in network.EnumerateObject())
        {
            var adapter = nic.Value;
            if (adapter.ValueKind != JsonValueKind.Object || !adapter.TryGetProperty("ip_addresses", out var ips) ||
                ips.ValueKind != JsonValueKind.Array || !ips.EnumerateArray().Any(a => GetString(a, "address") == ip.ToString())) continue;
            if (PhysicalAddress.TryParse(GetString(adapter, "mac_address"), out var mac) &&
                mac.GetAddressBytes().Length == 6 && mac.ToString() != "000000000000") return mac.ToString();
        }
        return null;
    }

    private async Task<JsonElement?> ReadResultAsync(IPAddress ip, string path, int ms, bool reportAuth, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ms);
        try
        {
            using var response = await _http.GetAsync($"http://{ip}:7125/{path}", timeout.Token).ConfigureAwait(false);
            if (reportAuth && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new UnauthorizedAccessException(PrinterMelody.Core.Localizer.T("Moonraker denied access. Check its trusted clients and API access."));
            if (!response.IsSuccessStatusCode) return null;
            var body = await response.Content.ReadAsByteArrayAsync(timeout.Token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(body);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("result", out var result)
                && result.ValueKind == JsonValueKind.Object ? result.Clone() : null;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (HttpRequestException) { return null; }
        catch (JsonException) { return null; }
    }
}
