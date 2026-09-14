using System.Text.Json;
using Aegis.Core.Household;
using Aegis.Core.Memory;
using Xunit;

namespace Aegis.Tests;

public class AnnaTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"aegis-anna-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;
    private readonly AnnaHomeTool _home;
    private readonly AnnaUpdateTool _update;

    public AnnaTests()
    {
        _memory = new MemoryStore(_path);
        _home = new AnnaHomeTool(_memory);
        _update = new AnnaUpdateTool(_memory);
    }

    private static JsonElement J(string s) => JsonDocument.Parse(s).RootElement;

    [Fact]
    public async Task Arrival_greets_warmly_and_prompts_shutdown()
    {
        var r = await _home.ExecuteAsync(J("{}"));
        Assert.Contains("Miss Anna", r);
        Assert.Contains("shut the PC down", r);
    }

    [Fact]
    public async Task Queued_message_delivered_once_then_cleared()
    {
        await _update.ExecuteAsync(J("""{ "action":"queue_message", "text":"pick up milk" }"""));
        var first = await _home.ExecuteAsync(J("{}"));
        Assert.Contains("pick up milk", first);

        var second = await _home.ExecuteAsync(J("{}"));
        Assert.DoesNotContain("pick up milk", second); // delivered once, then cleared
    }

    [Fact]
    public async Task Medicine_set_warns_it_is_a_supplement_and_is_delivered_on_arrival()
    {
        var saved = await _update.ExecuteAsync(J("""{ "action":"set_medicine", "text":"take your evening pills" }"""));
        Assert.Contains("phone", saved, StringComparison.OrdinalIgnoreCase); // honest "not a guaranteed alarm" note

        var arrival = await _home.ExecuteAsync(J("{}"));
        Assert.Contains("take your evening pills", arrival);
    }

    [Fact]
    public async Task Work_schedule_reports_tomorrow_correctly()
    {
        await _update.ExecuteAsync(J("""{ "action":"works", "day":"tomorrow" }"""));
        Assert.Contains("work tomorrow", await _home.ExecuteAsync(J("{}")));

        await _update.ExecuteAsync(J("""{ "action":"off", "day":"tomorrow" }"""));
        Assert.Contains("No work", await _home.ExecuteAsync(J("{}")));
    }

    [Fact]
    public async Task Status_reads_back_profile()
    {
        await _update.ExecuteAsync(J("""{ "action":"set_medicine", "text":"evening pills" }"""));
        await _update.ExecuteAsync(J("""{ "action":"works", "day":"Monday" }"""));
        var s = await _update.ExecuteAsync(J("""{ "action":"status" }"""));
        Assert.Contains("Monday", s);
        Assert.Contains("evening pills", s);
    }

    [Fact]
    public async Task Profile_persists_across_reopen()
    {
        await _update.ExecuteAsync(J("""{ "action":"set_medicine", "text":"nightly meds" }"""));
        await _update.ExecuteAsync(J("""{ "action":"queue_message", "text":"call your mom" }"""));

        using var reopened = new MemoryStore(_path);
        Assert.Equal("nightly meds", reopened.GetAnnaValue(Anna.MedicineKey));
        Assert.Contains("call your mom", reopened.GetAnnaMessages());
    }

    public void Dispose() { _memory.Dispose(); try { File.Delete(_path); } catch { } }
}
