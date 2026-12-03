using SkiaSharp;
using UsageBar.Core;
using UsageBar.Desktop.Painting;
using Xunit;

namespace UsageBar.Desktop.Tests;

public sealed class SplashRenderingTests
{
    [Theory]
    [InlineData(Side.Left, false)]
    [InlineData(Side.Right, false)]
    [InlineData(Side.Top, false)]
    [InlineData(Side.Bottom, false)]
    [InlineData(Side.Left, true)]
    [InlineData(Side.Right, true)]
    [InlineData(Side.Top, true)]
    [InlineData(Side.Bottom, true)]
    public void Every_spray_oval_submitted_by_the_real_painter_is_finite_at_the_sine_endpoint(Side wall, bool crisp)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(SkiaPainter.DropCanvas(1), SkiaPainter.DropCanvas(1), SKColorType.Bgra8888, SKAlphaType.Premul));
        var look = new SkiaPainter.Look();
        var atEndpoint = 0;
        foreach (var progress in new[] { 0f, .2f, .79f, .8f, .805f, .81f, .85f, 1f })
            SkiaPainter.DrawDrop(bitmap, 1, Demo.Data(), false, look, new(0, 0, progress, wall, false), crisp, oval =>
            {
                if (progress == .8f) atEndpoint++;
                Assert.True(float.IsFinite(oval.Left) && float.IsFinite(oval.Top) && float.IsFinite(oval.Right) && float.IsFinite(oval.Bottom),
                    $"Non-finite spray geometry at splash={progress:R}, wall={wall}, crisp={crisp}: {oval}");
            });
        Assert.True(atEndpoint > 0, "the radius visibility guard must still submit spray ovals at progress 0.8");
    }
}
