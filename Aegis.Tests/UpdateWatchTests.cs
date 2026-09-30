using Aegis.Core.Tools;
using Aegis.Core.Updates;
using Xunit;

namespace Aegis.Tests;

/// <summary>The update-set signature drives "notify once per distinct set" — it must ignore ordering but change
/// whenever the apps, their versions, or the Windows-update count change.</summary>
public class UpdateWatchTests
{
    private static WingetUpdates.Update U(string name, string id, string avail) => new(name, id, "1.0", avail);

    [Fact]
    public void Signature_is_order_independent()
    {
        var a = U("Discord", "Discord.Discord", "1.1");
        var b = U("Zoom", "Zoom.Zoom", "5.1");
        var r1 = new UpdateWatch.Report(new[] { a, b }, 0);
        var r2 = new UpdateWatch.Report(new[] { b, a }, 0);
        Assert.Equal(r1.Signature, r2.Signature);
    }

    [Fact]
    public void Signature_changes_with_versions_apps_or_windows_count()
    {
        var a = U("Discord", "Discord.Discord", "1.1");
        var b = U("Zoom", "Zoom.Zoom", "5.1");
        var baseline = new UpdateWatch.Report(new[] { a, b }, 0);

        Assert.NotEqual(baseline.Signature, new UpdateWatch.Report(new[] { a, b }, 2).Signature);       // +windows
        Assert.NotEqual(baseline.Signature, new UpdateWatch.Report(new[] { a }, 0).Signature);          // fewer apps
        Assert.NotEqual(baseline.Signature,
            new UpdateWatch.Report(new[] { a, U("Zoom", "Zoom.Zoom", "5.2") }, 0).Signature);           // newer version
    }

    [Fact]
    public void Any_is_true_for_apps_or_windows_updates_only()
    {
        Assert.False(new UpdateWatch.Report([], 0).Any);
        Assert.True(new UpdateWatch.Report([], 3).Any);
        Assert.True(new UpdateWatch.Report(new[] { U("Discord", "Discord.Discord", "1.1") }, 0).Any);
    }
}
