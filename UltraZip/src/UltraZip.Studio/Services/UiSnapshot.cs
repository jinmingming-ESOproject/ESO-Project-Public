using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UltraZip.Studio.Services;

/// <summary>把 WPF 视觉树按 96 DPI 原样渲染成 PNG（--shots 验收截图用）。</summary>
internal static class UiSnapshot
{
    public static void Save(FrameworkElement element, string path)
    {
        element.UpdateLayout();
        // RenderTargetBitmap 会带 Margin 偏移，所以把四边 Margin 也算进画布，避免右/下被裁 26px。
        var m = element.Margin;
        int w = Math.Max(1, (int)Math.Ceiling(element.ActualWidth + m.Left + m.Right));
        int h = Math.Max(1, (int)Math.Ceiling(element.ActualHeight + m.Top + m.Bottom));
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(element);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        using var fs = File.Create(path);
        enc.Save(fs);
    }
}