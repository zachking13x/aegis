namespace Aegis.Core;

/// <summary>
/// The monitor's own name out of its raw EDID block — Windows reports every display as "Generic PnP Monitor",
/// so the real name ("ABC TV", "MAG 321CQ E18") is the only way to tell a projector from a desk monitor in a
/// picker. Pure byte parsing (the caller reads the EDID from the registry), so it's unit-tested.
/// </summary>
public static class Edid
{
    private const int DescriptorsStart = 54, DescriptorLength = 18, NameTag = 0xFC, TextStart = 5, TextLength = 13;

    public static string? MonitorName(ReadOnlySpan<byte> edid)
    {
        if (edid.Length < 128) return null;
        for (var off = DescriptorsStart; off + DescriptorLength <= 126; off += DescriptorLength)
        {
            // a descriptor whose "pixel clock" is zero is a text descriptor; tag 0xFC is the monitor name
            if (edid[off] != 0 || edid[off + 1] != 0 || edid[off + 2] != 0 || edid[off + 3] != NameTag) continue;
            var text = edid.Slice(off + TextStart, TextLength);
            var end = text.IndexOf((byte)0x0A); // names are LF-terminated, then space-padded
            var name = System.Text.Encoding.ASCII.GetString(end >= 0 ? text[..end] : text).Trim();
            if (name.Length > 0) return name;
        }
        return null;
    }
}
