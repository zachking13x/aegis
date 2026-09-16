using Aegis.Core.Screen;
using Xunit;

namespace Aegis.Tests;

/// <summary>
/// "Watch it work": the screen session emits a live activity line for each phase so the status overlay can
/// show the autonomous task progressing in real time. Covers the start emit, Report forwarding, and that End
/// only announces "done" when a task was actually running (so ordinary turns don't spam the feed).
/// </summary>
public class ScreenActivityTests
{
    [Fact]
    public void Begin_emits_a_start_activity()
    {
        var s = new ScreenSession();
        var got = new List<ScreenSession.ScreenActivity>();
        s.Activity += got.Add;
        s.Begin("fill the form", 5);
        Assert.Contains(got, e => e.Kind == "start" && e.Text.Contains("fill the form"));
        Assert.Equal(5, s.StepsRemaining);
    }

    [Fact]
    public void Report_forwards_kind_text_and_steps_remaining()
    {
        var s = new ScreenSession();
        s.Begin("goal", 3);
        s.TryConsumeStep("first"); // 3 → 2
        var got = new List<ScreenSession.ScreenActivity>();
        s.Activity += got.Add;
        s.Report("act", "Clicked Submit");
        var a = Assert.Single(got);
        Assert.Equal("act", a.Kind);
        Assert.Equal("Clicked Submit", a.Text);
        Assert.Equal(2, a.StepsRemaining);
    }

    [Fact]
    public void End_announces_done_only_when_a_task_was_active()
    {
        var s = new ScreenSession();
        var got = new List<ScreenSession.ScreenActivity>();
        s.Activity += got.Add;

        s.End(); // nothing was running → no "done" (ordinary turns call End harmlessly)
        Assert.DoesNotContain(got, e => e.Kind == "done");

        s.Begin("g", 2);
        got.Clear();
        s.End(); // a task was running → announce done so the watch banner clears
        Assert.Contains(got, e => e.Kind == "done");
    }
}
