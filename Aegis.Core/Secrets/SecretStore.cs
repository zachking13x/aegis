using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Aegis.Core.Secrets;

/// <summary>
/// TASK-15: DPAPI-encrypted key/value store under %APPDATA%\Aegis.
/// Keys never touch source or the repo; decryptable only by this Windows user.
///
/// TASK-H1 (data-loss fix): a transient DPAPI decrypt failure must NEVER cause the store
/// to be silently rebuilt from empty (which would wipe the Anthropic key, ElevenLabs key,
/// remote_token, Store creds…). We distinguish three states — Ok, Empty (no file yet,
/// legitimately blank), and Unreadable (file exists but won't decrypt) — and REFUSE to
/// write when Unreadable, preserving the existing ciphertext so the situation stays
/// recoverable. Failures are surfaced (Trace + the <see cref="Warn"/> sink), never swallowed.
/// </summary>
public static class SecretStore
{
    public enum StoreState { Ok, Empty, Unreadable }

    private static string FilePath => OverridePath ?? Path.Combine(AegisPaths.DataDir, "secrets.dat");

    /// <summary>Test seam (InternalsVisibleTo Aegis.Tests): redirect the store to a temp file.</summary>
    internal static string? OverridePath;

    /// <summary>Set by the host (App) to surface a visible warning; Core has no UI of its own.</summary>
    public static Action<string>? Warn { get; set; }

    /// <summary>Result of the most recent load. Callers can refuse secret-dependent work when Unreadable.</summary>
    public static StoreState State { get; private set; } = StoreState.Empty;

    /// <summary>Does the encrypted store file physically exist? Distinguishes a genuine first run
    /// (no file) from a transiently-unreadable store at logon (file present, just not ready yet).</summary>
    public static bool SecretsFileExists => File.Exists(FilePath);

    private static bool _warned; // throttle: one warning per Unreadable streak

    public static string? Get(string key) =>
        TryLoad(out var dict) && dict.TryGetValue(key, out var value) ? value : null;

    /// <summary>
    /// Persists a secret. Returns false (without touching the file) if the existing store
    /// can't be decrypted — secrets are preserved, the user is warned, and nothing is wiped.
    /// </summary>
    public static bool Set(string key, string value)
    {
        if (!TryLoad(out var dict))
        {
            // Unreadable existing file — refuse to overwrite. Preserve secrets.dat as-is.
            Notify($"Secret store could not be read — not overwriting. Existing secrets at {FilePath} are preserved; Marvin won't save '{key}' until the store is readable again.");
            return false;
        }
        dict[key] = value;
        Save(dict);
        return true;
    }

    /// <returns>
    /// true when <paramref name="dict"/> holds the real contents (possibly empty because the
    /// file doesn't exist yet). false means the file EXISTS but is UNREADABLE — do not write.
    /// </returns>
    private static bool TryLoad(out Dictionary<string, string> dict)
    {
        dict = new();
        if (!File.Exists(FilePath)) { State = StoreState.Empty; _warned = false; return true; }
        try
        {
            var encrypted = File.ReadAllBytes(FilePath);
            var plain = ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser);
            dict = JsonSerializer.Deserialize<Dictionary<string, string>>(Encoding.UTF8.GetString(plain)) ?? new();
            State = StoreState.Ok;
            _warned = false;
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or DecoderFallbackException)
        {
            // File is there but won't decrypt/parse. Treat as a recoverable fault, never as "empty".
            State = StoreState.Unreadable;
            if (!_warned)
            {
                _warned = true;
                Notify($"Secret store at {FilePath} could not be read ({ex.GetType().Name}). Secrets are NOT being modified.");
            }
            return false;
        }
    }

    private static void Save(Dictionary<string, string> dict)
    {
        var plain = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(dict));
        var encrypted = ProtectedData.Protect(plain, null, DataProtectionScope.CurrentUser);

        // Atomic write: a crash mid-write leaves the previous good file intact, never a
        // half-written secrets.dat (which would read back as Unreadable).
        var tmp = FilePath + ".tmp";
        File.WriteAllBytes(tmp, encrypted);
        if (File.Exists(FilePath)) File.Replace(tmp, FilePath, null);
        else File.Move(tmp, FilePath);
        State = StoreState.Ok;
    }

    private static void Notify(string message)
    {
        Trace.TraceError("[SecretStore] " + message);
        try { Warn?.Invoke(message); } catch { /* a broken UI sink must not break secret handling */ }
    }
}
