using System.Windows.Controls;
using System.Windows.Media;
using Aegis.Core.Api;
using Aegis.Core.Diag;
using Aegis.Core.Memory;

namespace Aegis.App.Views;

/// <summary>TASK-C1: the self_report telemetry as a cockpit panel — stat readouts + full report.</summary>
public partial class DiagnosticsView : UserControl
{
    private static readonly Brush Cyan = new SolidColorBrush(Color.FromRgb(0x00, 0xD4, 0xFF));
    private static readonly Brush Amber = new SolidColorBrush(Color.FromRgb(0xFF, 0xB0, 0x20));
    private static readonly Brush Red = new SolidColorBrush(Color.FromRgb(0xFF, 0x47, 0x57));

    private DiagnosticsStore? _diag;
    private MemoryStore? _memory;
    private UsageLogger? _usage;

    public DiagnosticsView() => InitializeComponent();

    public void Bind(DiagnosticsStore diag, MemoryStore memory, UsageLogger usage)
    {
        _diag = diag; _memory = memory; _usage = usage;
    }

    public void Refresh()
    {
        if (_diag is null || _memory is null || _usage is null) return;

        var s = _diag.Summarize(DateTime.UtcNow.Date);
        var ok = s.Turns - s.Failures;

        CmdValue.Text = s.Turns.ToString();
        CmdSub.Text = $"{s.RouterHits} local / {s.BrainTurns} brain";

        OkValue.Text = s.Turns > 0 ? $"{100.0 * ok / s.Turns:0}%" : "—";
        OkSub.Text = $"{s.Failures} failed";
        OkValue.Foreground = s.Failures == 0 ? Cyan : s.Failures * 2 >= s.Turns ? Red : Amber;

        LatValue.Text = s.AvgTotalMs > 0 ? $"{s.AvgTotalMs / 1000:0.0}s" : "—";

        SpendValue.Text = $"${_usage.CostToday():0.###}";

        WakeValue.Text = s.WakeFires.ToString();
        WakeSub.Text = $"{s.WakeFalsePositives} false +";
        WakeValue.Foreground = s.WakeFires > 0 && s.WakeFalsePositives * 5 >= s.WakeFires ? Amber : Cyan;

        ReportText.Text = DiagnosticsReport.Build(_diag, _memory, _usage);
    }
}
