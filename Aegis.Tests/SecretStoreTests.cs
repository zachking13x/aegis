using Aegis.Core.Secrets;

namespace Aegis.Tests;

// SecretStore is a static singleton over a file path; serialize these so the shared
// static state (OverridePath, State, the warn-throttle) stays deterministic.
[CollectionDefinition("SecretStore", DisableParallelization = true)]
public sealed class SecretStoreCollection { }

[Collection("SecretStore")]
public sealed class SecretStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "aegis_sstest_" + Guid.NewGuid().ToString("N") + ".dat");

    public SecretStoreTests()
    {
        SecretStore.OverridePath = _path;
        SecretStore.Warn = null;
    }

    public void Dispose()
    {
        SecretStore.OverridePath = null;
        SecretStore.Warn = null;
        try { File.Delete(_path); } catch { }
        try { File.Delete(_path + ".tmp"); } catch { }
    }

    [Fact]
    public void Missing_file_reads_as_empty_and_writes_normally()
    {
        Assert.Null(SecretStore.Get("anthropic_api_key"));
        Assert.Equal(SecretStore.StoreState.Empty, SecretStore.State);

        Assert.True(SecretStore.Set("anthropic_api_key", "sk-123"));
        Assert.Equal("sk-123", SecretStore.Get("anthropic_api_key"));
        Assert.Equal(SecretStore.StoreState.Ok, SecretStore.State);
    }

    [Fact]
    public void Set_merges_without_dropping_existing_keys()
    {
        SecretStore.Set("anthropic_api_key", "sk-123");
        SecretStore.Set("remote_token", "tok-abc");
        Assert.Equal("sk-123", SecretStore.Get("anthropic_api_key"));
        Assert.Equal("tok-abc", SecretStore.Get("remote_token"));
    }

    [Fact]
    public void Decrypt_failure_never_results_in_an_empty_dict_overwrite()
    {
        // A real, populated store…
        SecretStore.Set("anthropic_api_key", "sk-123");
        SecretStore.Set("remote_token", "tok-abc");

        // …becomes undecryptable (corruption / different DPAPI user / partial write).
        var garbage = new byte[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9 };
        File.WriteAllBytes(_path, garbage);

        var warnings = new List<string>();
        SecretStore.Warn = warnings.Add;

        // The next Set MUST refuse — not silently rebuild the file from empty.
        var ok = SecretStore.Set("remote_token", "tok-NEW");

        Assert.False(ok);                                              // refused
        Assert.Equal(SecretStore.StoreState.Unreadable, SecretStore.State);
        Assert.NotEmpty(warnings);                                    // user was told
        Assert.Equal(garbage, File.ReadAllBytes(_path));             // file PRESERVED, not wiped
    }

    [Fact]
    public void Unreadable_store_does_not_create_a_phantom_file_on_refused_write()
    {
        var garbage = new byte[] { 42, 42, 42, 42 };
        File.WriteAllBytes(_path, garbage);

        Assert.False(SecretStore.Set("k", "v"));
        Assert.False(File.Exists(_path + ".tmp"));                    // no orphaned temp
        Assert.Equal(garbage, File.ReadAllBytes(_path));
    }
}
