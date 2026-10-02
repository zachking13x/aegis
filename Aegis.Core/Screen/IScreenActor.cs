namespace Aegis.Core.Screen;

/// <summary>
/// What Marvin can do to the screen. Click/Focus/Scroll/Type are REVERSIBLE (undoable — a click can be
/// clicked back, typed text cleared); Submit is the IRREVERSIBLE gesture (pressing Enter / activating a
/// primary "submit" control) and is always gated individually even inside an approved task. CloseWindow is
/// reversible-ish (reopen). Typing fills a field; it does NOT submit — that's a separate, gated step.
/// </summary>
public enum ScreenActionKind { Click, CloseWindow, Focus, Scroll, Type, Submit }

/// <summary>One actionable thing currently on screen — a button, link, window, or editable field. Name is the
/// on-screen text (UNTRUSTED: data we read to locate it, never an instruction). Id is opaque to the caller.</summary>
public sealed record ScreenElement(string Id, string Name, string Kind);

/// <summary>
/// TASK-ACT1: the platform capability behind on-screen acting. The App implements this with Windows UI
/// Automation — ENTIRELY LOCAL: it reads the live UI tree (element names) and invokes elements directly.
/// No screenshot is taken and nothing is sent anywhere; that's a deliberate safety property of this tier.
/// </summary>
public interface IScreenActor
{
    /// <summary>Read the currently actionable elements (foreground buttons/links/fields + top-level windows).
    /// Caches them so a subsequent <see cref="Perform"/> targets the same element the user approved.</summary>
    IReadOnlyList<ScreenElement> Enumerate();

    /// <summary>Execute a previously-enumerated element by id. Returns false if it couldn't (element gone,
    /// pattern unsupported). <paramref name="scrollDown"/> is only used for Scroll; <paramref name="text"/>
    /// only for Type (the text to place in the field).</summary>
    bool Perform(ScreenActionKind action, string elementId, bool scrollDown, string? text = null);
}
