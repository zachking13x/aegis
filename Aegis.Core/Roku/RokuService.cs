using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Xml.Linq;

namespace Aegis.Core.Roku;

/// <summary>The Roku control surface the TV tool depends on (so it can be faked in tests).</summary>
public interface IRokuControl
{
    Task<bool> KeyAsync(string key, CancellationToken ct = default);
    Task<IReadOnlyList<(string Name, string Id)>> AppsAsync(CancellationToken ct = default);
    Task<bool> LaunchAsync(string appId, CancellationToken ct = default);
    Task<bool> WakeAsync(CancellationToken ct = default);
}

/// <summary>
/// Controls a Roku TV over its local External Control Protocol (ECP) — plain HTTP on port 8060, no key, no
/// cloud. Finds the TV by SSDP (cached), then sends keypresses (PowerOn/Off, volume, navigation, play) and
/// launches channels. Zach's is a 50" onn. Roku TV that supports Wake-on-WLAN, so PowerOn wakes it from
/// standby. All calls are best-effort and time-boxed; nothing throws into the tool layer.
/// </summary>
public sealed class RokuService : IRokuControl
{
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(10);

    private string? _baseUrl;      // e.g. "http://192.168.1.162:8060"
    private DateTime _foundUtc = DateTime.MinValue;
    private string? _overrideHost; // a pinned IP, if Zach set one
    private string? _mac;          // the TV's MAC — for Wake-on-LAN when it's deep-asleep and off the network

    // A sleeping Roku TV drops off the network, so ECP/discovery can't reach it — only a Wake-on-LAN magic
    // packet (which it supports) wakes it. We persist the learned MAC + last host so waking works across
    // restarts, in the app data dir (not source, not the memory DB).
    private static string StatePath => Path.Combine(AegisPaths.DataDir, "roku.json");
    private sealed record State(string? Mac, string? Host);

    public RokuService()
    {
        try
        {
            if (File.Exists(StatePath) &&
                System.Text.Json.JsonSerializer.Deserialize<State>(File.ReadAllText(StatePath)) is { } s)
            {
                _mac = s.Mac;
                if (!string.IsNullOrWhiteSpace(s.Host)) SetHost(s.Host!);
            }
        }
        catch { /* corrupt/missing state — discovery + learning will rebuild it */ }
    }

    /// <summary>Pin the TV's MAC (for Wake-on-LAN). Persisted.</summary>
    public void SetMac(string mac) { _mac = Normalize(mac); Save(); }

    private void Save()
    {
        try { File.WriteAllText(StatePath, System.Text.Json.JsonSerializer.Serialize(new State(_mac, _overrideHost))); }
        catch { /* best-effort persistence */ }
    }

    private static string? Normalize(string? mac) =>
        string.IsNullOrWhiteSpace(mac) ? null
        : new string(mac.Where(c => Uri.IsHexDigit(c)).ToArray()).ToUpperInvariant() is { Length: 12 } h ? h : null;

    /// <summary>Send a Wake-on-LAN magic packet to the TV's MAC so it powers on from deep sleep. Broadcasts on
    /// every local /24 (ports 9 and 7). No-op (false) if we don't know the MAC yet.</summary>
    public async Task<bool> WakeAsync(CancellationToken ct = default)
    {
        if (Normalize(_mac) is not { } hex) return false;
        var macBytes = Enumerable.Range(0, 6).Select(i => Convert.ToByte(hex.Substring(i * 2, 2), 16)).ToArray();
        var packet = new byte[102];
        for (var i = 0; i < 6; i++) packet[i] = 0xFF;
        for (var i = 1; i <= 16; i++) Array.Copy(macBytes, 0, packet, i * 6, 6);

        var sent = false;
        foreach (var local in LocalIPv4())
        {
            var b = local.GetAddressBytes();
            var bcast = new IPAddress(new byte[] { b[0], b[1], b[2], 255 });
            foreach (var port in new[] { 9, 7 })
            {
                try
                {
                    using var udp = new UdpClient(new IPEndPoint(local, 0)) { EnableBroadcast = true };
                    await udp.SendAsync(packet, packet.Length, new IPEndPoint(bcast, port));
                    await udp.SendAsync(packet, packet.Length, new IPEndPoint(IPAddress.Broadcast, port));
                    sent = true;
                }
                catch { /* try the next interface/port */ }
            }
        }
        return sent;
    }

