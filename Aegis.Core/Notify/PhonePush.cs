using Aegis.Core.Secrets;

namespace Aegis.Core.Notify;

/// <summary>
/// Real phone push notifications via Pushover (pushover.net). Marvin POSTs a message to Pushover's API and
/// the user's phone app shows it as a native notification — so a reminder/alert reaches the phone even when
/// the Marvin web page is closed and the phone is off the tailnet. HONEST LIMIT: this fires from the PC, so
/// the PC must be ON and online to send; a "fires even when the PC is off" alarm needs a cloud scheduler
/// (still parked). The two credentials (app token + user key) live in the DPAPI SecretStore — never the repo.
/// This is a deliberate, opt-in outward network call: the notification TEXT + the two keys go to Pushover.
/// </summary>
public static class PhonePush
{
    public const string TokenKey = "pushover_token"; // the Marvin application's API token
    public const string UserKey = "pushover_user";   // the user's Pushover account/device key
    private const string Endpoint = "https://api.pushover.net/1/messages.json";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    /// <summary>True once both credentials are saved.</summary>
    public static bool Configured =>
        !string.IsNullOrWhiteSpace(SecretStore.Get(TokenKey)) && !string.IsNullOrWhiteSpace(SecretStore.Get(UserKey));

    /// <summary>Send a push to the phone. Best-effort: returns false (never throws) if unconfigured or the
    /// call fails. <paramref name="priority"/> 1 = high (can bypass the phone's quiet hours), 0 = normal.</summary>
    public static async Task<bool> SendAsync(string message, string? title = null, int priority = 0, CancellationToken ct = default)
    {
        var token = SecretStore.Get(TokenKey);
        var user = SecretStore.Get(UserKey);
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(message))
            return false;

        try
        {
            var form = new Dictionary<string, string>
            {
                ["token"] = token,
                ["user"] = user,
                ["message"] = message.Length > 1024 ? message[..1024] : message,
            };
            if (!string.IsNullOrWhiteSpace(title)) form["title"] = title;
            if (priority is 1 or -1 or -2) form["priority"] = priority.ToString();

            using var resp = await Http.PostAsync(Endpoint, new FormUrlEncodedContent(form), ct);
            return resp.IsSuccessStatusCode;
        }
        catch
        {
            return false; // network/service hiccup — the PC-side balloon + speech still happened
        }
    }
}
