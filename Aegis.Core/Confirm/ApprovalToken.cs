namespace Aegis.Core.Confirm;

/// <summary>
/// Proof that the confirmation gate approved a specific payload. The constructor is
/// internal and only <see cref="ConfirmationGate"/> mints one, so a destructive
/// primitive that requires this token literally cannot be invoked without first
/// passing the gate. (Enforced at compile time; guarded against regression by
/// DestructiveActionsGuardTests.)
/// </summary>
public sealed class ApprovalToken
{
    public string PayloadHash { get; }

    internal ApprovalToken(string payloadHash) => PayloadHash = payloadHash;
}
