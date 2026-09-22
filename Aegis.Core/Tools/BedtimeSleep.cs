using System.Text.Json;

namespace Aegis.Core.Tools;

/// <summary>
/// The auto-sleep step of the "I'm going to bed" flow: after the bedroom TV is on, put the PC to sleep on a
/// short, VOICE-CANCELLABLE countdown ("sleeping in 15 seconds — say cancel"). The 15-second window IS the
/// confirmation — this is scoped ONLY to the bedtime flow (reached only when Zach says the bedtime phrase and
/// the brain runs goodnight_sleep at the end), it's reversible (just wake the PC), and it changes nothing about
/// how any other action is gated. The actual sleep is an App-provided callback so the raw syscall stays in the
/// trusted host (out of Core), never model-content.
/// </summary>
public sealed class BedtimeSleep(Func<Task> sleepPc)
{
    private CancellationTokenSource? _cts;
    private readonly object _lock = new();

    /// <summary>True while a sleep countdown is running (something for "cancel" to stop).</summary>
    public bool Pending { get { lock (_lock) return _cts is { IsCancellationRequested: false }; } }

    /// <summary>Start (or restart) the countdown. After <paramref name="seconds"/> with no cancel, sleeps.</summary>
    public void Start(int seconds)
    {
        var s = Math.Clamp(seconds, 3, 120);
        CancellationTokenSource cts;
        lock (_lock)
        {
            _cts?.Cancel();
            _cts = cts = new CancellationTokenSource();
        }
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(s), cts.Token); }
            catch (OperationCanceledException) { return; } // cancelled — stay awake
            lock (_lock) { if (_cts != cts || cts.IsCancellationRequested) return; _cts = null; }
            try { await sleepPc(); } catch { /* best-effort */ }
        });
    }

    /// <summary>Cancel a pending sleep. Returns true if one was actually pending.</summary>
    public bool Cancel()
    {
        lock (_lock)
        {
            var was = _cts is { IsCancellationRequested: false };
            _cts?.Cancel();
            _cts = null;
            return was;
        }
    }
}

/// <summary>
/// Ends the bedtime flow by putting the PC to sleep on a cancellable countdown. The brain calls this LAST —
/// after it has turned on the bedroom TV and launched the streaming service the user chose.
/// </summary>
public sealed class GoodnightTool(BedtimeSleep bedtime) : ITool
{
    public string Name => "goodnight_sleep";

    public string Description =>
        "Put the PC to sleep at the END of the 'I'm going to bed' / 'going to lay down' flow — call this ONLY " +
        "after you've turned the bedroom TV on and launched the streaming service the user picked. It starts a " +
        "15-second countdown the user can stop by saying 'cancel', then sleeps the PC (reversible). Optional " +
        "'seconds' overrides the default. Do NOT use this as a general 'sleep the PC' command — that's " +
        "power_action; this is only the bedtime auto-sleep.";

    public object InputSchema => new
    {
        type = "object",
        properties = new
        {
            seconds = new { type = "integer", description = "Countdown before sleeping (default 15)." },
        },
    };

    public Task<string> ExecuteAsync(JsonElement input)
    {
        var seconds = input.TryGetProperty("seconds", out var s) && s.TryGetInt32(out var n) ? n : 15;
        bedtime.Start(seconds);
        return Task.FromResult($"Sleeping the PC in {Math.Clamp(seconds, 3, 120)} seconds — say \"cancel\" if you need to stay up. Goodnight.");
    }
}
