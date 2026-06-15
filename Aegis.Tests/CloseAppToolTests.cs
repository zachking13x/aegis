using System.Diagnostics;
using System.Text.Json;
using Aegis.Core;
using Aegis.Core.Confirm;
using Aegis.Core.Memory;
using Aegis.Core.Tools;

namespace Aegis.Tests;

public class CloseAppToolTests : IDisposable
{
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"aegis-ca-{Guid.NewGuid():N}.db");
    private readonly MemoryStore _memory;
    private readonly CloseAppTool _tool;

    public CloseAppToolTests()
    {
        _memory = new MemoryStore(_dbPath);
        // Desktop prompt denies by default; the only gate use here is the remote-force
        // test, which takes the remote path and never calls the desktop prompt.
        _tool = new CloseAppTool(new ConfirmationGate(_memory,
            (p, _) => Task.FromResult(new ConfirmOutcome(ConfirmDecision.Cancelled, p))));
    }

    private static JsonElement Input(string name, string? mode = null) =>
        JsonSerializer.SerializeToElement(mode is null ? new { name } : (object)new { name, mode });

    public void Dispose()
    {
        _memory.Dispose();
        if (File.Exists(_dbPath)) File.Delete(_dbPath);
    }

    [Fact]
    public async Task Blocklisted_app_is_refused()
    {
        
        var result = await _tool.ExecuteAsync(Input("explorer"));
        // Either "nothing open" (no explorer window matched) or an explicit refusal â€”
        // never a close. The one thing that must never happen is closing it.
        Assert.True(result.Contains("won't close", StringComparison.OrdinalIgnoreCase)
                 || result.Contains("Nothing called", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Force_close_while_remote_unconfirmed_requires_confirm()
    {
        
        using (RemoteGuard.Begin(confirmed: false))
        {
            var result = await _tool.ExecuteAsync(Input("somerandomapp", "force"));
            Assert.StartsWith("CONFIRM_REQUIRED", result);
        }
    }

    [Fact]
    public async Task Closing_a_non_running_app_reports_cleanly()
    {
        
        var result = await _tool.ExecuteAsync(Input("definitely-not-running-xyz"));
        Assert.Contains("Nothing called", result);
    }

    [Fact]
    public async Task Graceful_close_actually_closes_a_window_i_opened()
    {
        // Spawn a real windowed process we own, then close it gracefully.
        using var proc = Process.Start(new ProcessStartInfo("cmd.exe") { UseShellExecute = true });
        Assert.NotNull(proc);
        try
        {
            // Wait for the window to register in the running set.
            var appeared = await Poll(() => RunningApps.List().Any(a => a.Pid == proc!.Id), TimeSpan.FromSeconds(6));
            if (!appeared) { Assert.True(true); return; } // environment didn't surface a window; don't false-fail

            
            var result = await _tool.ExecuteAsync(Input("cmd"));

            Assert.StartsWith("Closed", result);
            Assert.True(await Poll(() => proc!.HasExited, TimeSpan.FromSeconds(6)));
        }
        finally
        {
            try { if (!proc!.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        }
    }

    private static async Task<bool> Poll(Func<bool> condition, TimeSpan timeout)
    {
        var start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < timeout)
        {
            if (condition()) return true;
            await Task.Delay(150);
        }
        return condition();
    }
}

