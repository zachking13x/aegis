using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace Aegis.Core.Browser;

/// <summary>
/// TASK-19: named-pipe server side of the Chrome bridge. Chrome launches
/// Aegis.BrowserHost (stdio, Chrome's length-prefixed JSON framing); the host
/// connects to this pipe using the SAME framing — uint32 little-endian length,
/// then JSON. Getting the framing wrong = silent disconnect.
/// </summary>
public sealed class BrowserBridge : IDisposable
{
    public const string PipeName = "aegis-browser";

    private readonly CancellationTokenSource _lifetime = new();
    private readonly SemaphoreSlim _requestLock = new(1, 1);
    private NamedPipeServerStream? _pipe;
    private int _nextId;

    public bool IsConnected => _pipe?.IsConnected == true;

    public void Start() => _ = Task.Run(AcceptLoopAsync);

    // Create the pipe with a DACL that grants ONLY the current user — not "Everyone".
    private static NamedPipeServerStream CreateRestrictedPipe()
    {
        var security = new PipeSecurity();
        using var me = WindowsIdentity.GetCurrent();
        security.AddAccessRule(new PipeAccessRule(me.User!, PipeAccessRights.FullControl, AccessControlType.Allow));
        return NamedPipeServerStreamAcl.Create(
            PipeName, PipeDirection.InOut, maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous,
            inBufferSize: 0, outBufferSize: 0, pipeSecurity: security);
    }

    private async Task AcceptLoopAsync()
    {
        while (!_lifetime.IsCancellationRequested)
        {
            try
            {
                // SEC hardening: restrict the pipe to THIS Windows user only, so no other local account /
                // sandboxed process can connect and feed Marvin forged browser responses. The Chrome native
                // host runs as the same user, so it's unaffected.
                var pipe = CreateRestrictedPipe();
                await pipe.WaitForConnectionAsync(_lifetime.Token);
                _pipe = pipe;
                // Park until the host disconnects (detected on next failed request),
                // then accept again. Single host at a time.
                while (pipe.IsConnected && !_lifetime.IsCancellationRequested)
                    await Task.Delay(1000, _lifetime.Token);
                pipe.Dispose();
                if (ReferenceEquals(_pipe, pipe)) _pipe = null;
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
                await Task.Delay(1000);
            }
        }
    }

    /// <summary>Send a command to the extension; returns the JSON response or null when offline.</summary>
    public async Task<JsonElement?> RequestAsync(object command, TimeSpan timeout)
    {
        var pipe = _pipe;
        if (pipe is null || !pipe.IsConnected) return null;

        await _requestLock.WaitAsync();
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
            cts.CancelAfter(timeout);

            var id = Interlocked.Increment(ref _nextId);
            var payload = JsonSerializer.SerializeToElement(command);
            var withId = new Dictionary<string, object?> { ["id"] = id };
            foreach (var prop in payload.EnumerateObject()) withId[prop.Name] = prop.Value;

            await WriteFramedAsync(pipe, JsonSerializer.SerializeToUtf8Bytes(withId), cts.Token);

            // Responses are serialized by the request lock, so the next frame is ours.
            var response = await ReadFramedAsync(pipe, cts.Token);
            return JsonDocument.Parse(response).RootElement.Clone();
        }
        catch
        {
            return null; // offline/timeout — tools degrade gracefully
        }
        finally
        {
            _requestLock.Release();
        }
    }

    public static async Task WriteFramedAsync(Stream stream, byte[] json, CancellationToken ct)
    {
        var header = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)json.Length);
        await stream.WriteAsync(header, ct);
        await stream.WriteAsync(json, ct);
        await stream.FlushAsync(ct);
    }

    public static async Task<byte[]> ReadFramedAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[4];
        await ReadExactAsync(stream, header, ct);
        var length = BinaryPrimitives.ReadUInt32LittleEndian(header);
        if (length > 4 * 1024 * 1024) throw new InvalidDataException($"Frame too large: {length}");
        var body = new byte[length];
        await ReadExactAsync(stream, body, ct);
        return body;
    }

    private static async Task ReadExactAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(offset), ct);
            if (read == 0) throw new EndOfStreamException();
            offset += read;
        }
    }

    public void Dispose()
    {
        _lifetime.Cancel();
        _pipe?.Dispose();
    }
}
