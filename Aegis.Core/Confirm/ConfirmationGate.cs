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
    Func<ActionPayload, CancellationToken, Task<ConfirmOutcome>>? desktopPrompt = null)
{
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

    /// <summary>
    /// Gate a no-editable-body destructive action. Returns whether to proceed and, if
    /// not, the message to relay (remote ⇒ awaiting the confirm tap; desktop ⇒ the user
    /// cancelled). Every destructive tool routes through this — never executes directly.
    /// </summary>
    public async Task<(bool Approved, string Message, ApprovalToken? Token)> RequireAsync(
        ActionPayload payload, CancellationToken ct = default)
    {
        var outcome = await ConfirmAsync(payload, ct);
        if (outcome.Approved) return (true, "", outcome.Token);
        return RemoteGuard.IsRemote
            ? (false, $"CONFIRM_REQUIRED: {payload.Title}. Review the details and tap Confirm.", null)
            : (false, $"Cancelled — did not {payload.Title.ToLowerInvariant()}.", null);
    }
}
