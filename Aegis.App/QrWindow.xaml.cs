using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using QRCoder;

namespace Aegis.App;

public partial class QrWindow : Window
{
    public QrWindow(string url, bool tailnetReady = true)
    {
        InitializeComponent();
        HintText.Text = tailnetReady
            ? "Scan from your phone on the same tailnet — works on cellular. Token is in the link; keep it private."
            : "⚠ Tailscale isn't up — this link only works on the same Wi-Fi. Start Tailscale on this PC for cellular access.";
        UrlBox.Text = url;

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
        QrImage.Source = image;
    }
}
