namespace Aegis.App;

/// <summary>
/// A data-driven description of Marvin's controls (the ones that live in the tray menu today), so the cockpit's
/// Settings view can RENDER them in the current theme without knowing any of the wiring. Claude Design owns how
/// these look; this owns what they do. App.GetSettingsControls() returns the live list; call it each time the
/// panel opens so states/choices are current.
/// </summary>
public abstract record SettingsControl(string Name, string Group, string? Hint = null);

/// <summary>An on/off switch. <see cref="Get"/> reads the current state; <see cref="Toggle"/> flips it.</summary>
public sealed record SettingsToggle(string Name, string Group, Func<bool> Get, Action Toggle, string? Hint = null)
    : SettingsControl(Name, Group, Hint);

/// <summary>A button that does something (dialogs, one-shot actions).</summary>
public sealed record SettingsAction(string Name, string Group, Action Invoke, string? Hint = null)
    : SettingsControl(Name, Group, Hint);

/// <summary>A pick-one list (mic, display, overlay animation). <see cref="Options"/> is re-read each render.</summary>
public sealed record SettingsChoice(string Name, string Group, Func<IReadOnlyList<SettingsOption>> Options, string? Hint = null)
    : SettingsControl(Name, Group, Hint);

public sealed record SettingsOption(string Label, bool Selected, Action Choose);
