using System.Windows;
using Aegis.Core.Panels;

namespace Aegis.App;

/// <summary>
/// Owner of the floating surfaces — the projection (hologram) and the glass panels, on whichever display each
/// one was thrown at. They used to be three loose references in App, each with its own lifecycle, stacking and
/// hit test, so every pairing had to be remembered by hand: the fullscreen projection covered the panels, and
/// the hand pipeline asked the hologram window directly whether it was under the hand. One owner means the
/// stacking rule ("information reads on top of the projection") and the question the hand pipeline asks ("is
/// the hand on the projection?") each live in exactly one place, and a new surface is one more case here
/// instead of N more pairwise interactions out there.
///
/// Panels on the MAIN screen live in the Stage's own overlay (the hand tracker maps into that window's
/// coordinates); panels on the wall get an overlay of their own, since hands can't reach that display.
/// </summary>
internal sealed class Airglass(Func<HandOverlay?> stagePanels, Func<Window?> stageWindow)
{
    private HologramWindow? _hologram;
    private HandOverlay? _wallPanels;

    public HologramWindow? Hologram => _hologram;

    // ---- the projection ----
    public void ShowHologram(string? modelPath, string? label, Monitors.Info screen)
    {
        CloseHologram();                                  // one projection at a time
        _hologram = new HologramWindow(modelPath, label, screen);
        _hologram.Closed += (_, _) => _hologram = null;
        _hologram.Show();
        Restack();
    }

    public void CloseHologram()
    {
        // Close EVERY hologram window (robust to an orphaned one), not just the tracked reference.
        foreach (var w in Application.Current.Windows.OfType<HologramWindow>().ToList())
            try { w.Close(); } catch { }
        _hologram = null;
    }

    // ---- panels ----
    /// <summary>Summon onto the wall overlay (creating it) and report whether it was handled here. The main-screen
    /// case stays with App, which may have to bring hand mode up first.</summary>
    public bool SummonOnWall(PanelSpec spec, Monitors.Info screen)
    {
        if (!string.Equals(spec.Where, "wall", StringComparison.OrdinalIgnoreCase)) return false;
        if (_wallPanels is null)
        {
            _wallPanels = new HandOverlay(screen);
            _wallPanels.Closed += (_, _) => _wallPanels = null;
            _wallPanels.Show();
        }
        _wallPanels.SummonPanel(spec.Title, spec.Content, spec.Kind);
        Restack();
        return true;
    }

    public void ClearPanels()
    {
        stagePanels()?.ClearPanels();
        var w = _wallPanels; _wallPanels = null;
        try { w?.Close(); } catch { }
    }

    /// <summary>Force-clear everything floating, including anything orphaned (the panic hotkey).</summary>
    public void KillAll()
    {
        CloseHologram();
        _wallPanels = null;
        foreach (var w in Application.Current.Windows.OfType<HandOverlay>().ToList())
            try { w.Close(); } catch { }
    }

    // ---- stacking + hit testing ----
    /// <summary>Put the panels and the hand ring back above the projection. They're all topmost, so the one
    /// created last wins by default — and the projection is usually created last.</summary>
    public void Restack()
    {
        Raise(_wallPanels);
        Raise(stagePanels());
        Raise(stageWindow());
    }

    private static void Raise(Window? w)
    {
        if (w is null || !w.IsVisible) return;
        try { w.Topmost = false; w.Topmost = true; } catch { }   // no focus change: these are NOACTIVATE windows
    }

    /// <summary>Is this screen point on the projection? The single question the hand pipeline asks about it.</summary>
    public bool OnHologram(int px, int py) => _hologram?.ContainsScreenPoint(px, py) ?? false;
}
