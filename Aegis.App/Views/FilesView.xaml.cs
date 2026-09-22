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
/// Read-only + non-destructive. Styled with the Command Deck palette (DeckUi / DeckStyles.xaml).
/// </summary>
public partial class FilesView : UserControl
{
    private FileIndex? _index;

    private static readonly (string Label, string Path)[] Roots =
    {
        ("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)),
        ("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory)),
        ("Downloads", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads")),
    };

    public FilesView()
    {
        InitializeComponent();
        DeckUi.TrackAll(TitleText, SubtitleText, FoldersTitle, AskTitle);
        foreach (var (label, path) in Roots)
            if (Directory.Exists(path)) FolderList.Children.Add(Row(label, path, isDir: true, showPath: false));
    }

    public void Bind(FileIndex index) => _index = index;

    public void Refresh()
    {
        if (SearchBox.Text.Length == 0) ShowRecent();
    }

    private void OnSearchChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (SearchBox.Text.Trim().Length == 0) { ShowRecent(); return; }

        SectionLabel.Text = DeckUi.Track("MATCHES");
        Results.Children.Clear();
        var hits = _index?.Search(SearchBox.Text.Trim(), 40) ?? [];
        if (hits.Count == 0)
        {
            Results.Children.Add(Empty("No files match that."));
            return;
        }
        foreach (var h in hits) Results.Children.Add(Row(h.Name, h.FullPath, h.IsDir));
    }

    // Newest files, grouped by source folder into collapsible sections you click into.
    private void ShowRecent()
    {
        SectionLabel.Text = DeckUi.Track("RECENT — BY FOLDER");
        Results.Children.Clear();

        var any = false;
        var first = true;
        foreach (var (label, path) in Roots)
        {
            if (!Directory.Exists(path)) continue;
            List<FileInfo> recent;
            try
            {
                recent = new DirectoryInfo(path).EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                    .Where(f => (f.Attributes & FileAttributes.Hidden) == 0)
                    .OrderByDescending(f => f.LastWriteTimeUtc).Take(12).ToList();
            }
            catch { continue; }
            if (recent.Count == 0) continue;
            any = true;

            var body = new StackPanel();
            foreach (var f in recent) body.Children.Add(Row(f.Name, f.FullName, isDir: false, when: f.LastWriteTime));
            Results.Children.Add(DeckUi.Expander(label, recent.Count, body, expanded: first));
            first = false;
        }
        if (!any) Results.Children.Add(Empty("Nothing recent in Documents, Desktop, or Downloads."));
    }

    private Border Row(string name, string path, bool isDir, DateTime? when = null, bool showPath = true)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new TextBlock
        {
            Text = isDir ? "" : "", FontFamily = new FontFamily("Segoe MDL2 Assets"),
            Foreground = DeckUi.Green, FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0),
        };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = name, Foreground = DeckUi.Text, FontSize = 15, TextTrimming = TextTrimming.CharacterEllipsis });
        if (showPath) text.Children.Add(new TextBlock { Text = Path.GetDirectoryName(path) ?? path, Foreground = DeckUi.Dim, FontSize = 12.5, TextTrimming = TextTrimming.CharacterEllipsis });
        var right = new TextBlock
        {
            Text = when is { } w ? w.ToString("MMM d") : "", Foreground = DeckUi.Dim, FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
        };
        Grid.SetColumn(icon, 0); Grid.SetColumn(text, 1); Grid.SetColumn(right, 2);
        g.Children.Add(icon); g.Children.Add(text); g.Children.Add(right);

        var row = new Border
        {
            Background = DeckUi.Well, BorderBrush = DeckUi.Line, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(14, 10, 14, 10), Margin = new Thickness(0, 0, 0, 8),
            Cursor = Cursors.Hand, Child = g, ToolTip = path,
        };
        row.MouseEnter += (_, _) => row.BorderBrush = DeckUi.ActiveBorder;
        row.MouseLeave += (_, _) => row.BorderBrush = DeckUi.Line;
        row.MouseLeftButtonUp += (_, _) => Open(path);
        return row;
    }

    private static void Open(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); } catch { }
    }

    private TextBlock Empty(string text) => new()
    {
        Text = text, Foreground = DeckUi.Dim, FontSize = 14, FontStyle = FontStyles.Italic, Margin = new Thickness(2, 6, 0, 0), TextWrapping = TextWrapping.Wrap,
    };

}
