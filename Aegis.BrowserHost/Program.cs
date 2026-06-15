using System.Buffers.Binary;
using System.IO.Pipes;

// TASK-19 native messaging host: a tiny bidirectional relay between Chrome (stdio,
// length-prefixed JSON) and AEGIS (named pipe, same framing). Chrome launches this
// process; it connects to AEGIS's "aegis-browser" pipe. If AEGIS isn't running the
// pipe connect fails and we exit — Chrome reports a disconnect and the extension
// degrades. Framing on BOTH sides: uint32 little-endian length, then JSON bytes.
// Kept dependency-free on purpose (no Aegis.Core reference) — it's a relay.

const string PipeName = "aegis-browser";

using var stdin = Console.OpenStandardInput();
using var stdout = Console.OpenStandardOutput();

await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
try
{
    await pipe.ConnectAsync(5000);
}
catch
{
    return; // AEGIS not running — nothing to relay
}

using var shutdown = new CancellationTokenSource();

// AEGIS -> Chrome: frames from the pipe go to the extension's background worker.
var pipeToChrome = Relay(pipe, stdout, shutdown.Token);
// Chrome -> AEGIS: the extension's replies go back to AEGIS.
var chromeToPipe = Relay(stdin, pipe, shutdown.Token);

await Task.WhenAny(pipeToChrome, chromeToPipe);
shutdown.Cancel();

static async Task Relay(Stream from, Stream to, CancellationToken ct)
{
    try
    {
        while (!ct.IsCancellationRequested)
        {
            var frame = await ReadFrame(from, ct);
            if (frame is null) return; // EOF — peer closed
            await WriteFrame(to, frame, ct);
        }
    }
    catch
    {
        // Any I/O error tears down both directions via the WhenAny above.
    }
}

static async Task<byte[]?> ReadFrame(Stream s, CancellationToken ct)
{
    var header = new byte[4];
    if (!await ReadExact(s, header, ct)) return null;
    var length = BinaryPrimitives.ReadUInt32LittleEndian(header);
    if (length == 0 || length > 64 * 1024 * 1024) return null;
    var body = new byte[length];
    return await ReadExact(s, body, ct) ? body : null;
}

static async Task WriteFrame(Stream s, byte[] json, CancellationToken ct)
{
    var header = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)json.Length);
    await s.WriteAsync(header, ct);
    await s.WriteAsync(json, ct);
    await s.FlushAsync(ct);
}

static async Task<bool> ReadExact(Stream s, byte[] buffer, CancellationToken ct)
{
    var offset = 0;
    while (offset < buffer.Length)
    {
        var read = await s.ReadAsync(buffer.AsMemory(offset), ct);
        if (read == 0) return false;
        offset += read;
    }
    return true;
}
