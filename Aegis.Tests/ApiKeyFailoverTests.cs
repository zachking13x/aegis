using System.Net;
using System.Text;
using Aegis.Core.Api;

namespace Aegis.Tests;

/// <summary>
/// Two Console accounts: account #1 until Anthropic says it's out of credits, then account #2 — same request
/// retried, Zach told once. Any OTHER error (bad key, bad request) must not spend the other account's credits.
/// </summary>
public class ApiKeyFailoverTests : IDisposable
{
    private const string OutOfCredits =
        """{"type":"error","error":{"type":"invalid_request_error","message":"Your credit balance is too low to access the Anthropic API. Please go to Plans & Billing to upgrade or purchase credits."}}""";
    private const string Ok =
        """{"id":"msg_1","model":"m","stop_reason":"end_turn","content":[{"type":"text","text":"hi"}],"usage":{"input_tokens":1,"output_tokens":1}}""";

    private readonly string _dir = Directory.CreateTempSubdirectory("aegis-keys").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    /// <summary>Answers per key: key → (status, body). Records which keys were used, in order.</summary>
    private sealed class FakeAnthropic(Dictionary<string, (HttpStatusCode, string)> byKey) : HttpMessageHandler
    {
        public List<string> KeysUsed { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var key = request.Headers.GetValues("x-api-key").Single();
            KeysUsed.Add(key);
            var (status, body) = byKey[key];
            return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private (AnthropicClient Client, FakeAnthropic Fake, ApiKeyPool Pool) Make(Dictionary<string, (HttpStatusCode, string)> byKey, params string[] keys)
    {
        var fake = new FakeAnthropic(byKey);
        var pool = new ApiKeyPool(keys);
        return (new AnthropicClient(pool, new UsageLogger(_dir), fake), fake, pool);
    }

    private static readonly object Body = new { model = "m", max_tokens = 5, messages = new[] { new { role = "user", content = "hi" } } };

    [Fact]
    public async Task Out_of_credits_on_account_1_retries_the_same_request_on_account_2_and_says_so()
    {
        var (client, fake, pool) = Make(new() { ["k1"] = (HttpStatusCode.BadRequest, OutOfCredits), ["k2"] = (HttpStatusCode.OK, Ok) }, "k1", "k2");
        var switched = new List<(int, int)>();
        pool.Switched += (f, t) => switched.Add((f, t));

        var resp = await client.SendAsync(Body);

        Assert.Equal("msg_1", resp.Id);
        Assert.Equal(["k1", "k2"], fake.KeysUsed);
        Assert.Equal([(1, 2)], switched);
        // Later turns go straight to account 2 — no wasted call on the empty account each time.
        await client.SendAsync(Body);
        Assert.Equal(["k1", "k2", "k2"], fake.KeysUsed);
    }

    [Fact]
    public async Task Streaming_fails_over_too()
    {
        var (client, fake, pool) = Make(new() { ["k1"] = (HttpStatusCode.BadRequest, OutOfCredits), ["k2"] = (HttpStatusCode.OK, "") }, "k1", "k2");
        await client.SendStreamingAsync(Body, _ => Task.CompletedTask);
        Assert.Equal(["k1", "k2"], fake.KeysUsed);
        Assert.Equal(2, pool.ActiveAccount);
    }

    [Fact]
    public async Task Other_errors_never_switch_accounts()
    {
        var badKey = """{"type":"error","error":{"type":"authentication_error","message":"invalid x-api-key"}}""";
        var (client, fake, pool) = Make(new() { ["k1"] = (HttpStatusCode.Unauthorized, badKey), ["k2"] = (HttpStatusCode.OK, Ok) }, "k1", "k2");
        await Assert.ThrowsAsync<AnthropicApiException>(() => client.SendAsync(Body));
        Assert.Equal(["k1"], fake.KeysUsed);
        Assert.Equal(1, pool.ActiveAccount);
    }

    [Fact]
    public async Task Both_accounts_empty_surfaces_the_real_error()
    {
        var (client, fake, _) = Make(new() { ["k1"] = (HttpStatusCode.BadRequest, OutOfCredits), ["k2"] = (HttpStatusCode.BadRequest, OutOfCredits) }, "k1", "k2");
        var ex = await Assert.ThrowsAsync<AnthropicApiException>(() => client.SendAsync(Body));
        Assert.Contains("credit balance", ex.Message);
        Assert.Equal(["k1", "k2"], fake.KeysUsed);
    }

    [Fact]
    public async Task Single_key_still_works_exactly_as_before()
    {
        var (client, fake, _) = Make(new() { ["k1"] = (HttpStatusCode.BadRequest, OutOfCredits) }, "k1");
        await Assert.ThrowsAsync<AnthropicApiException>(() => client.SendAsync(Body));
        Assert.Equal(["k1"], fake.KeysUsed);
    }

    [Fact]
    public void Pool_ignores_blank_and_duplicate_keys_and_backup_can_be_set_live()
    {
        var pool = new ApiKeyPool(["k1", null, " ", "k1"]);
        Assert.Equal(1, pool.Count);
        pool.SetBackup("k2");
        Assert.Equal(2, pool.Count);
        pool.SetBackup("k1");                     // same as primary → no backup
        Assert.Equal(1, pool.Count);
    }

    [Theory]
    [InlineData(400, "Your credit balance is too low to access the Anthropic API.", true)]
    [InlineData(402, "credit balance too low", true)]
    [InlineData(400, "messages: field required", false)]
    [InlineData(429, "rate limited — credit balance fine", false)]
    public void Only_a_credit_error_counts_as_out_of_credits(int status, string msg, bool expected) =>
        Assert.Equal(expected, ApiKeyPool.IsOutOfCredits(status, msg));
}
