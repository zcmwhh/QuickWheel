using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using QuickWheel.Native;

namespace QuickWheel.Services;

internal sealed record IconLoadResult(byte[] Png, string Source);

internal static class IconLoader
{
    public static IconLoadResult? TryLoadShellIcon(string parsingName)
    {
        if (string.IsNullOrWhiteSpace(parsingName))
            return null;
        IntPtr bitmap = IntPtr.Zero;
        try
        {
            var loaded = ShellNative.GetShellIconBitmap(parsingName, 128, out _);
            if (loaded is null || loaded.Value == IntPtr.Zero)
                return null;
            bitmap = loaded.Value;

            var source = Imaging.CreateBitmapSourceFromHBitmap(
                bitmap,
                IntPtr.Zero,
                Int32Rect.Empty,
                BitmapSizeOptions.FromEmptyOptions());
            source.Freeze();
            using var stream = new MemoryStream();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            encoder.Save(stream);
            var bytes = stream.ToArray();
            if (bytes.Length == 0)
                return null;
            return new IconLoadResult(bytes, parsingName);
        }
        catch (Exception ex)
        {
            Log.Warn($"提取图标失败 '{parsingName}'：{ex.GetType().Name}: {ex.Message}");
            return null;
        }
        finally
        {
            if (bitmap != IntPtr.Zero)
                NativeMethods.DeleteObject(bitmap);
        }
    }
}

/// <summary>Last-resort, locally drawn initial tile so one broken icon never breaks the wheel.</summary>
internal static class FallbackIcon
{
    private static readonly (Color A, Color B)[] Palette =
    [
        (Color.FromArgb(255, 255, 122, 26), Color.FromArgb(255, 214, 63, 38)),
        (Color.FromArgb(255, 41, 158, 255), Color.FromArgb(255, 30, 90, 210)),
        (Color.FromArgb(255, 40, 196, 154), Color.FromArgb(255, 13, 130, 126)),
        (Color.FromArgb(255, 152, 108, 255), Color.FromArgb(255, 95, 64, 205)),
        (Color.FromArgb(255, 255, 179, 63), Color.FromArgb(255, 222, 112, 26)),
        (Color.FromArgb(255, 83, 194, 255), Color.FromArgb(255, 67, 111, 224)),
    ];

    public static byte[] Create(string displayName)
    {
        var name = string.IsNullOrWhiteSpace(displayName) ? "?" : displayName.Trim();
        var hash = StableHash(name);
        var colors = Palette[(int)(hash % (uint)Palette.Length)];
        var initials = GetInitials(name);

        using var bitmap = new Bitmap(128, 128, PixelFormat.Format32bppArgb);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
        graphics.Clear(Color.Transparent);

        var bounds = new RectangleF(4, 4, 120, 120);
        using var path = RoundedRectangle(bounds, 29);
        using var fill = new LinearGradientBrush(bounds, colors.A, colors.B, 48f);
        graphics.FillPath(fill, path);
        using var border = new Pen(Color.FromArgb(85, 255, 255, 255), 2.2f);
        graphics.DrawPath(border, path);

        var fontSize = initials.Length >= 2 ? 43f : (initials[0] > 127 ? 55f : 55f);
        using var font = new Font("Microsoft YaHei UI", fontSize, System.Drawing.FontStyle.Bold, GraphicsUnit.Pixel);
        using var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var textBrush = new SolidBrush(Color.White);
        graphics.DrawString(initials, font, textBrush, new RectangleF(0, 0, 128, 128), format);

        using var stream = new MemoryStream();
        bitmap.Save(stream, ImageFormat.Png);
        return stream.ToArray();
    }

    private static string GetInitials(string name)
    {
        var elements = new List<string>();
        var enumerator = StringInfo.GetTextElementEnumerator(name);
        while (enumerator.MoveNext())
        {
            var element = enumerator.GetTextElement();
            if (char.IsLetterOrDigit(element, 0))
                elements.Add(element);
        }

        if (elements.Count == 0)
            return "?";
        var first = elements[0];
        if (first[0] > 127)
            return first;

        var parts = name.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 2 && parts[0].Length > 0 && parts[1].Length > 0)
            return string.Concat(char.ToUpperInvariant(parts[0][0]), char.ToUpperInvariant(parts[1][0]));
        return first.ToUpperInvariant();
    }

    private static GraphicsPath RoundedRectangle(RectangleF bounds, float radius)
    {
        var path = new GraphicsPath();
        var diameter = radius * 2f;
        path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
        path.AddArc(bounds.Right - diameter, bounds.Y, diameter, diameter, 270, 90);
        path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - diameter, diameter, diameter, 90, 90);
        path.CloseFigure();
        return path;
    }

    private static uint StableHash(string value)
    {
        unchecked
        {
            var hash = 2166136261u;
            foreach (var ch in value)
            {
                hash ^= ch;
                hash *= 16777619u;
            }
            return hash;
        }
    }
}
