namespace Aegis.Core.Api;

/// <summary>
/// Ollama listens on IPv4 127.0.0.1 only, but on Windows "localhost" resolves to IPv6 ::1 FIRST — every new
/// connection then waits ~2s for ::1 to fail before falling back (measured: localhost 2,095ms vs 127.0.0.1 2ms).
/// That made 1s health polls always fail (so a reboot looked like Ollama took minutes to start) and taxed every
/// fresh connection. All Ollama clients route their base URL through here.
/// </summary>
public static class OllamaUrl
{
    public const string Default = "http://127.0.0.1:11434";

    public static string Normalize(string? baseUrl)
    {
        if (string.IsNullOrWhiteSpace(baseUrl)) return Default;
        if (!Uri.TryCreate(baseUrl.Trim(), UriKind.Absolute, out var uri)) return Default;
        if (!uri.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase)) return uri.GetLeftPart(UriPartial.Authority);
        return new UriBuilder(uri) { Host = "127.0.0.1" }.Uri.GetLeftPart(UriPartial.Authority);
    }
}
