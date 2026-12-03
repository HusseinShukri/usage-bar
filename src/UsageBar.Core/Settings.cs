using System.Text.Json;

namespace UsageBar.Core;

public sealed class BarSettings
{
    public static readonly int[] Intervals = [1, 5, 15, 30];

    public int IntervalMinutes { get; set; } = 5;
    /// Bar size as a percent of the original design (60 to 120).
    public int SizePercent { get; set; } = 85;
    /// How solid the black body is (0 to 100). Text and rings stay fully opaque; at 0 the body is invisible but still reacts to the pointer.
    public int OpacityPercent { get; set; } = 100;
    public bool KeepOnTop { get; set; } = true;
    public bool AlwaysOpen { get; set; }
    public bool MonoColors { get; set; }
    /// Use colours that stay apart for colour-blind people, and mark a nearly used-up limit with a broken ring and a "!" as well as red.
    public bool ColorBlindSafe { get; set; }
    /// With several limits in the small view: show each limit's name beside its number. Off: only the numbers, in their ring's colour.
    public bool LimitNames { get; set; } = true;
    /// Show the percentages under the gauges in the small view. Off: rings only.
    public bool ShowNumbers { get; set; } = true;
    /// On the top or bottom edge: write the numbers beside the gauges instead of under them (a shallower strip).
    public bool NumbersBeside { get; set; }   // old files only: read once and turned into TextPlace.Right
    /// The tab the settings window was left on (0 Look, 1 Behavior).
    public int PanelTab { get; set; }
    /// A thin coloured line round the bar's black body.
    public bool Outline { get; set; } = true;
    /// Its colour, "#RRGGBB": one of OutlineColors.
    public string OutlineColor { get; set; } = "#FF3B30";
    /// The colours the outline can have: red first (the default), then the ring colours.
    public static readonly int[] OutlineColors = [0xFF3B30, .. ProviderView.Palette];
    [System.Text.Json.Serialization.JsonIgnore] public int OutlineRgb => ProviderView.ParseHex(OutlineColor) ?? OutlineColors[0];
    /// The outline as the bar draws it: -1 when it is off; the colour-blind safe counterpart when that option is on.
    [System.Text.Json.Serialization.JsonIgnore] public int OutlineTint => !Outline ? -1 : ColorBlindSafe ? ProviderView.SafeOf(OutlineRgb) : OutlineRgb;
    /// Where the names and numbers are written around each gauge in the small view.
    public TextPlace TextPlace { get; set; } = TextPlace.Below;
    /// When idle, show only a thin black sliver on the screen edge (like a notch); the gauges appear when the pointer is on it.
    public bool SlimIdle { get; set; }
    /// With SlimIdle: hovering shows only the gauges (no details); a click opens the details, another click goes back to the gauges.
    public bool DetailsOnClick { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public double SizeFactor => SizePercent / 100.0;
    public bool ShowRemaining { get; set; } = true;
    public bool HideInFullscreen { get; set; } = true;
    public bool BarVisible { get; set; } = true;
    public bool LockPosition { get; set; }
    public bool ShowForecast { get; set; } = true;
    /// Position along the assigned edge: 0 = start (top, or left on a top/bottom edge), 1 = end. 0.5 is the middle. (Name kept from when only the right edge existed.)
    public double TopFraction { get; set; } = 0.5;
    /// The side the user ASSIGNED. The bar uses it whenever it is free; if the taskbar sits there it uses a fallback side but this value stays.
    public Side Side { get; set; } = Side.Right;
    /// The monitor the bar is on: the centre of that monitor, in screen pixels. Null: the main one. When no monitor is at that point
    /// (it was unplugged) the bar uses the main one and these stay, so it goes back when the monitor returns.
    public int? ScreenX { get; set; }
    public int? ScreenY { get; set; }
    /// The drop stays on the monitor it is on: thrown at an edge shared with another monitor it bounces or docks, as on any other edge.
    /// Off: it can be carried or thrown onto another monitor. (On is how the bar behaved while it only knew the main monitor.)
    public bool StayOnScreen { get; set; } = true;
    /// How fast the bar opens and closes: 0 calm (about a second, the liquid motion), 1 quick (about a third of a second), 2 instant (no motion).
    public int MotionSpeed { get; set; }
    /// Keep the bar on its assigned side: it can still slide along the edge but cannot be dragged or tossed to another side.
    public bool LockSide { get; set; }

    /// Which providers are shown, in which order, and which of their limits stay out of the small view. Empty in old files: all, built-in order.
    public List<ProviderPref> Providers { get; set; } = [];

    public BarSettings Normalize()
    {
        if (ProviderView.ParseHex(OutlineColor) is null) OutlineColor = $"#{OutlineColors[0]:X6}";
        Providers = ProviderView.Normalize(Providers);
        // The old switch only worked on the top and bottom edges: carry it over only for a bar that is there, so a side bar keeps its look.
        if (NumbersBeside) { if (TextPlace == TextPlace.Below && Enum.IsDefined(Side) && !Side.IsVertical()) TextPlace = TextPlace.Right; NumbersBeside = false; }
        if (!Enum.IsDefined(TextPlace)) TextPlace = TextPlace.Below;
        if (!Intervals.Contains(IntervalMinutes)) IntervalMinutes = 5;
        SizePercent = Math.Clamp(SizePercent, 60, 120);
        MotionSpeed = Math.Clamp(MotionSpeed, 0, 2);
        OpacityPercent = Math.Clamp(OpacityPercent, 0, 100);
        if (!Enum.IsDefined(Side)) Side = Side.Right;
        if (ScreenX is null || ScreenY is null) ScreenX = ScreenY = null;      // both or neither
        TopFraction = double.IsNaN(TopFraction) ? 0.5 : Math.Clamp(TopFraction, 0, 1);
        return this;
    }

    public static BarSettings Load(string path)
    {
        try { return (JsonSerializer.Deserialize(File.ReadAllText(path), SettingsJson.Default.BarSettings) ?? new()).Normalize(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new BarSettings().Normalize(); }
    }

    public void Save(string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            AtomicFile.WriteText(path, JsonSerializer.Serialize(this, SettingsJson.Default.BarSettings));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
