using Aegis.Core;
using Xunit;

namespace Aegis.Tests;

public class EdidTests
{
    // a 128-byte EDID with one descriptor block filled in at `slot` (0-3)
    private static byte[] WithNameDescriptor(int slot, string name, byte tag = 0xFC, bool terminate = true)
    {
        var edid = new byte[128];
        var off = 54 + slot * 18;
        edid[off] = 0; edid[off + 1] = 0; edid[off + 2] = 0; edid[off + 3] = tag; edid[off + 4] = 0;
        var text = new char[13];
        Array.Fill(text, ' ');
        name.CopyTo(0, text, 0, Math.Min(name.Length, 13));
        if (terminate && name.Length < 13) text[name.Length] = '\n';
        for (var i = 0; i < 13; i++) edid[off + 5 + i] = (byte)text[i];
        return edid;
    }

    [Fact]
    public void Reads_the_monitor_name() =>
        Assert.Equal("ABC TV", Edid.MonitorName(WithNameDescriptor(1, "ABC TV")));

    [Fact]
    public void Reads_a_name_that_fills_the_field_without_a_terminator() =>
        Assert.Equal("MAG 321CQ E18", Edid.MonitorName(WithNameDescriptor(3, "MAG 321CQ E18", terminate: false)));

    [Fact]
    public void Ignores_descriptors_that_are_not_the_name() =>
        Assert.Null(Edid.MonitorName(WithNameDescriptor(0, "1920x1080", tag: 0xFD))); // range limits

    [Fact]
    public void Null_when_there_is_no_name() => Assert.Null(Edid.MonitorName(new byte[128]));

    [Fact]
    public void Null_on_a_truncated_block() => Assert.Null(Edid.MonitorName(new byte[64]));
}
