using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using QuickWheel.Native;
using DrawingColor = System.Drawing.Color;
using DrawingPixelFormat = System.Drawing.Imaging.PixelFormat;
using DrawingSize = System.Drawing.Size;

namespace QuickWheel.UI;

/// <summary>
/// Captures the desktop immediately behind the wheel before the overlay is shown, applies a
/// fast three-pass box blur (a good approximation of a Gaussian blur), and returns a frozen,
/// whitened bitmap that WheelControl draws through its translucent white glass layer. If
/// screen capture is unavailable the wheel falls back to a soft pastel glass gradient.
/// </summary>
internal static class BackdropBlur
{
    public const double CaptureMarginDip = 26.0;

    public static ImageSource? TryCapture(int centerX, int centerY, double extentDip, double dpiScale, out string? error)
    {
        error = null;
        try
        {
            var screenWidth = NativeMethods.GetSystemMetrics(NativeMethods.SM_CXSCREEN);
            var screenHeight = NativeMethods.GetSystemMetrics(NativeMethods.SM_CYSCREEN);
            if (screenWidth <= 0 || screenHeight <= 0)
            {
                error = "屏幕尺寸不可用";
                return null;
            }
            var sidePx = (int)Math.Round(2.0 * extentDip * dpiScale);
            sidePx = Math.Clamp(sidePx, 64, 2048);
            using var raw = new Bitmap(sidePx, sidePx, DrawingPixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(raw))
            {
                graphics.Clear(DrawingColor.FromArgb(255, 232, 241, 252));
                var left = centerX - sidePx / 2;
                var top = centerY - sidePx / 2;
                var sourceX = Math.Max(0, left);
                var sourceY = Math.Max(0, top);
                var sourceRight = Math.Min(screenWidth, left + sidePx);
                var sourceBottom = Math.Min(screenHeight, top + sidePx);
                if (sourceRight > sourceX && sourceBottom > sourceY)
                {
                    graphics.CopyFromScreen(
                        sourceX, sourceY, sourceX - left, sourceY - top,
                        new DrawingSize(sourceRight - sourceX, sourceBottom - sourceY),
                        CopyPixelOperation.SourceCopy);
                }
            }

            var workSide = Math.Clamp(sidePx / 2, 160, 420);
            using var work = new Bitmap(workSide, workSide, DrawingPixelFormat.Format32bppArgb);
            using (var graphics = Graphics.FromImage(work))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.CompositingQuality = CompositingQuality.HighQuality;
                graphics.Clear(DrawingColor.FromArgb(255, 232, 241, 252));
                graphics.DrawImage(raw, new Rectangle(0, 0, workSide, workSide), 0, 0, raw.Width, raw.Height, GraphicsUnit.Pixel);
            }

            var pixelCount = workSide * workSide;
            var red = new byte[pixelCount];
            var green = new byte[pixelCount];
            var blue = new byte[pixelCount];
            var rect = new Rectangle(0, 0, workSide, workSide);
            var data = work.LockBits(rect, ImageLockMode.ReadOnly, DrawingPixelFormat.Format32bppArgb);
            try
            {
                var row = new byte[Math.Abs(data.Stride)];
                for (var y = 0; y < workSide; y++)
                {
                    Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), row, 0, row.Length);
                    for (var x = 0; x < workSide; x++)
                    {
                        var index = y * workSide + x;
                        blue[index] = row[x * 4];
                        green[index] = row[x * 4 + 1];
                        red[index] = row[x * 4 + 2];
                    }
                }
            }
            finally
            {
                work.UnlockBits(data);
            }

            var radius = Math.Max(3, (int)Math.Round(workSide * 14.0 / (extentDip * 2.0)));
            for (var pass = 0; pass < 3; pass++)
            {
                red = BoxBlur(red, workSide, workSide, radius, horizontal: true);
                red = BoxBlur(red, workSide, workSide, radius, horizontal: false);
                green = BoxBlur(green, workSide, workSide, radius, horizontal: true);
                green = BoxBlur(green, workSide, workSide, radius, horizontal: false);
                blue = BoxBlur(blue, workSide, workSide, radius, horizontal: true);
                blue = BoxBlur(blue, workSide, workSide, radius, horizontal: false);
            }

            // Keep almost all of the blurred backdrop's colour: the glass should visibly show
            // the desktop behind it instead of washing out into a flat white disc. The white
            // tint is only a light 10% veil; the center hub, caption pill and icon plates carry
            // their own opaque white backing for readability.
            const double whiteMix = 0.10;
            var stride = workSide * 4;
            var bytes = new byte[stride * workSide];
            for (var i = 0; i < pixelCount; i++)
            {
                var r = (byte)(red[i] + (255 - red[i]) * whiteMix);
                var g = (byte)(green[i] + (255 - green[i]) * whiteMix);
                var b = (byte)(blue[i] + (255 - blue[i]) * whiteMix);
                var offset = i * 4;
                bytes[offset] = b;
                bytes[offset + 1] = g;
                bytes[offset + 2] = r;
                bytes[offset + 3] = 255;
            }

            var bitmap = BitmapSource.Create(workSide, workSide, 96, 96, PixelFormats.Bgr32, null, bytes, stride);
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return null;
        }
    }

    private static byte[] BoxBlur(byte[] source, int width, int height, int radius, bool horizontal)
    {
        var output = new byte[source.Length];
        var window = radius * 2 + 1;
        if (horizontal)
        {
            for (var y = 0; y < height; y++)
            {
                var rowOffset = y * width;
                var sum = 0;
                for (var i = -radius; i <= radius; i++)
                    sum += source[rowOffset + Math.Clamp(i, 0, width - 1)];
                for (var x = 0; x < width; x++)
                {
                    output[rowOffset + x] = (byte)(sum / window);
                    sum -= source[rowOffset + Math.Clamp(x - radius, 0, width - 1)];
                    sum += source[rowOffset + Math.Clamp(x + radius + 1, 0, width - 1)];
                }
            }
        }
        else
        {
            for (var x = 0; x < width; x++)
            {
                var sum = 0;
                for (var i = -radius; i <= radius; i++)
                    sum += source[Math.Clamp(i, 0, height - 1) * width + x];
                for (var y = 0; y < height; y++)
                {
                    output[y * width + x] = (byte)(sum / window);
                    sum -= source[Math.Clamp(y - radius, 0, height - 1) * width + x];
                    sum += source[Math.Clamp(y + radius + 1, 0, height - 1) * width + x];
                }
            }
        }
        return output;
    }
}
