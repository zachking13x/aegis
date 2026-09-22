using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Aegis.Core.Roku;

/// <summary>A discovered/known Roku, as the tool + UI see it.</summary>
public readonly record struct RokuDeviceInfo(string Name, bool IsTv, bool Reachable);

public interface IRokuControl
{
    Task<bool> KeyAsync(string key, string? target = null, CancellationToken ct = default);
    Task<IReadOnlyList<(string Name, string Id)>> AppsAsync(string? target = null, CancellationToken ct = default);
    Task<bool> LaunchAsync(string appId, string? target = null, CancellationToken ct = default);
    Task<bool> WakeAsync(string? target = null, CancellationToken ct = default);
    /// <summary>All known Rokus (room name / friendly name, whether it's a TV, and whether it's reachable now).</summary>
    Task<IReadOnlyList<RokuDeviceInfo>> DevicesAsync(bool rediscover = false, CancellationToken ct = default);
    /// <summary>Give a Roku a room name ("living room"). Returns the new label, or null if no device matched.</summary>
    Task<string?> RenameAsync(string target, string newName, CancellationToken ct = default);
}

/// <summary>
/// Controls Roku devices over their local External Control Protocol (ECP) — plain HTTP on port 8060, no key,
/// no cloud. Zach has SEVERAL in the house, so this keeps a registry of every discovered Roku, lets each be
/// given a ROOM NAME, and routes a command to the one you asked for ("turn on the living room TV"). Devices are
/// found by SSDP (all responders, cached) with a /24 HTTP scan fallback, and identified by MAC (stable across
/// DHCP). A sleeping Roku TV drops off the network, so PowerOn also sends Wake-on-LAN to its MAC. The learned
/// MACs + room names persist in the app data dir. All calls are best-effort and time-boxed; nothing throws
/// into the tool layer.
/// </summary>
public sealed class RokuService : IRokuControl
{
    private sealed class Device
    {
        public string? Mac;        // stable id + Wake-on-LAN target
        public string Host = "";   // "http://ip:8060"
        public string? Name;       // Zach's room name, if set
        public string? Friendly;   // the Roku's own device name (fallback label)
        public bool IsTv;
        public DateTime SeenUtc;
        public string Label => !string.IsNullOrWhiteSpace(Name) ? Name! : !string.IsNullOrWhiteSpace(Friendly) ? Friendly! : Host;
    }

    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(3) };
    private readonly List<Device> _devices = new();
    private readonly object _lock = new();
    private string? _defaultMac;
    private DateTime _discoveredUtc = DateTime.MinValue;
    private static readonly TimeSpan CacheTtl = TimeSpan.FromMinutes(5);

    private static string StatePath => Path.Combine(AegisPaths.DataDir, "roku.json");
    private sealed record PersistDevice(string? Mac, string Host, string? Name, string? Friendly, bool IsTv);
    private sealed record State(List<PersistDevice>? Devices, string? DefaultMac);
    private sealed record LegacyState(string? Mac, string? Host); // v1 single-TV format

    public RokuService()
    {
        try
        {
            if (!File.Exists(StatePath)) return;
            var json = File.ReadAllText(StatePath);
            var s = System.Text.Json.JsonSerializer.Deserialize<State>(json);
            if (s?.Devices is { Count: > 0 } list)
            {
                foreach (var d in list)
                    _devices.Add(new Device { Mac = d.Mac, Host = d.Host, Name = d.Name, Friendly = d.Friendly, IsTv = d.IsTv });
                _defaultMac = s.DefaultMac;
            }
            else if (System.Text.Json.JsonSerializer.Deserialize<LegacyState>(json) is { } l && (l.Mac is not null || l.Host is not null))
            {
                _devices.Add(new Device { Mac = Normalize(l.Mac), Host = l.Host ?? "", IsTv = true }); // migrate v1
            }
        }
        catch { /* corrupt/missing — discovery rebuilds it */ }
    }

    private void Save()
    {
        try
        {
            List<PersistDevice> snap;
            lock (_lock) snap = _devices.Select(d => new PersistDevice(d.Mac, d.Host, d.Name, d.Friendly, d.IsTv)).ToList();
            File.WriteAllText(StatePath, System.Text.Json.JsonSerializer.Serialize(new State(snap, _defaultMac)));
        }
        catch { /* best-effort */ }
    }

    // ---------------- public control surface (each routed to a chosen device) ----------------

    public async Task<bool> KeyAsync(string key, string? target = null, CancellationToken ct = default)
    {
        var dev = await ResolveAsync(target, ct);
        if (dev is null || dev.Host.Length == 0) return false;
        try { return (await _http.PostAsync($"{dev.Host}/keypress/{Uri.EscapeDataString(key)}", null, ct)).IsSuccessStatusCode; }
        catch { return false; }
    }

    public async Task<IReadOnlyList<(string Name, string Id)>> AppsAsync(string? target = null, CancellationToken ct = default)
    {
        var dev = await ResolveAsync(target, ct);
        if (dev is null || dev.Host.Length == 0) return [];
        try
        {
            var xml = await _http.GetStringAsync($"{dev.Host}/query/apps", ct);
            return XDocument.Parse(xml).Descendants("app")
                .Select(a => (Name: a.Value.Trim(), Id: a.Attribute("id")?.Value ?? ""))
                .Where(a => a.Id.Length > 0).ToList();
        }
        catch { return []; }
    }

    public async Task<bool> LaunchAsync(string appId, string? target = null, CancellationToken ct = default)
    {
        var dev = await ResolveAsync(target, ct);
        if (dev is null || dev.Host.Length == 0) return false;
        try { return (await _http.PostAsync($"{dev.Host}/launch/{Uri.EscapeDataString(appId)}", null, ct)).IsSuccessStatusCode; }
        catch { return false; }
    }

    public async Task<bool> WakeAsync(string? target = null, CancellationToken ct = default)
    {
        var dev = await ResolveAsync(target, ct);
        if (dev is null || Normalize(dev.Mac) is not { } hex) return false;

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

    public async Task<IReadOnlyList<RokuDeviceInfo>> DevicesAsync(bool rediscover = false, CancellationToken ct = default)
    {
        await EnsureDiscoveredAsync(rediscover, ct);
        lock (_lock)
            return _devices.Select(d => new RokuDeviceInfo(d.Label, d.IsTv, DateTime.UtcNow - d.SeenUtc < CacheTtl)).ToList();
    }

    public async Task<string?> RenameAsync(string target, string newName, CancellationToken ct = default)
    {
        await EnsureDiscoveredAsync(false, ct);
        Device? dev;
        lock (_lock) dev = MatchByName(target);
        if (dev is null) return null;
        lock (_lock) { dev.Name = newName.Trim(); _defaultMac ??= dev.Mac; } // first named device becomes the default "the TV"
        Save();
        return dev.Label;
    }

    /// <summary>Discover + remember every Roku's MAC (for Wake-on-LAN) and room. Safe to call at startup.</summary>
    public async Task<bool> LearnAsync(CancellationToken ct = default)
    {
        await EnsureDiscoveredAsync(true, ct);
        lock (_lock) return _devices.Any(d => d.Mac is not null);
    }

    // ---------------- resolution ----------------

    // Pick the device a command targets. A name → fuzzy-match by room/friendly name; no name → the default,
    // else the only device, else the only TV; otherwise null (ambiguous — the tool asks which).
    private async Task<Device?> ResolveAsync(string? target, CancellationToken ct)
    {
        await EnsureDiscoveredAsync(false, ct);
        lock (_lock)
        {
            if (!string.IsNullOrWhiteSpace(target)) return MatchByName(target!);
            if (_defaultMac is not null && _devices.FirstOrDefault(d => d.Mac == _defaultMac) is { } def) return def;
            if (_devices.Count == 1) return _devices[0];
            var tvs = _devices.Where(d => d.IsTv).ToList();
            return tvs.Count == 1 ? tvs[0] : null;
        }
    }

    // Caller holds _lock. Matches "living room", "bedroom", "onn", model words against room + friendly names.
    private Device? MatchByName(string target)
    {
        var t = Regex.Replace(target.Trim().ToLowerInvariant(), @"\b(tv|the|roku)\b", "").Trim();
        if (t.Length == 0) return _devices.FirstOrDefault(d => d.IsTv) ?? _devices.FirstOrDefault();
        return _devices.FirstOrDefault(d => NameMatches(d.Name, d.Friendly, t) && d.Name is not null && d.Name.Equals(t, StringComparison.OrdinalIgnoreCase))
            ?? _devices.FirstOrDefault(d => NameMatches(d.Name, d.Friendly, t));
    }

    /// <summary>Does a device's room name or friendly name match what was asked? (Pure — unit-tested.)</summary>
    internal static bool NameMatches(string? name, string? friendly, string target)
    {
        var t = Regex.Replace((target ?? "").Trim().ToLowerInvariant(), @"\b(tv|the|roku)\b", "").Trim();
        if (t.Length == 0) return false;
        bool Has(string? s) => !string.IsNullOrWhiteSpace(s) && s!.ToLowerInvariant().Contains(t);
        return Has(name) || Has(friendly);
    }

    private async Task EnsureDiscoveredAsync(bool force, CancellationToken ct)
    {
        bool need;
        lock (_lock) need = force || _devices.All(d => d.Host.Length == 0) || DateTime.UtcNow - _discoveredUtc > CacheTtl;
        if (need) await DiscoverAllAsync(ct);
    }

    // ---------------- discovery ----------------

    private const string SsdpQuery =
        "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nST: roku:ecp\r\nMX: 2\r\n\r\n";

    private async Task DiscoverAllAsync(CancellationToken ct)
    {
        var endpoints = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var local in LocalIPv4())
            foreach (var u in await SsdpCollectAsync(local, ct)) endpoints.Add(u);
        foreach (var u in await SsdpCollectAsync(null, ct)) endpoints.Add(u);
        if (endpoints.Count == 0) // multicast dropped — fall back to a direct HTTP scan of each /24
            foreach (var local in LocalIPv4())
                foreach (var u in await ScanSubnetAsync(local, ct)) endpoints.Add(u);

        foreach (var ep in endpoints)
        {
            try
            {
                var d = XDocument.Parse(await _http.GetStringAsync($"{ep}/query/device-info", ct)).Root;
                var mac = Normalize(d?.Element("wifi-mac")?.Value ?? d?.Element("ethernet-mac")?.Value);
                var friendly = FirstNonEmpty(d?.Element("user-device-name")?.Value, d?.Element("friendly-device-name")?.Value, d?.Element("model-name")?.Value);
                var isTv = string.Equals(d?.Element("is-tv")?.Value, "true", StringComparison.OrdinalIgnoreCase);
                Upsert(mac, ep, friendly, isTv);
            }
            catch { /* endpoint went away between SSDP and query */ }
        }
        _discoveredUtc = DateTime.UtcNow;
        Save();
    }

    private void Upsert(string? mac, string host, string? friendly, bool isTv)
    {
        lock (_lock)
        {
            var dev = (mac is not null ? _devices.FirstOrDefault(d => d.Mac == mac) : null)
                   ?? _devices.FirstOrDefault(d => d.Host.Equals(host, StringComparison.OrdinalIgnoreCase));
            if (dev is null) { dev = new Device(); _devices.Add(dev); }
            if (mac is not null) dev.Mac = mac;
            dev.Host = host;
            if (!string.IsNullOrWhiteSpace(friendly)) dev.Friendly = friendly;
            dev.IsTv |= isTv;
            dev.SeenUtc = DateTime.UtcNow;
        }
    }

    // Collect ALL Roku ECP endpoints that answer SSDP on this interface within the window (not just the first).
    private static async Task<List<string>> SsdpCollectAsync(IPAddress? local, CancellationToken ct)
    {
        var urls = new List<string>();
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
                var m = Regex.Match(Encoding.ASCII.GetString(res.Buffer), @"LOCATION:\s*(http://[^\s/]+)", RegexOptions.IgnoreCase);
                if (m.Success) { var u = m.Groups[1].Value.TrimEnd('/'); if (!urls.Contains(u)) urls.Add(u); }
            }
        }
        catch { /* interface can't multicast — the /24 scan covers it */ }
        return urls;
    }

    // Direct HTTP fallback: probe every host on this /24 for a Roku ECP endpoint. Collects all that answer.
    private async Task<List<string>> ScanSubnetAsync(IPAddress local, CancellationToken ct)
    {
        var hits = new List<string>();
        var b = local.GetAddressBytes();
        if (b.Length != 4) return hits;
        var prefix = $"{b[0]}.{b[1]}.{b[2]}.";
        using var probe = new HttpClient { Timeout = TimeSpan.FromMilliseconds(700) };
        using var gate = new SemaphoreSlim(40);
        var found = new System.Collections.Concurrent.ConcurrentBag<string>();
        await Task.WhenAll(Enumerable.Range(1, 254).Select(async i =>
        {
            var ip = prefix + i;
            await gate.WaitAsync(ct);
            try
            {
                var xml = await probe.GetStringAsync($"http://{ip}:8060/query/device-info", ct);
                if (xml.Contains("roku", StringComparison.OrdinalIgnoreCase) || xml.Contains("<is-tv>true", StringComparison.OrdinalIgnoreCase))
                    found.Add($"http://{ip}:8060");
            }
            catch { /* not a Roku */ }
            finally { gate.Release(); }
        }));
        hits.AddRange(found);
        return hits;
    }

    // ---------------- helpers ----------------

    private static string? FirstNonEmpty(params string?[] xs) => xs.FirstOrDefault(s => !string.IsNullOrWhiteSpace(s))?.Trim();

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

    private static string? Normalize(string? mac) =>
        string.IsNullOrWhiteSpace(mac) ? null
        : new string(mac.Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant() is { Length: 12 } h ? h : null;
}
