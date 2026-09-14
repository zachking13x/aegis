using System.Windows;
using System.Windows.Media;

namespace Aegis.App.Theming;

/// <summary>
/// TASK-THEME0: owns the active theme and applies it LIVE. The shared App.xaml brushes
/// (AccentBrush, BgSurfaceBrush, TextBrush, …) are mutable SolidColorBrush instances referenced by
/// every view via StaticResource — so changing each brush's .Color reskins all of them at once with
/// no per-view wiring and no restart. Code-driven surfaces (the cockpit radial, the overlay) subscribe
/// to <see cref="Changed"/> and retint themselves. Persistence is the caller's job (settings.ThemeId).
/// </summary>
public sealed class ThemeManager
{
    public Theme Active { get; private set; }

    /// <summary>Raised after the active theme changes (and after the shared brushes are updated).</summary>
    public event Action<Theme>? Changed;

    public ThemeManager(string? id)
    {
        Active = Themes.ById(id);
        ApplyResources(Active); // brush colours in place before any window renders
    }

    public void SetActive(string id)
    {
        var next = Themes.ById(id);
        if (next.Id == Active.Id) return;
        Active = next;
        ApplyResources(next);
        Changed?.Invoke(next);
    }

    private static void ApplyResources(Theme t)
    {
        var r = Application.Current?.Resources;
        if (r is null) return;
        Tint(r, "BgBaseBrush", t.BgBase);
        Tint(r, "BgSurfaceBrush", t.BgSurface);
        Tint(r, "BgRaisedBrush", t.BgRaised);
        Tint(r, "AccentBrush", t.AccentPrimary);
        Tint(r, "TextBrush", t.TextBright);
        Tint(r, "TextDimBrush", t.TextDim);
    }

    private static void Tint(ResourceDictionary r, string key, Color c)
    {
        if (r[key] is SolidColorBrush b && !b.IsFrozen) b.Color = c;
    }
}
