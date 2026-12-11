using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace DeltaCAT.Desktop.Services;

public static class WindowScreenshotService
{
    public static void CaptureToPng(Window window, string outputPngPath, int width = 1280, int height = 840)
    {
        ArgumentNullException.ThrowIfNull(window);
        if (string.IsNullOrWhiteSpace(outputPngPath))
        {
            throw new ArgumentException("Output PNG path is required.", nameof(outputPngPath));
        }

        window.Width = width;
        window.Height = height;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -32000;
        window.Top = -32000;
        window.Show();

        window.Measure(new Size(width, height));
        window.Arrange(new Rect(0, 0, width, height));
        window.UpdateLayout();

        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(window);

        string fullOut = Path.GetFullPath(outputPngPath);
        string? dir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = new FileStream(fullOut, FileMode.Create, FileAccess.Write, FileShare.None);
        encoder.Save(fs);
    }
}
