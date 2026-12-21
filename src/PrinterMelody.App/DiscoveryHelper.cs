using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;

namespace PrinterMelody.App;

/// <summary>
/// Read-only multi-subnet Moonraker IP discovery (GET /server/info on port 7125).
/// Never mutates printer state or interferes with ongoing print jobs.
/// </summary>
internal static class DiscoveryHelper
{
    private const int MoonrakerPort = 7125;
    private static readonly string[] KnownSubnetPrefixes = ["192.168.78"];
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMilliseconds(1500) };

    public static async Task<string?> FindPrinterIpAsync(string currentHost, CancellationToken ct = default)
    {
        var prefixes = new List<string>();
        AddPrefix(prefixes, currentHost);
        foreach (var p in KnownSubnetPrefixes)
            if (!prefixes.Contains(p)) prefixes.Add(p);
        AddPrefix(prefixes, GetLocalIpv4());

        foreach (var prefix in prefixes)
        {
            if (ct.IsCancellationRequested) return null;
            string? found = await ScanSubnetAsync(prefix, ct);
            if (!string.IsNullOrWhiteSpace(found))
                return found;
        }
        return null;
    }

    private static void AddPrefix(List<string> list, string? ip)
    {
        if (string.IsNullOrWhiteSpace(ip)) return;
        if (!IPAddress.TryParse(ip, out var parsed) || parsed.AddressFamily != AddressFamily.InterNetwork) return;
        if (IPAddress.IsLoopback(parsed)) return;
        var parts = ip.Split('.');
        if (parts.Length == 4)
        {
            var prefix = $"{parts[0]}.{parts[1]}.{parts[2]}";
            if (!list.Contains(prefix)) list.Add(prefix);
        }
    }

    private static string? GetLocalIpv4()
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, 0);
            socket.Connect("8.8.8.8", 80);
            return (socket.LocalEndPoint as IPEndPoint)?.Address.ToString();
        }
        catch { return null; }
    }

    private static async Task<string?> ScanSubnetAsync(string prefix, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var sem = new SemaphoreSlim(24);
        string? found = null;

        var tasks = new List<Task>(254);
        for (int i = 1; i <= 254; i++)
        {
            string candidate = $"{prefix}.{i}";
            tasks.Add(Task.Run(async () =>
            {
                bool acquired = false;
                try
                {
                    await sem.WaitAsync(cts.Token);
                    acquired = true;
                    if (await IsMoonrakerAsync(candidate, cts.Token))
                    {
                        if (Interlocked.CompareExchange(ref found, candidate, null) == null)
                            cts.Cancel();
                    }
                }
                catch (OperationCanceledException) { }
                finally
                {
                    if (acquired) sem.Release();
                }
            }, CancellationToken.None));
        }

        await Task.WhenAll(tasks);
        return found;
    }

    private static async Task<bool> IsMoonrakerAsync(string ip, CancellationToken ct)
    {
        try
        {
            using var tcp = new TcpClient();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(1500);
            await tcp.ConnectAsync(ip, MoonrakerPort, timeout.Token);
        }
        catch { return false; }

        try
        {
            using var resp = await Http.GetAsync($"http://{ip}:{MoonrakerPort}/server/info", ct);
            if (!resp.IsSuccessStatusCode) return false;
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.TryGetProperty("result", out _);
        }
        catch { return false; }
    }
}
