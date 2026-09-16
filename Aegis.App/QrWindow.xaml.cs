using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QRCoder;

namespace Aegis.App;

public partial class QrWindow : Window
{
    /// <summary>One pairing option: a title, a one-line note, and the token-bearing URL to encode.</summary>
    public sealed record Link(string Title, string Note, string Url);

    // Back-compat single-link ctor (used by the regen-token path).
    public QrWindow(string url, bool tailnetReady = true)
        : this(new[] { new Link("Scan with your phone",
            tailnetReady ? "Works on the same tailnet, incl. cellular." : "⚠ Works only on the same Wi-Fi.", url) })
    { }

    public QrWindow(IReadOnlyList<Link> links)
    {
        InitializeComponent();
        foreach (var link in links)
            Links.Children.Add(BuildBlock(link));
    }

    private static UIElement BuildBlock(Link link)
    {
        var panel = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };

        panel.Children.Add(new TextBlock
        {
            Text = link.Title,
            Foreground = (Brush)Application.Current.FindResource("TextBrush"),
            FontSize = 14, FontWeight = FontWeights.SemiBold,
        });
        panel.Children.Add(new TextBlock
        {
            Text = link.Note,
            Foreground = (Brush)Application.Current.FindResource("TextDimBrush"),
            FontSize = 11, Margin = new Thickness(0, 2, 0, 8), TextWrapping = TextWrapping.Wrap,
        });

        var card = new Border
        {
            Background = Brushes.White, CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10), HorizontalAlignment = HorizontalAlignment.Center,
            Child = new Image { Width = 210, Height = 210, Source = MakeQr(link.Url) },
        };
        panel.Children.Add(card);

        panel.Children.Add(new TextBox
        {
            Text = link.Url, IsReadOnly = true, Margin = new Thickness(0, 8, 0, 0),
            Style = (Style)Application.Current.FindResource("AegisTextBox"),
            TextWrapping = TextWrapping.Wrap,
        });
        return panel;
    }

    private static BitmapImage MakeQr(string url)
    {
        using var generator = new QRCodeGenerator();
        using var data = generator.CreateQrCode(url, QRCodeGenerator.ECCLevel.Q);
        var png = new PngByteQRCode(data).GetGraphic(10);

        var image = new BitmapImage();
        using (var ms = new MemoryStream(png))
        {
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.StreamSource = ms;
            image.EndInit();
        }
        image.Freeze();
        return image;
    }
}
