using Aegis.Core.Memory;

namespace Aegis.Core.Confirm;

/// <summary>
/// TASK-43: the single gate every external side-effect (send/modify/archive/delete)
/// passes through. Read ops never call it (they stay fast). Desktop shows an
/// Approve/Edit/Cancel card with the full payload; remote (19R) requires the web-UI
/// confirm tap for irreversible actions. Every approval is logged with a payload hash.
/// Fails SAFE — with no way to ask, it denies.
/// </summary>
public sealed class ConfirmationGate(
    MemoryStore memory,
    Func<ActionPayload, CancellationToken, Task<ConfirmOutcome>>? desktopPrompt = null,
    VoiceApproval? voice = null)
{
    public VoiceApproval? Voice => voice;

    public async Task<ConfirmOutcome> ConfirmAsync(ActionPayload payload, CancellationToken ct = default)
    {
        var remote = RemoteGuard.Current;

        if (remote is not null)
        {
            // Remote: irreversible actions need an explicit web-UI confirm tap.
            if (payload.Irreversible && !remote.Confirmed)
            {
                remote.PendingPayload = payload;       // surfaced to the phone for review
                remote.PendingAction = payload.Title;
                return new ConfirmOutcome(ConfirmDecision.Cancelled, payload);
            }
            memory.LogAction($"confirm:{payload.Kind}", payload.Hash(), ok: true);
            return new ConfirmOutcome(ConfirmDecision.Approved, payload, Mint(payload));
        }

        // Desktop: must show the card. No card available ⇒ deny (fail safe).
        if (desktopPrompt is null)
            return new ConfirmOutcome(ConfirmDecision.Cancelled, payload);

        var outcome = await desktopPrompt(payload, ct);
        memory.LogAction(
            outcome.Approved ? $"confirm:{payload.Kind}" : $"cancel:{payload.Kind}",
            outcome.Payload.Hash(), ok: outcome.Approved);
        // The gate is the ONLY minter — ignore any token a caller's prompt put on the
        // outcome and mint a fresh one bound to the (possibly edited) approved payload.
        return outcome.Approved
            ? outcome with { Token = Mint(outcome.Payload) }
            : outcome;
    }

    private static ApprovalToken Mint(ActionPayload payload) => new(payload.Hash());

    /// <summary>Approve an action the user confirmed DIRECTLY in Marvin's own first-party UI — e.g. tapping
    /// "Update now" on the update popup. That click is the same trust as the desktop confirmation card, so this
    /// logs the approval and mints a token without popping a second card. Only ever call this from a genuine
    /// user click in Marvin's own window — never from the model, a remote request, or observed content.</summary>
    public ApprovalToken ApproveFromUi(ActionPayload payload)
    {
        memory.LogAction($"confirm:{payload.Kind}", payload.Hash(), ok: true);
        return Mint(payload);
    }

    /// <summary>
    /// Gate a no-editable-body destructive action. Returns whether to proceed and, if
    /// not, the message to relay (remote ⇒ awaiting the confirm tap; desktop ⇒ the user
    /// cancelled). Every destructive tool routes through this — never executes directly.
    /// </summary>
    public async Task<(bool Approved, string Message, ApprovalToken? Token)> RequireAsync(
        ActionPayload payload, CancellationToken ct = default)
    {
        // Desk VOICE turn: ask out loud, approve on his spoken yes (see VoiceApproval for why that's still a gate).
        if (RemoteGuard.Current is null && voice is not null)
        {
            if (voice.TryConsume(payload, DateTime.UtcNow))
            {
                memory.LogAction($"confirm:{payload.Kind}:voice", payload.Hash(), ok: true);
                return (true, "", Mint(payload));
            }
            if (VoiceTurn.IsVoice)
            {
                voice.Ask(payload, DateTime.UtcNow);
                return (false, $"CONFIRM_BY_VOICE: {payload.Title}. Nothing has happened yet. Ask Zach OUT LOUD in a few " +
                               "words and END your reply with that question (e.g. \"" + payload.Title + " — okay?\"); the mic " +
                               "opens for his answer. If he says yes, CALL THIS TOOL AGAIN with identical input — that " +
                               "second call performs it. If he says no, drop it.", null);
            }
        }

        var outcome = await ConfirmAsync(payload, ct);
        if (outcome.Approved) return (true, "", outcome.Token);
        // The remote confirm tap re-sends the SAME turn with confirmed=true, so the model has to call this tool
        // again for the action to happen. Spell that out — left to its own judgement it may decide the action is
        // "already queued" and just chat, and the tap silently does nothing.
        return RemoteGuard.IsRemote
            ? (false, $"CONFIRM_REQUIRED: {payload.Title}. Nothing has happened yet. Tell the user to review the " +
                      "card and tap Confirm. When this same request comes back after they confirm, CALL THIS TOOL " +
                      "AGAIN with identical input — that second call is what performs the action.", null)
            : (false, $"Cancelled — did not {payload.Title.ToLowerInvariant()}.", null);
    }
}
