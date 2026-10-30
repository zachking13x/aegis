namespace Aegis.Core.Confirm;

/// <summary>Ambient flag: the current turn came from Zach's VOICE at the desk (AsyncLocal, like RemoteGuard).</summary>
public static class VoiceTurn
{
    private static readonly AsyncLocal<bool> _current = new();
    public static bool IsVoice => _current.Value;

    public static IDisposable Begin()
    {
        _current.Value = true;
        return new Resetter();
    }

    private sealed class Resetter : IDisposable { public void Dispose() => _current.Value = false; }
}

/// <summary>
/// Spoken approval for gated actions. Clicking a card on the screen to OK a click was the opposite of hands-free, so a
/// voice turn's gate asks out loud instead — the same ask-then-call-again round-trip the phone's confirm tap uses.
///
/// What keeps it a real gate: the "yes" has to be Zach's own next utterance (a user turn — screen/web content can't
/// produce one), it approves exactly ONE action (bound to the payload hash), it's single-use, and it expires. Any
/// other reply drops the pending question, so a stray "yes" minutes later can't approve something.
/// </summary>
public sealed class VoiceApproval
{
    public static readonly TimeSpan AnswerWithin = TimeSpan.FromMinutes(2);
    private readonly object _lock = new();
    private (string Hash, string Title, DateTime AskedUtc)? _pending;
    private (string Hash, DateTime UntilUtc)? _approved;

    public string? PendingTitle { get { lock (_lock) return _pending?.Title; } }

    public void Ask(ActionPayload payload, DateTime nowUtc)
    {
        lock (_lock) { _pending = (payload.Hash(), payload.Title, nowUtc); _approved = null; }
    }

    /// <summary>Zach said something (a desk turn). True = approved the pending action, false = declined, null = no
    /// pending question (or it wasn't an answer — which also drops the question).</summary>
    public bool? Hear(string utterance, DateTime nowUtc)
    {
        lock (_lock)
        {
            if (_pending is not { } p) return null;
            _pending = null;
            if (nowUtc - p.AskedUtc > AnswerWithin) return null;
            if (Affirmative(utterance)) { _approved = (p.Hash, nowUtc + AnswerWithin); return true; }
            return Negative(utterance) ? false : null;
        }
    }

    /// <summary>The action now being performed is the one he said yes to — consume the approval.</summary>
    public bool TryConsume(ActionPayload payload, DateTime nowUtc)
    {
        lock (_lock)
        {
            if (_approved is not { } a || nowUtc > a.UntilUtc || a.Hash != payload.Hash()) return false;
            _approved = null;
            return true;
        }
    }

    private static string Norm(string s) => s.Trim().TrimEnd('.', '!', '?').ToLowerInvariant().Replace(",", "");

    public static bool Affirmative(string s)
    {
        var t = Norm(s);
        if (Negative(s)) return false;
        string[] exact = ["yes", "yeah", "yep", "yup", "sure", "ok", "okay", "do it", "go ahead", "go for it", "approve",
                          "approved", "confirm", "confirmed", "please", "yes please", "affirmative", "click it", "send it"];
        string[] lead = ["yes ", "yeah ", "yep ", "yup ", "sure ", "ok ", "okay ", "do it ", "go ahead ", "approve ", "confirm "];
        return exact.Contains(t) || lead.Any(l => t.StartsWith(l, StringComparison.Ordinal));
    }

    public static bool Negative(string s)
    {
        var t = Norm(s);
        string[] exact = ["no", "nope", "nah", "don't", "do not", "cancel", "stop", "never mind", "nevermind", "wait", "hold on", "not now"];
        string[] lead = ["no ", "nope ", "nah ", "don't ", "do not ", "cancel ", "stop ", "wait "];
        return exact.Contains(t) || lead.Any(l => t.StartsWith(l, StringComparison.Ordinal));
    }
}
