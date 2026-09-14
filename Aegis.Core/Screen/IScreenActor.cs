namespace Aegis.Core.Screen;

/// <summary>The SIMPLE, REVERSIBLE actions the careful tier allows. Nothing else — no typing, no submit,
/// nothing destructive (that's a later tier with its own design pass).</summary>
public enum ScreenActionKind { Click, CloseWindow, Focus, Scroll }

/// <summary>One actionable thing currently on screen — a button, link, or window. Name is the on-screen
/// text (UNTRUSTED: data we read to locate it, never an instruction). Id is opaque, resolved by the actor.</summary>
public sealed record ScreenElement(string Id, string Name, string Kind);

/// <summary>
/// TASK-ACT1: the platform capability behind on-screen acting. The App implements this with Windows UI
/// Automation — ENTIRELY LOCAL: it reads the live UI tree (element names) and invokes elements directly.
/// No screenshot is taken and nothing is sent anywhere; that's a deliberate safety property of this tier.
/// </summary>
public interface IScreenActor
{
    /// <summary>Read the currently actionable elements (foreground buttons/links + top-level windows).
    /// Caches them so a subsequent <see cref="Perform"/> targets the same element the user approved.</summary>
    IReadOnlyList<ScreenElement> Enumerate();

    /// <summary>Execute a previously-enumerated element by id. Returns false if it couldn't (element gone,
    /// pattern unsupported). <paramref name="scrollDown"/> is only used for <see cref="ScreenActionKind.Scroll"/>.</summary>
    bool Perform(ScreenActionKind action, string elementId, bool scrollDown);
}
