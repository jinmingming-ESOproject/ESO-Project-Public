using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using ZXing;
using ZXing.Common;

namespace Eso.Studio.Xts;

/// <summary>二维码图片解码。只接受二维码，不把图片上传到任何地方。</summary>
public static class EsokeyQrDecoder
{
    public static string DecodeFile(string path)
    {
        using var bitmap = new Bitmap(path);
        int width = bitmap.Width;
        int height = bitmap.Height;
        var data = bitmap.LockBits(new Rectangle(0, 0, width, height),
            ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int stride = Math.Abs(data.Stride);
            byte[] rgb = new byte[stride * height];
            Marshal.Copy(data.Scan0, rgb, 0, rgb.Length);
            var reader = new BarcodeReaderGeneric
            {
                AutoRotate = true,
                Options = new DecodingOptions
                {
                    PossibleFormats = new[] { BarcodeFormat.QR_CODE },
                    TryHarder = true,
                },
            };
            var result = reader.Decode(rgb, width, height, RGBLuminanceSource.BitmapFormat.RGB24);
            if (result is null || string.IsNullOrWhiteSpace(result.Text))
                throw new InvalidOperationException(
                    "没有从图片中识别到二维码。请选择清晰、完整的二维码截图。");
            return result.Text;
        }
        finally
        {
            bitmap.UnlockBits(data);
        }
    }
}
