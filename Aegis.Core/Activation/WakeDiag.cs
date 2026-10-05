namespace Aegis.Core.Activation;

/// <summary>
/// Wake-word ground truth for "it stopped answering": what audio is arriving and what the model scores it, written to
/// AegisData\wake-diag.log. A 30 s heartbeat (frames, mic level, top score, suppressed share) plus a line whenever a
/// score gets interesting — enough to tell a deaf mic from a model that just isn't recognising the voice. Capped at
/// ~2 MB (rolls over to .old) so it can stay on permanently.
/// </summary>
public static class WakeDiag
{
    private const long MaxBytes = 2_000_000;
    private static readonly object Gate = new();
    private static string PathNow => System.IO.Path.Combine(AegisPaths.DataDir, "wake-diag.log");

    public static void Log(string line)
    {
        try
        {
            lock (Gate)
            {
                var p = PathNow;
                var fi = new FileInfo(p);
                if (fi.Exists && fi.Length > MaxBytes) File.Move(p, p + ".old", overwrite: true);
                File.AppendAllText(p, $"{DateTime.Now:MM-dd HH:mm:ss} {line}{Environment.NewLine}");
            }
        }
        catch { /* diagnostics must never take the wake word down */ }
    }
}
