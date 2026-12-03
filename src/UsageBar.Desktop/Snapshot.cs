using System.Globalization;
using SkiaSharp;
using UsageBar.Core;
using UsageBar.Desktop.Painting;

namespace UsageBar.Desktop;

/// `--snapshot <prefix> [variant] [scale]`: draws the bar to PNG files without a window, like the Windows app's option of the same
/// name (including Look/Behavior, drop and tray). USAGEBAR_SAFE, USAGEBAR_NONAMES, USAGEBAR_PLACE and
/// USAGEBAR_OUTLINE work as there.
internal static partial class Snapshot
{
    internal static readonly (string Name, float T, float Vel)[] Frames =
    [
        ("collapsed", 0f, 0f), ("early", 0.2f, 0f), ("mid", 0.45f, 0f), ("late", 0.7f, 0f), ("expanded", 1f, 0f), ("peekstop", 0.4f, 0f),
        ("c90", 0.9f, -2f), ("c80", 0.8f, -3f), ("c70", 0.7f, -3f), ("c60", 0.6f, -3f), ("c50", 0.5f, -3f), ("c40", 0.4f, -3f), ("c30", 0.3f, -3f),
        ("flow-open", 0.5f, 4.5f), ("flow-late", 0.85f, 3f), ("overshoot", 1.12f, -1.2f), ("flow-close", 0.5f, -3.5f),
    ];

    internal static int Run(string[] args)
    {
        if (args.Length is < 1 or > 3 || args[0].Length == 0) return 2;
        var variant = args.Length > 1 ? args[1] : "ok";
        var scale = args.Length > 2 && float.TryParse(args[2], CultureInfo.InvariantCulture, out var s) && s is > 0.2f and < 8f ? s : 1.25f;
        try { Write(args[0], variant, scale); return 0; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine("Snapshot failed: " + e.Message);
            return 3;
        }
    }

    internal static void Write(string prefix, string variant, float scale)
    {
        if (WritePanelOrDrop(prefix, variant, scale)) return;
        var slimKind = variant.EndsWith("+slim") ? 1 : variant.EndsWith("+peek") ? 2 : 0;      // any data variant can be drawn in a slim mode
        if (slimKind > 0) variant = variant[..^5];
        var side = Side.Right;
        foreach (var (word, sd) in new[] { ("left", Side.Left), ("top", Side.Top), ("bottom", Side.Bottom) })
            if (variant.StartsWith(word)) { side = sd; variant = variant.Length > word.Length ? variant[word.Length..] : "ok"; }
        var look = variant switch
        {
            "mono" => new SkiaPainter.Look(1f, true), "faded" => new SkiaPainter.Look(0.55f, false), "clear" => new SkiaPainter.Look(0f, false),
            "slim" => new SkiaPainter.Look(1f, false, true), "peek" => new SkiaPainter.Look(1f, false, true, 0.4f), _ => SkiaPainter.Look.Default,
        };
        look = look with { Side = side, Outline = Outline() };
        if (slimKind > 0) look = look with { Slim = true, Peek = slimKind == 2 ? 0.4f : 1f };
        if (Environment.GetEnvironmentVariable("USAGEBAR_SAFE") == "1") look = look with { Safe = true };
        var under = Environment.GetEnvironmentVariable("USAGEBAR_NONAMES");   // 1: numbers only, 2: rings only
        if (under is "1" or "2") look = look with { Names = false, Numbers = under == "1" };
        var data = variant == "reordered"
            ? ProviderView.Select(Demo.Data("limits"), [new ProviderPref { Id = "claude", Order = ["weekly", "session"], Hidden = ["weekly:fable"] }, new ProviderPref { Id = "codex" }])
            : ProviderView.Select(Demo.Data(variant), ProviderView.Normalize(null));
        var m = SkiaPainter.Metrics.For(scale, data, look.Names, look.Numbers, Place(side), safe: look.Safe);
        var forecasts = variant is "ok" or "low" ? new Dictionary<string, string> { ["claude"] = Format.Forecast(TimeSpan.FromHours(25)) } : [];
        foreach (var (name, t, vel) in Frames)
        {
            var (width, height, _) = SkiaPainter.Canvas(m, t, look);
            using var picture = new SKBitmap(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
            SkiaPainter.Draw(picture, m, t, vel, data, true, DateTimeOffset.Now, forecasts, look, crisp: true);
            using var file = File.Create(prefix + "-" + name + ".png");
            picture.Encode(file, SKEncodedImageFormat.Png, 100);
        }
    }

    /// USAGEBAR_OUTLINE=RRGGBB draws the bar with that outline; without it, none.
    private static int Outline() =>
        int.TryParse(Environment.GetEnvironmentVariable("USAGEBAR_OUTLINE"), NumberStyles.HexNumber, null, out var rgb) ? rgb : -1;

    /// USAGEBAR_PLACE=Below|Right|Above|Left, or the older USAGEBAR_BESIDE=1 (to the right, strips only).
    private static TextPlace Place(Side side) =>
        Enum.TryParse<TextPlace>(Environment.GetEnvironmentVariable("USAGEBAR_PLACE"), true, out var place) ? place
        : !side.IsVertical() && Environment.GetEnvironmentVariable("USAGEBAR_BESIDE") == "1" ? TextPlace.Right : TextPlace.Below;
}
