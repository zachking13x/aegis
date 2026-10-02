using System.Windows;

namespace Aegis.App;

/// <summary>TASK-T1: tray-launched view of Marvin's own health report. Read-only.</summary>
public partial class DiagnosticsWindow : Window
{
    private readonly Func<string> _report;

    public DiagnosticsWindow(Func<string> report)
    {
        _report = report;
        InitializeComponent();
        ReportText.Text = _report();
    }

    private void OnRefresh(object sender, RoutedEventArgs e) => ReportText.Text = _report();
    private void OnClose(object sender, RoutedEventArgs e) => Close();
}
