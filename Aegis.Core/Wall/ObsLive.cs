using System.Globalization;
using System.Text.RegularExpressions;

namespace Aegis.Core.Wall;

/// <summary>
/// Is OBS actually LIVE, and since when? "OBS is open" was the first signal and it was wrong — OBS sits open for
/// hours between streams, which flipped the wall to a fake LIVE clock. OBS writes "==== Streaming Start ====" /
/// "==== Streaming Stop ====" to its session log, so the newest log's last marker is the truth — no websocket,
/// no password. Cached by file size so the 5s poll is a stat call, not a read.
/// </summary>
public sealed class ObsLive
{
    private static readonly Regex Marker = new(@"^(?<t>\d{2}:\d{2}:\d{2}(\.\d+)?): ==== Streaming (?<k>Start|Stop) ", RegexOptions.Compiled);
    private string? _file;
    private long _size = -1;
    private DateTime? _since;

    public static string LogDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "obs-studio", "logs");

    /// <summary>When the current stream started (local time), or null if not streaming. Call only while OBS runs:
    /// a crash leaves no Stop marker, so a log from a dead OBS would read as live forever.</summary>
    public DateTime? LiveSince()
    {
        try
        {
            var newest = new DirectoryInfo(LogDir).EnumerateFiles("*.txt").OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault();
            if (newest is null) return null;
            if (newest.FullName == _file && newest.Length == _size) return _since;
            using var fs = new FileStream(newest.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(fs);
            var lines = new List<string>();
            while (reader.ReadLine() is { } l) if (l.Contains("==== Streaming", StringComparison.Ordinal)) lines.Add(l);
            (_file, _size, _since) = (newest.FullName, newest.Length, Parse(newest.Name, lines));
            return _since;
        }
        catch { return null; }
    }

    /// <summary>The last Start with no Stop after it, dated from the log's file name ("2026-10-16 08-39-08.txt").
    /// A marker earlier in the day than the session began means the session ran past midnight.</summary>
    public static DateTime? Parse(string fileName, IEnumerable<string> lines)
    {
        if (!DateTime.TryParseExact(Path.GetFileNameWithoutExtension(fileName), "yyyy-MM-dd HH-mm-ss",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var session)) return null;
        DateTime? since = null;
        foreach (var line in lines)
        {
            var m = Marker.Match(line);
            if (!m.Success) continue;
            if (m.Groups["k"].Value == "Stop") { since = null; continue; }
            var tod = TimeSpan.Parse(m.Groups["t"].Value, CultureInfo.InvariantCulture);
            var at = session.Date + tod;
            if (at < session) at = at.AddDays(1);
            since = at;
        }
        return since;
    }
}
