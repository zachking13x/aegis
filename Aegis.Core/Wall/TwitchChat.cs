using System.Net.WebSockets;
using System.Text;

namespace Aegis.Core.Wall;

/// <summary>
/// Read-only Twitch chat for the wall's Stream scene. Uses Twitch's anonymous "justinfan" login over the IRC
/// WebSocket: no account, no OAuth token, no secret to store — it can only READ a public channel's chat, which is
/// exactly the job. Reconnects with backoff; chat text is display DATA (never routed to the brain as a command).
/// </summary>
public sealed class TwitchChat : IDisposable
{
    private const string Endpoint = "wss://irc-ws.chat.twitch.tv:443";
    private CancellationTokenSource? _cts;

    public event Action<WallChat>? Message;
    public string? Channel { get; private set; }

    public void Start(string channel)
    {
        var c = channel.Trim().TrimStart('#').ToLowerInvariant();
        if (c.Length == 0 || c == Channel) return;
        Stop();
        Channel = c;
        _cts = new CancellationTokenSource();
        _ = RunAsync(c, _cts.Token);
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        _cts = null;
        Channel = null;
    }

    private async Task RunAsync(string channel, CancellationToken ct)
    {
        var backoff = TimeSpan.FromSeconds(2);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var ws = new ClientWebSocket();
                await ws.ConnectAsync(new Uri(Endpoint), ct);
                await Send(ws, "CAP REQ :twitch.tv/tags", ct);
                await Send(ws, $"NICK justinfan{Random.Shared.Next(10000, 99999)}", ct);
                await Send(ws, $"JOIN #{channel}", ct);
                backoff = TimeSpan.FromSeconds(2);

                var buf = new byte[16 * 1024];
                var pending = new StringBuilder();
                while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
                {
                    var r = await ws.ReceiveAsync(buf, ct);
                    if (r.MessageType == WebSocketMessageType.Close) break;
                    pending.Append(Encoding.UTF8.GetString(buf, 0, r.Count));
                    if (!r.EndOfMessage) continue;
                    foreach (var line in pending.ToString().Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
                    {
                        if (line.StartsWith("PING", StringComparison.Ordinal)) { await Send(ws, "PONG" + line[4..], ct); continue; }
                        if (Parse(line) is { } msg) Message?.Invoke(msg);
                    }
                    pending.Clear();
                }
            }
            catch (OperationCanceledException) { return; }
            catch { /* network blip — back off and reconnect */ }
            try { await Task.Delay(backoff, ct); } catch { return; }
            backoff = TimeSpan.FromSeconds(Math.Min(backoff.TotalSeconds * 2, 60));
        }
    }

    private static Task Send(ClientWebSocket ws, string line, CancellationToken ct) =>
        ws.SendAsync(Encoding.UTF8.GetBytes(line + "\r\n"), WebSocketMessageType.Text, true, ct);

    /// <summary>Parse one IRC line into a chat message (PRIVMSG only), using the display-name/color tags.</summary>
    public static WallChat? Parse(string line)
    {
        string? tags = null;
        var rest = line;
        if (rest.StartsWith('@'))
        {
            var sp = rest.IndexOf(' ');
            if (sp < 0) return null;
            tags = rest[1..sp];
            rest = rest[(sp + 1)..];
        }
        // :nick!nick@nick.tmi.twitch.tv PRIVMSG #chan :text
        var priv = rest.IndexOf(" PRIVMSG ", StringComparison.Ordinal);
        if (!rest.StartsWith(':') || priv < 0) return null;
        var bang = rest.IndexOf('!');
        var nick = bang > 1 && bang < priv ? rest[1..bang] : "";
        var colon = rest.IndexOf(" :", priv, StringComparison.Ordinal);
        if (colon < 0) return null;
        var text = rest[(colon + 2)..];
        if (text.StartsWith("\u0001ACTION ") && text.EndsWith('\u0001')) text = text[8..^1]; // /me

        string? name = null, color = null;
        if (tags is not null)
            foreach (var kv in tags.Split(';'))
            {
                var eq = kv.IndexOf('=');
                if (eq < 0) continue;
                var (k, v) = (kv[..eq], kv[(eq + 1)..]);
                if (k == "display-name" && v.Length > 0) name = v.Replace("\\s", " ");
                else if (k == "color" && v.Length == 7 && v[0] == '#') color = v;
            }
        return new WallChat(name ?? nick, color, text);
    }

    public void Dispose() => Stop();
}
