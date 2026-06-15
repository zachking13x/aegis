using System.Security.Cryptography;
using System.Text;

namespace Aegis.Core.Confirm;

public sealed record ActionField(string Name, string Value);

/// <summary>
/// TASK-43: the FULL payload of an external side-effect, shown verbatim for approval —
/// real recipients, subject, complete body. Never a summary.
/// </summary>
public sealed record ActionPayload(
    string Kind,                              // e.g. "send_email"
    string Title,                            // one line for the button/header
    IReadOnlyList<ActionField> Fields,       // To, Subject, … shown read-style
    string? Body,                            // the full editable body, if any
    bool Irreversible = true)
{
    /// <summary>Stable hash of the exact approved payload — logged with the action.</summary>
    public string Hash()
    {
        var sb = new StringBuilder(Kind).Append('\n');
        foreach (var f in Fields) sb.Append(f.Name).Append('=').Append(f.Value).Append('\n');
        sb.Append(Body ?? "");
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())))[..16];
    }
}

public enum ConfirmDecision { Approved, Cancelled }

/// <summary>
/// Result of a confirmation. Payload may be EDITED from the original (desktop edit).
/// Token is non-null only when Approved — the gate mints it; pass it to a destructive
/// primitive to prove the action was confirmed.
/// </summary>
public sealed record ConfirmOutcome(ConfirmDecision Decision, ActionPayload Payload, ApprovalToken? Token = null)
{
    public bool Approved => Decision == ConfirmDecision.Approved;
}
