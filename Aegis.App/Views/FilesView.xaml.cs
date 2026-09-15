using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Aegis.Core.Tools;

namespace Aegis.App.Views;

/// <summary>
/// The Files tab — search your files by name (fuzzy, via the same index the launcher uses) or open something
/// recently changed in your common folders. Click a row to open it (default app; Explorer for a folder).
/// Read-only + non-destructive. Styled by the shared theme brushes, so it matches the Command Deck.
/// </summary>
public partial class FilesView : UserControl
{
    private FileIndex? _index;

    public FilesView() => InitializeComponent();

    public void Bind(FileIndex index) => _index = index;

    public void Refresh()
    {
        if (SearchBox.Text.Length == 0) ShowRecent();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (SearchBox.Text.Trim().Length == 0) { ShowRecent(); return; }

        SectionLabel.Text = "MATCHES";
        Results.Children.Clear();
        var hits = _index?.Search(SearchBox.Text.Trim(), 40) ?? [];
        if (hits.Count == 0)
        {
            Results.Children.Add(Empty("No files match that."));
            return;
        }
        foreach (var h in hits) Results.Children.Add(Row(h.Name, h.FullPath, h.IsDir));
    }

    // Newest files across the user's common folders.
    private void ShowRecent()
    {
        SectionLabel.Text = "RECENT";
        Results.Children.Clear();
        var roots = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"),
        };
        var files = new List<FileInfo>();
        foreach (var r in roots.Where(Directory.Exists))
        {
            try { files.AddRange(new DirectoryInfo(r).EnumerateFiles("*", SearchOption.TopDirectoryOnly)); }
            catch { /* skip unreadable roots */ }
        }
        var recent = files
            .Where(f => (f.Attributes & FileAttributes.Hidden) == 0)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .Take(20)
            .ToList();

        if (recent.Count == 0) { Results.Children.Add(Empty("Nothing recent in Documents, Desktop, or Downloads.")); return; }
        foreach (var f in recent) Results.Children.Add(Row(f.Name, f.FullName, isDir: false, when: f.LastWriteTime));
    }

    private Border Row(string name, string path, bool isDir, DateTime? when = null)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new TextBlock
        {
            Text = isDir ? "" : "", FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Foreground = B("AccentBrush"), FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0),
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, Foreground = B("TextBrush"), FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis });
        text.Children.Add(new TextBlock { Text = Path.GetDirectoryName(path) ?? path, Foreground = B("TextDimBrush"), FontSize = 11, TextTrimming = TextTrimming.CharacterEllipsis });
        var right = new TextBlock
        {
            Text = when is { } w ? w.ToString("MMM d") : "", Foreground = B("TextDimBrush"), FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
        };
        Grid.SetColumn(icon, 0); Grid.SetColumn(text, 1); Grid.SetColumn(right, 2);
        g.Children.Add(icon); g.Children.Add(text); g.Children.Add(right);

        var row = new Border
        {
            Background = B("BgSurfaceBrush"), BorderBrush = Frozen("#15281C"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 9, 14, 9), Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand, Child = g,
        };
        row.MouseLeftButtonUp += (_, _) => Open(path);
        return row;
    }

    private static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
    }

    private TextBlock Empty(string text) => new()
    {
        Text = text, Foreground = B("TextDimBrush"), FontSize = 12.5, Margin = new Thickness(2, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
    };

    private static Brush B(string key) => (Brush)Application.Current.FindResource(key);
    private static Brush Frozen(string hex) { var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); b.Freeze(); return b; }
}
