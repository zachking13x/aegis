using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Aegis.Core.Audio;

/// <summary>
/// Single shared mic source: WasapiCapture resampled to 16kHz mono float (R3),
/// fanned out as frames + an RMS level. Device is selected by ID — never index 0
/// (TASK-30: headset vs desk mic).
/// </summary>
public sealed class MicCapture : IDisposable
{
    public event Action<float[]>? FrameAvailable; // 16kHz mono float chunks
    public event Action<float>? Level;            // RMS 0..1

    private readonly object _lock = new();
    private WasapiCapture? _capture;
    private Resampler.Streaming? _resampler;
    private string? _deviceId;
    private Timer? _watchdog;
    private volatile bool _wanted;            // a caller asked for the mic (Start) and hasn't released it (Stop)
    private long _lastDataTicks;              // Environment.TickCount64 of the last non-empty buffer
    private long _lastSoundTicks;             // ...of the last buffer that wasn't pure digital silence
    private int _reopening;                   // 1 while a reopen is in flight — reopens never overlap
    private long _nextReopenTicks;            // backoff gate: no reopen before this
    private int _backoffMs = MinBackoffMs;
    private bool _silent;                     // currently in a dead/silent spell (for transition logging)
    private const int MinBackoffMs = 3000, MaxBackoffMs = 30000;
    private const int NoDataMs = 5000;        // no buffers at all for this long = stream stopped
    private const int ZerosMs = 3000;         // only exact zeros for this long = zombie stream (e.g. a wireless
                                              // mic switched off/on: endpoint stays "OK" but feeds silence)

    public bool IsRunning { get; private set; }

    /// <summary>Times the capture was reopened after dying (sleep/resume, device drop) — for diagnostics.</summary>
    public int Restarts { get; private set; }

    public static IReadOnlyList<(string Id, string Name)> ListDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        return enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
            .Select(d => (d.ID, d.FriendlyName))
            .ToList();
    }

    public void SetDevice(string? deviceId)
    {
        var wasWanted = _wanted;
        Stop();
        _deviceId = deviceId;
        if (wasWanted) Start();
    }

    public void Start()
    {
        lock (_lock)
        {
            _wanted = true;
            if (IsRunning) return;
            // A WASAPI stream dies silently across sleep/resume or a device drop: the stream stops, but nothing
            // noticed, so IsRunning stayed true and the wake word went deaf until a restart. RecordingStopped
            // catches the clean case; this watchdog catches a stream that just stops delivering, and keeps
            // retrying while the device is still away. Started before opening so a failed open is retried too.
            _watchdog ??= new Timer(_ => CheckAlive(), null, 1000, 1000);

            using var enumerator = new MMDeviceEnumerator();
            MMDevice device;
            try
            {
                device = _deviceId is not null
                    ? enumerator.GetDevice(_deviceId)
                    : enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            }
            catch
            {
                // Selected device unplugged — fall back to the default comms device.
                device = enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            }

            try
            {
                _capture = new WasapiCapture(device);
                _resampler = new Resampler.Streaming(_capture.WaveFormat);
                _capture.DataAvailable += OnDataAvailable;
                _capture.RecordingStopped += OnRecordingStopped;
                _capture.StartRecording();
            }
            catch
            {
                TearDown(); // don't leave a half-open capture behind; the watchdog retries
                throw;
            }
            IsRunning = true;
            var now = Environment.TickCount64;
            Interlocked.Exchange(ref _lastDataTicks, now);
            Interlocked.Exchange(ref _lastSoundTicks, now);   // grace period before judging the new stream
        }
    }

    private void OnRecordingStopped(object? sender, StoppedEventArgs e)
    {
        // Our own Stop() unsubscribes first, so reaching here while wanted means the stream died under us. Don't
        // reopen inline (this can run on the capture thread, and disposing the capture joins it — deadlock); mark
        // the stream stale and let the 1 s watchdog reopen it, serialized and backed off.
        if (_wanted) Interlocked.Exchange(ref _lastDataTicks, 0);
    }

    private void CheckAlive()
    {
        if (!_wanted) return;
        var now = Environment.TickCount64;
        var noData = now - Interlocked.Read(ref _lastDataTicks) > NoDataMs;
        var zeros = now - Interlocked.Read(ref _lastSoundTicks) > ZerosMs;
        if (IsRunning && !noData && !zeros) return;
        if (now < Interlocked.Read(ref _nextReopenTicks)) return;
        Reopen(!IsRunning ? "not running" : noData ? "stream stopped delivering" : "only digital silence (mic off?)");
    }

    private void Reopen(string why)
    {
        if (Interlocked.Exchange(ref _reopening, 1) == 1) return;   // never overlap (the old thrash: #1-#4 in 1 s)
        try
        {
            lock (_lock)
            {
                if (!_wanted) return;
                TearDown();
                IsRunning = false;
            }
            if (!_silent) Activation.WakeDiag.Log($"mic dead: {why} — reopening");
            _silent = true;
            Start();
            Restarts++;
        }
        catch (Exception ex) { Activation.WakeDiag.Log($"mic reopen failed ({ex.Message}); retrying in {_backoffMs / 1000} s"); }
        finally
        {
            // Back off while it stays dead (a mic that's switched off would otherwise be reopened every second);
            // OnDataAvailable resets this the moment real sound comes back.
            Interlocked.Exchange(ref _nextReopenTicks, Environment.TickCount64 + _backoffMs);
            _backoffMs = Math.Min(_backoffMs * 2, MaxBackoffMs);
            Interlocked.Exchange(ref _reopening, 0);
        }
    }

    private void TearDown()
    {
        if (_capture is null) return;
        _capture.DataAvailable -= OnDataAvailable;
        _capture.RecordingStopped -= OnRecordingStopped;
        try { _capture.StopRecording(); } catch { }
        _capture.Dispose();
        _capture = null;
        _resampler = null;
    }

    public void Stop()
    {
        lock (_lock)
        {
            _wanted = false;
            if (!IsRunning) return;
            IsRunning = false;
            TearDown();
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        var resampler = _resampler;
        if (resampler is null || e.BytesRecorded == 0) return;
        Interlocked.Exchange(ref _lastDataTicks, Environment.TickCount64);

        resampler.AddBytes(e.Buffer, e.BytesRecorded);
        var buffer = new float[3200]; // 200ms at 16kHz
        int read;
        while ((read = resampler.ReadAvailable(buffer)) > 0)
        {
            var frame = buffer[..read];
            FrameAvailable?.Invoke(frame);

            double sum = 0;
            foreach (var s in frame) sum += s * s;
            Level?.Invoke((float)Math.Sqrt(sum / read));

            // A live mic always has a noise floor; exact zeros mean the source is gone even though the stream runs.
            if (sum > 0)
            {
                Interlocked.Exchange(ref _lastSoundTicks, Environment.TickCount64);
                if (_silent)
                {
                    _silent = false;
                    _backoffMs = MinBackoffMs;
                    Activation.WakeDiag.Log($"mic audio back (after {Restarts} reopen{(Restarts == 1 ? "" : "s")})");
                }
            }

            if (read < buffer.Length) break;
        }
    }

    public void Dispose()
    {
        _watchdog?.Dispose();
        _watchdog = null;
        Stop();
    }
}
