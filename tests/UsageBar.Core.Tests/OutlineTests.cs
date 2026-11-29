using Xunit;

namespace UsageBar.Core.Tests;

public class OutlineTests
{
    private static SettingsModel Model(BarSettings s) => new(s, () => false, _ => { });

    [Fact]
    public void OutlineIsOnAndRedUntilChanged()
    {
        var s = new BarSettings().Normalize();
        Assert.True(s.Outline); Assert.Equal(0xFF3B30, s.OutlineTint); Assert.Equal(0xFF3B30, BarSettings.OutlineColors[0]);
        var m = Model(s);
        Assert.True(m.Flag("outline")); Assert.Equal(0xFF3B30, m.Tint("outline:color")); Assert.True(m.IsPicked("outline:pick:0"));
        m.Toggle("outline");
        Assert.False(s.Outline); Assert.Equal(-1, s.OutlineTint);                       // off: the bar draws no line
        Assert.Equal(0xFF3B30, m.Tint("outline:color"));                                // its dot still shows the colour it would have
    }

    [Fact]
    public void ChoosingAColourSwitchesTheOutlineOn()
    {
        var s = new BarSettings { Outline = false }.Normalize(); var m = Model(s);
        Assert.True(m.Press("outline:pick:4"));
        Assert.True(s.Outline); Assert.Equal(ProviderView.Palette[3], s.OutlineTint);   // place 0 is red, then the ring colours in their order
        Assert.True(m.IsPicked("outline:pick:4")); Assert.False(m.IsPicked("outline:pick:0"));
        Assert.False(m.Press("outline:pick:99")); Assert.Equal(ProviderView.Palette[3], s.OutlineRgb);
        s.ColorBlindSafe = true;
        Assert.Equal(ProviderView.SafePalette[3], s.OutlineTint); Assert.Equal(ProviderView.SafePalette[3], m.PickTint("outline:pick:4"));
    }

    [Fact]
    public void OutlineIsSavedAndABrokenColourFallsBackToRed()
    {
        var folder = Directory.CreateTempSubdirectory("usagebar-outline-test-");
        var file = Path.Combine(folder.FullName, "settings.json");
        try
        {
            // a file written by an older version: it knows nothing of the outline and still names settings that are gone
            File.WriteAllText(file, "{\"SizePercent\":95,\"PanelTheme\":1,\"Playful\":true,\"LockSide\":true}");
            var s = BarSettings.Load(file);
            Assert.Equal(95, s.SizePercent); Assert.True(s.LockSide); Assert.True(s.Outline); Assert.Equal(0xFF3B30, s.OutlineRgb);
            Model(s).Press("outline:pick:2"); s.Outline = false; s.Save(file);
            s = BarSettings.Load(file);
            Assert.False(s.Outline); Assert.Equal(ProviderView.Palette[1], s.OutlineRgb);
            Assert.DoesNotContain("PanelTheme", File.ReadAllText(file)); Assert.DoesNotContain("Playful", File.ReadAllText(file));
            s.OutlineColor = "red"; Assert.Equal("#FF3B30", s.Normalize().OutlineColor);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public void LookTabHasTheOutlineChipItsDotAndItsChoices()
    {
        var closed = PanelLayout.Build(null, null, Side.Right, 0);
        var chip = Assert.Single(closed.Controls, c => c.Id == "outline"); var dot = Assert.Single(closed.Controls, c => c.Id == "outline:color");
        Assert.Equal(ControlKind.Chip, chip.Kind); Assert.Equal(ControlKind.Swatch, dot.Kind);
        Assert.Equal("outline:color", PanelLayout.HitControl(closed.Controls, dot.Bounds.X + 10, dot.Bounds.Y + 12)?.Id);     // the dot lies on the chip and wins
        Assert.Equal("outline", PanelLayout.HitControl(closed.Controls, chip.Bounds.Right - 10, chip.Bounds.Y + 12)?.Id);
        Assert.DoesNotContain(closed.Controls, c => c.Kind == ControlKind.Pick);
        var open = PanelLayout.Build(null, "outline:color", Side.Right, 0);
        var picks = open.Controls.Where(c => c.Kind == ControlKind.Pick).ToList();
        Assert.Equal(BarSettings.OutlineColors.Length, picks.Count); Assert.Equal("outline:pick:0", picks[0].Id);
        Assert.True(open.Height > closed.Height); Assert.True(picks[^1].Bounds.Right <= PanelLayout.Pad + PanelLayout.Inner + 0.01f);
        Assert.DoesNotContain(PanelLayout.Build(null, null, Side.Right, 1).Controls, c => c.Id.StartsWith("outline"));   // not on Behavior
    }

    [Fact]
    public void PositionHasFourChoicesAndTheWindowHasNoThemeSwitch()
    {
        foreach (var tab in new[] { 0, 1 }) Assert.DoesNotContain(PanelLayout.Build(null, null, Side.Right, tab).Controls, c => c.Id is "theme" or "close");
        var position = Assert.Single(PanelLayout.Build(null, null, Side.Right, 1).Controls, c => c.Id == "position");
        Assert.Equal(["Any screen", "This screen", "Keep edge", "Fixed"], position.Options!);
        var s = new BarSettings(); var m = Model(s);
        for (var i = 0; i < 4; i++) { m.SetIndex("position", i); Assert.Equal(i, m.Index("position")); }
        Assert.True(s.LockPosition && s.LockSide && s.StayOnScreen);
    }
}
