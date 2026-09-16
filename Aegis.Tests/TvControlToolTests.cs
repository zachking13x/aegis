using System.Text.Json;
using Aegis.Core.Roku;
using Aegis.Core.Tools;
using Xunit;

#pragma warning disable xUnit1031

namespace Aegis.Tests;

/// <summary>control_tv maps spoken actions to the right Roku ECP keys, repeats volume presses, and launches a
/// channel by fuzzy name — all against a fake Roku so no network is touched.</summary>
public class TvControlToolTests
{
    private sealed class FakeRoku : IRokuControl
    {
        public List<string> Keys { get; } = new();
        public string? Launched { get; private set; }
        public bool Reachable { get; init; } = true;
        public bool Woke { get; private set; }
        public Task<bool> WakeAsync(CancellationToken ct = default) { Woke = true; return Task.FromResult(true); }
        public Task<bool> KeyAsync(string key, CancellationToken ct = default) { if (Reachable) Keys.Add(key); return Task.FromResult(Reachable); }
        public Task<IReadOnlyList<(string Name, string Id)>> AppsAsync(CancellationToken ct = default) =>
            Task.FromResult<IReadOnlyList<(string, string)>>(new[] { ("Netflix", "12"), ("YouTube", "837"), ("Hulu", "2285") });
        public Task<bool> LaunchAsync(string appId, CancellationToken ct = default) { Launched = appId; return Task.FromResult(Reachable); }
    }

    private static JsonElement In(object o) => JsonSerializer.SerializeToElement(o);

    [Fact]
    public async Task Power_on_sends_wake_on_lan_and_the_PowerOn_key()
    {
        var roku = new FakeRoku();
        var reply = await new TvControlTool(roku).ExecuteAsync(In(new { action = "power_on" }));
        Assert.True(roku.Woke);                       // Wake-on-LAN fired (covers a deep-asleep TV)
        Assert.Equal(new[] { "PowerOn" }, roku.Keys);
        Assert.Contains("on", reply, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Volume_up_repeats_the_default_three_presses()
    {
        var roku = new FakeRoku();
        await new TvControlTool(roku).ExecuteAsync(In(new { action = "volume_up" }));
        Assert.Equal(3, roku.Keys.Count);
        Assert.All(roku.Keys, k => Assert.Equal("VolumeUp", k));
    }

    [Fact]
    public async Task Amount_overrides_the_press_count()
    {
        var roku = new FakeRoku();
        await new TvControlTool(roku).ExecuteAsync(In(new { action = "volume_down", amount = 5 }));
        Assert.Equal(5, roku.Keys.Count);
    }

    [Fact]
    public async Task Launch_matches_a_channel_by_fuzzy_name()
    {
        var roku = new FakeRoku();
        var reply = await new TvControlTool(roku).ExecuteAsync(In(new { action = "launch", app = "netflix" }));
        Assert.Equal("12", roku.Launched);
        Assert.Contains("Netflix", reply);
    }

    [Fact]
    public async Task An_unreachable_TV_reports_gracefully()
    {
        // A non-power action can't fall back to Wake-on-LAN, so it reports the reachability problem.
        var roku = new FakeRoku { Reachable = false };
        var reply = await new TvControlTool(roku).ExecuteAsync(In(new { action = "home" }));
        Assert.Contains("couldn't reach the TV", reply);
    }
}
