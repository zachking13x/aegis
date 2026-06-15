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

    public bool IsRunning { get; private set; }

    public static IReadOnlyList<(string Id, string Name)> ListDevices()
    {
        using var enumerator = new MMDeviceEnumerator();
        return enumerator.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active)
            .Select(d => (d.ID, d.FriendlyName))
            .ToList();
    }

    public void SetDevice(string? deviceId)
    {
        var wasRunning = IsRunning;
        Stop();
        _deviceId = deviceId;
        if (wasRunning) Start();
    }

    public void Start()
    {
        lock (_lock)
        {
            if (IsRunning) return;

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

            _capture = new WasapiCapture(device);
            _resampler = new Resampler.Streaming(_capture.WaveFormat);
            _capture.DataAvailable += OnDataAvailable;
            _capture.StartRecording();
            IsRunning = true;
        }
    }

    public void Stop()
    {
        lock (_lock)
        {
            if (!IsRunning) return;
            IsRunning = false;
            if (_capture is not null)
            {
                _capture.DataAvailable -= OnDataAvailable;
                _capture.StopRecording();
                _capture.Dispose();
                _capture = null;
            }
            _resampler = null;
        }
    }

    private void OnDataAvailable(object? sender, WaveInEventArgs e)
    {
        var resampler = _resampler;
        if (resampler is null || e.BytesRecorded == 0) return;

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

            if (read < buffer.Length) break;
        }
    }

    public void Dispose() => Stop();
}
