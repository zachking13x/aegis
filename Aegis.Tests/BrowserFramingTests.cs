using System.Text;
using Aegis.Core.Browser;

namespace Aegis.Tests;

/// <summary>
/// TASK-19: Chrome native messaging framing is uint32 LE length + JSON. Getting it
/// wrong = silent disconnect, so pin the round-trip.
/// </summary>
public class BrowserFramingTests
{
    [Fact]
    public async Task Write_then_read_round_trips_json()
    {
        var json = Encoding.UTF8.GetBytes("""{"command":"list_tabs","id":7}""");
        using var stream = new MemoryStream();

        await BrowserBridge.WriteFramedAsync(stream, json, default);
        stream.Position = 0;
        var read = await BrowserBridge.ReadFramedAsync(stream, default);

        Assert.Equal(json, read);
    }

    [Fact]
    public async Task Header_is_little_endian_length()
    {
        var json = Encoding.UTF8.GetBytes("ab"); // 2 bytes
        using var stream = new MemoryStream();
        await BrowserBridge.WriteFramedAsync(stream, json, default);

        var bytes = stream.ToArray();
        Assert.Equal(6, bytes.Length);            // 4 header + 2 body
        Assert.Equal(2, bytes[0]);                // low byte first
        Assert.Equal(0, bytes[1]);
        Assert.Equal(0, bytes[2]);
        Assert.Equal(0, bytes[3]);
    }

    [Fact]
    public async Task Oversized_frame_is_rejected()
    {
        using var stream = new MemoryStream();
        // Claim a 100MB frame (over the 64MB cap) with no body.
        stream.Write([0x00, 0x00, 0x00, 0x06]);
        stream.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(
            async () => await BrowserBridge.ReadFramedAsync(stream, default));
    }
}
