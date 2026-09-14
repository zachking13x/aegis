using System.Text.Json;
using Aegis.Core.Notify;
using Aegis.Core.Secrets;
using Xunit;

namespace Aegis.Tests;

// Shares the SecretStore static test seam — must serialize with the other SecretStore tests.
[Collection("SecretStore")]
public sealed class PhonePushTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), "aegis_push_" + Guid.NewGuid().ToString("N") + ".dat");

    public PhonePushTests()
    {
        SecretStore.OverridePath = _path;
        SecretStore.Warn = null;
    }

    public void Dispose()
    {
        SecretStore.OverridePath = null;
        try { File.Delete(_path); } catch { }
        try { File.Delete(_path + ".tmp"); } catch { }
    }

    [Fact]
    public async Task Not_configured_and_send_is_a_safe_noop_without_keys()
    {
        Assert.False(PhonePush.Configured);
        // No keys → short-circuits to false WITHOUT any network call.
        Assert.False(await PhonePush.SendAsync("hello", "AEGIS"));
    }

    [Fact]
    public void Configured_once_both_keys_saved()
    {
        Assert.False(PhonePush.Configured);
        SecretStore.Set(PhonePush.TokenKey, "app-token-abc");
        Assert.False(PhonePush.Configured); // one key isn't enough
        SecretStore.Set(PhonePush.UserKey, "user-key-xyz");
        Assert.True(PhonePush.Configured);
    }

    [Fact]
    public async Task Tool_tells_user_to_set_up_when_unconfigured()
    {
        var reply = await new NotifyPhoneTool().ExecuteAsync(
            JsonDocument.Parse("""{ "message": "ping" }""").RootElement);
        Assert.Contains("set up", reply, StringComparison.OrdinalIgnoreCase);
    }
}