    /// <summary>Pin the TV's address (an IP or host, optional :port) so discovery isn't needed.</summary>
    public void SetHost(string host)
    {
        host = host.Trim().Replace("http://", "").Replace("https://", "").TrimEnd('/');
        if (host.Length == 0) { _overrideHost = null; return; }
        if (!host.Contains(':')) host += ":8060"; // ECP default port
        _overrideHost = "http://" + host;
    }

    /// <summary>Resolve the TV's base URL: a pinned host, a fresh cached discovery, or a new SSDP search.</summary>
    public async Task<string?> ResolveAsync(CancellationToken ct = default)
    {
        if (_overrideHost is not null) return _overrideHost;
        if (_baseUrl is not null && DateTime.UtcNow - _foundUtc < CacheTtl) return _baseUrl;
        var found = await DiscoverAsync(ct);
        if (found is not null) { _baseUrl = found; _foundUtc = DateTime.UtcNow; }
        return _baseUrl;
    }

    // Find the Roku's ECP endpoint. On a multi-NIC PC, plain SSDP can go out the wrong adapter, so we (1) send
    // M-SEARCH from EACH local IPv4 interface (multicast + subnet broadcast), then (2) fall back to a direct
    // HTTP scan of each local /24 on the ECP port — reliable even when multicast is dropped.
    private const string SsdpQuery =
        "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nST: roku:ecp\r\nMX: 2\r\n\r\n";

    private async Task<string?> DiscoverAsync(CancellationToken ct)
    {
        var locals = LocalIPv4().ToList();
        foreach (var local in locals)
            if (await SsdpOnAsync(local, ct) is { } url) return url;
        if (await SsdpOnAsync(null, ct) is { } any) return any;         // default interface
        foreach (var local in locals)
            if (await ScanSubnetAsync(local, ct) is { } hit) return hit; // direct HTTP fallback
        return null;
    }

