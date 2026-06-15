using Aegis.Core.Voice;

namespace Aegis.Tests;

public class SwitchableTtsTests
{
    /// <summary>Test double — lets the test raise the engine's events.</summary>
    private sealed class FakeTts : ITtsEngine, IDisposable
    {
        public int SpeakCalls;
        public bool Disposed;
        public event Action? SpeakingStarted;
        public event Action<float>? Amplitude;

        public Task SpeakAsync(IAsyncEnumerable<string> sentences, CancellationToken ct)
        { SpeakCalls++; return Task.CompletedTask; }

        public void RaiseStarted() => SpeakingStarted?.Invoke();
        public void RaiseAmplitude(float a) => Amplitude?.Invoke(a);
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public async Task Forwards_events_and_delegates_speak_to_active_engine()
    {
        var a = new FakeTts();
        var sw = new SwitchableTts(a);
        var started = 0;
        float lastAmp = 0;
        sw.SpeakingStarted += () => started++;
        sw.Amplitude += v => lastAmp = v;

        a.RaiseStarted();
        a.RaiseAmplitude(0.7f);
        await sw.SpeakAsync(Empty(), default);

        Assert.Equal(1, started);
        Assert.Equal(0.7f, lastAmp);
        Assert.Equal(1, a.SpeakCalls);
        Assert.Equal("Windows", sw.ActiveName);
    }

    [Fact]
    public void Swapping_unhooks_the_old_engine_and_disposes_it()
    {
        var a = new FakeTts();
        var b = new FakeTts();
        var sw = new SwitchableTts(a);
        var started = 0;
        sw.SpeakingStarted += () => started++;

        sw.Use(b);

        a.RaiseStarted();         // old engine — must NOT forward anymore
        Assert.Equal(0, started);
        b.RaiseStarted();         // new engine — forwards
        Assert.Equal(1, started);
        Assert.True(a.Disposed);  // replaced engine is disposed
    }

    [Fact]
    public void ActiveName_reflects_elevenlabs_when_swapped_in()
    {
        var sw = new SwitchableTts(new FakeTts());
        sw.Use(new ElevenLabsTts("key", "voice")); // construct only — no network until SpeakAsync
        Assert.Equal("ElevenLabs", sw.ActiveName);
    }

    private static async IAsyncEnumerable<string> Empty()
    {
        await Task.CompletedTask;
        yield break;
    }
}
