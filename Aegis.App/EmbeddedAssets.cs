namespace Aegis.App;

/// <summary>Pages shipped inside Aegis.exe as embedded resources (Assets/*.html, LogicalName = file name).
/// Read once and cached — they never change while the app runs.</summary>
internal static class EmbeddedAssets
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Cache = new();

    public static string Read(string name) => Cache.GetOrAdd(name, static n =>
    {
        using var s = typeof(EmbeddedAssets).Assembly.GetManifestResourceStream(n)
            ?? throw new InvalidOperationException($"{n} resource missing");
        using var r = new System.IO.StreamReader(s);
        return r.ReadToEnd();
    });
}