    // Only REAL private-LAN interfaces (192.168/10/172.16-31). Skips 169.254 APIPA junk on unused adapters and
    // the Tailscale 100.x address — otherwise discovery wastes many seconds scanning dead subnets.
    private static IEnumerable<IPAddress> LocalIPv4() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && IsPrivateLan(a))
            .Distinct();

    private static bool IsPrivateLan(IPAddress a)
    {
        var b = a.GetAddressBytes();
        return (b[0] == 192 && b[1] == 168) || b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31);
    }

    private static async Task<string?> SsdpOnAsync(IPAddress? local, CancellationToken ct)
    {
        try
        {
            using var udp = local is null ? new UdpClient() : new UdpClient(new IPEndPoint(local, 0));
            udp.EnableBroadcast = true;
            var bytes = Encoding.ASCII.GetBytes(SsdpQuery);
            await udp.SendAsync(bytes, bytes.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900));
            try { await udp.SendAsync(bytes, bytes.Length, new IPEndPoint(IPAddress.Broadcast, 1900)); } catch { }

            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(2));
            while (!cts.IsCancellationRequested)
            {
                UdpReceiveResult res;
                try { res = await udp.ReceiveAsync(cts.Token); } catch { break; }
                var resp = Encoding.ASCII.GetString(res.Buffer);
                if (!resp.Contains("roku", StringComparison.OrdinalIgnoreCase)) continue;
                var loc = resp.Split("\r\n").FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase));
                if (loc is not null) return loc["LOCATION:".Length..].Trim().TrimEnd('/');
            }
        }
        catch { }
        return null;
    }

    // Probe every host on this interface's /24 for a Roku ECP endpoint (port 8060, /query/device-info).
    private async Task<string?> ScanSubnetAsync(IPAddress local, CancellationToken ct)
    {
        var b = local.GetAddressBytes();
        if (b.Length != 4) return null;
        var prefix = $"{b[0]}.{b[1]}.{b[2]}.";
        using var probe = new HttpClient { Timeout = TimeSpan.FromMilliseconds(700) };
        using var gate = new SemaphoreSlim(40);
        var found = new TaskCompletionSource<string?>();

        var tasks = Enumerable.Range(1, 254).Select(async i =>
        {
            var ip = prefix + i;
            await gate.WaitAsync(ct);
            try
            {
                var xml = await probe.GetStringAsync($"http://{ip}:8060/query/device-info", ct);
                if (xml.Contains("roku", StringComparison.OrdinalIgnoreCase) || xml.Contains("<is-tv>true", StringComparison.OrdinalIgnoreCase))
                    found.TrySetResult($"http://{ip}:8060");
            }
            catch { /* not a Roku / no response */ }
            finally { gate.Release(); }
        });

        var all = Task.WhenAll(tasks);
        var winner = await Task.WhenAny(found.Task, all);
        return winner == found.Task ? found.Task.Result : null;
    }

    /// <summary>Send an ECP keypress (PowerOn, PowerOff, VolumeUp, Home, Play, Up, Select, …).</summary>
    public async Task<bool> KeyAsync(string key, CancellationToken ct = default)
    {
        var baseUrl = await ResolveAsync(ct);
        if (baseUrl is null) return false;
        try
        {
            var r = await _http.PostAsync($"{baseUrl}/keypress/{Uri.EscapeDataString(key)}", null, ct);
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    /// <summary>Installed channels (name → id), for launching by name.</summary>
    public async Task<IReadOnlyList<(string Name, string Id)>> AppsAsync(CancellationToken ct = default)
    {
        var baseUrl = await ResolveAsync(ct);
        if (baseUrl is null) return [];
        try
        {
            var xml = await _http.GetStringAsync($"{baseUrl}/query/apps", ct);
            return XDocument.Parse(xml).Descendants("app")
                .Select(a => (Name: a.Value.Trim(), Id: a.Attribute("id")?.Value ?? ""))
                .Where(a => a.Id.Length > 0)
                .ToList();
        }
        catch { return []; }
    }

    /// <summary>Launch a channel by its Roku app id.</summary>
    public async Task<bool> LaunchAsync(string appId, CancellationToken ct = default)
    {
        var baseUrl = await ResolveAsync(ct);
        if (baseUrl is null) return false;
        try
        {
            var r = await _http.PostAsync($"{baseUrl}/launch/{Uri.EscapeDataString(appId)}", null, ct);
            return r.IsSuccessStatusCode;
        }
        catch { return false; }
    }

    /// <summary>Reach the TV (must be awake) and remember its MAC, so Wake-on-LAN can rouse it from sleep
    /// later. Returns true once a MAC is known. Safe to call in the background at startup.</summary>
    public async Task<bool> LearnAsync(CancellationToken ct = default)
    {
        var baseUrl = await ResolveAsync(ct);
        if (baseUrl is null) return _mac is not null;
        try
        {
            var xml = await _http.GetStringAsync($"{baseUrl}/query/device-info", ct);
            var d = XDocument.Parse(xml).Root;
            var mac = d?.Element("wifi-mac")?.Value ?? d?.Element("ethernet-mac")?.Value;
            if (Normalize(mac) is { } m && m != _mac) { _mac = m; Save(); }
        }
        catch { /* transient — keep whatever MAC we already had */ }
        return _mac is not null;
    }

    /// <summary>The TV's friendly name (for confirmations), or null if unreachable.</summary>
    public async Task<string?> NameAsync(CancellationToken ct = default)
    {
        var baseUrl = await ResolveAsync(ct);
        if (baseUrl is null) return null;
        try
        {
            var xml = await _http.GetStringAsync($"{baseUrl}/query/device-info", ct);
            var d = XDocument.Parse(xml).Root;
            return d?.Element("friendly-device-name")?.Value
                ?? d?.Element("user-device-name")?.Value
                ?? d?.Element("model-name")?.Value;
        }
        catch { return null; }
    }
}
