using System.Text.Json;
using Aegis.Core.Roku;
using Aegis.Core.Tools;
using Xunit;

#pragma warning disable xUnit1031

namespace Aegis.Tests;

/// <summary>control_tv maps spoken actions to the right Roku ECP keys, repeats volume presses, launches a
/// channel by fuzzy name, ROUTES to the named TV, and lists/renames devices — all against a fake Roku so no
/// network is touched. Plus the pure room-name matcher.</summary>
public class TvControlToolTests
{
    private sealed class FakeRoku : IRokuControl
    {
        public List<string> Keys { get; } = new();
        public string? Launched { get; private set; }
        public string? LastTarget { get; private set; }
        public bool Reachable { get; init; } = true;
        public bool Woke { get; private set; }
        public List<RokuDeviceInfo> Devices { get; init; } = new() { new("the TV", true, true) };
        public (string Target, string Name)? Renamed { get; private set; }

        public Task<bool> WakeAsync(string? target = null, CancellationToken ct = default) { Woke = true; LastTarget = target; return Task.FromResult(true); }
        public Task<bool> KeyAsync(string key, string? target = null, CancellationToken ct = default) { LastTarget = target; if (Reachable) Keys.Add(key); return Task.FromResult(Reachable); }
        public Task<IReadOnlyList<(string Name, string Id)>> AppsAsync(string? target = null, CancellationToken ct = default) { LastTarget = target; return Task.FromResult<IReadOnlyList<(string, string)>>(new[] { ("Netflix", "12"), ("YouTube", "837"), ("Hulu", "2285") }); }
        public Task<bool> LaunchAsync(string appId, string? target = null, CancellationToken ct = default) { Launched = appId; LastTarget = target; return Task.FromResult(Reachable); }
        public Task<IReadOnlyList<RokuDeviceInfo>> DevicesAsync(bool rediscover = false, CancellationToken ct = default) => Task.FromResult<IReadOnlyList<RokuDeviceInfo>>(Devices);
        public Task<string?> RenameAsync(string target, string newName, CancellationToken ct = default) { Renamed = (target, newName); return Task.FromResult<string?>(newName); }
    }

    private static JsonElement In(object o) => JsonSerializer.SerializeToElement(o);

    [Fact]
    public async Task Power_on_sends_wake_on_lan_and_the_PowerOn_key()
    {
        var roku = new FakeRoku();
        var reply = await new TvControlTool(roku).ExecuteAsync(In(new { action = "power_on" }));
        Assert.True(roku.Woke);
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
    public async Task The_named_TV_is_routed_as_the_target()
    {
        var roku = new FakeRoku();
        await new TvControlTool(roku).ExecuteAsync(In(new { action = "volume_up", tv = "living room" }));
        Assert.Equal("living room", roku.LastTarget);
    }

    [Fact]
    public async Task List_names_the_TVs()
    {
        var roku = new FakeRoku { Devices = { } };
        roku.Devices.Clear();
        roku.Devices.Add(new("living room", true, true));
        roku.Devices.Add(new("bedroom stick", false, true));
        var reply = await new TvControlTool(roku).ExecuteAsync(In(new { action = "list" }));
        Assert.Contains("living room", reply);
        Assert.Contains("bedroom stick", reply);
    }

    [Fact]
    public async Task Rename_assigns_a_room_name()
    {
        var roku = new FakeRoku();
        var reply = await new TvControlTool(roku).ExecuteAsync(In(new { action = "rename", tv = "onn", name = "living room" }));
        Assert.Equal(("onn", "living room"), roku.Renamed);
        Assert.Contains("living room", reply);
    }

    [Fact]
    public async Task An_unreachable_TV_reports_gracefully()
    {
        var roku = new FakeRoku { Reachable = false };
        var reply = await new TvControlTool(roku).ExecuteAsync(In(new { action = "home" }));
        Assert.Contains("couldn't reach", reply, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("living room", null, "living room", true)]   // exact room-name match
    [InlineData("Living Room", null, "living room tv", true)] // case + trailing "tv" ignored
    [InlineData(null, "50\" onn. Roku TV", "onn", true)]      // matches the Roku's own name
    [InlineData("living room", null, "bedroom", false)]       // different room
    [InlineData(null, "Roku Streaming Stick", "living room", false)]
    public void NameMatches_matches_room_or_friendly_name(string? name, string? friendly, string target, bool expected)
        => Assert.Equal(expected, RokuService.NameMatches(name, friendly, target));
}
