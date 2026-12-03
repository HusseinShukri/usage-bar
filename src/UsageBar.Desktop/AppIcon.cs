using Avalonia.Controls;
using SkiaSharp;

namespace UsageBar.Desktop;

/// The app icon (Icon/AppIcon.ico, embedded) for the window and the tray: decoded once, kept as PNG bytes.
internal static class AppIcon
{
    private static byte[]? _png;

    internal static WindowIcon? Window()
    {
        try
        {
            _png ??= Png();
            return _png is null ? null : new WindowIcon(new MemoryStream(_png));
        }
        catch (Exception e) { Program.Log("app icon", e); return null; }
    }

    private static byte[]? Png()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("AppIcon.ico");
        if (stream is null) return null;
        using var bitmap = SKBitmap.Decode(stream);
        if (bitmap is null) return null;
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }
}
