namespace UsageBar.Core;

public readonly record struct Area(float X, float Y, float W, float H)
{
    public float Right => X + W;
    public float Bottom => Y + H;
    public bool Contains(float px, float py) => px >= X && px < Right && py >= Y && py < Bottom;
}

public enum ControlKind { Title, Slider, Segmented, Button, Caption, Chip, Swatch, Pick, Preview, Tiles, IconToggle, Add }

/// One provider as the settings panel lists it: its switch, and the limits it has right now (key and short name).
public sealed record PanelProvider(string Id, string Name, bool Enabled, IReadOnlyList<(string Key, string Label)> Limits);

/// One thing on the settings panel. Bounds is the whole row; Track is the part that reacts (slider line, segment strip).
public sealed record Control(string Id, ControlKind Kind, string Label, Area Bounds, Area Track = default, string[]? Options = null, double Min = 0, double Max = 0, double Step = 1);

/// Where everything on the settings panel sits, in unscaled units. Pure data, so it is tested without a window.
public static class PanelLayout
{
    public const float Width = 372, Pad = 18, Inner = Width - 2 * Pad, PreviewH = 232;
    /// The preview on a screen with room for it: tall enough that the bar in it is drawn about 1.6 times larger, so its text, gauges
    /// and x marks are easy to grab. `PreviewSpare`: the room kept free
    /// under the window for a colour row that opens.
    public const float PreviewMax = 380, PreviewSpare = 40;

    /// How tall the preview is on a screen whose work area is `workUnits` high, when the taller of the two tabs is `tallestTab` high
    /// with the small preview: it takes the room that is left over, never less than the small preview and never more than the large one.
    /// Both tabs get the same height, so the window's top part does not jump when the tab changes.
    public static float PreviewFor(float workUnits, float tallestTab) => Math.Clamp(PreviewH + workUnits - PreviewSpare - tallestTab, PreviewH, PreviewMax);
    public const float ColorTileH = 54;
    public const float ToggleTileH = 70;     // a yes/no tile: its picture and, under it, its name
    public const float PlaceTileH = 68;      // the Position pictures: four near-square tiles, each holding a whole screen, or two
    public const float SmallTileH = 45;      // the picture rows on the Behavior tab: lower, so the tab still fits a 1080p screen at 125%
    public const float TileH = 70;     // a picture tile: picture above, name below
    public static readonly string[] Tabs = ["Look", "Behavior"];

    /// The one settings window. Always: the title, Exit, a live preview of the bar (control "preview": the text can be dragged around
    /// its gauge, a gauge dragged to another place in the order, a ring clicked for its colour, a provider removed with its x) and the
    /// tab strip (control "tab"). Under it one tab at a time: 0 "Look" (what the bar shows and its colours) or 1 "Behavior" (how it
    /// rests, refreshes and moves). Two tabs instead of one page: together they are taller than the screen.
    /// `providers`: the providers in the user's order with the limits detected for each; a new limit or provider shows up by itself.
    /// Ids: "prov:<id>" a provider that is off (a "+" pill in the preview), "limit:<id>:<key>" a limit shown as a ring, "color:<id>:<key>"
    /// its colour dot. `picker`: the colour dot whose choices are open, or null; they appear as a row of eight dots under that provider's
    /// chips, ids "pick:<id>:<place in the palette>:<key>". The bar's outline has the same: "outline" (on or off), "outline:color" its dot,
    /// "outline:pick:<place in BarSettings.OutlineColors>" its choices. `side`: the edge the bar is on. `previewH`: how tall the preview is (see PreviewFor).
    public static (IReadOnlyList<Control> Controls, float Height) Build(IReadOnlyList<PanelProvider>? providers = null, string? picker = null, Side side = Side.Right, int tab = 0, string? update = null, float previewH = PreviewH)
    {
        var list = new List<Control>(); var y = 16f;
        list.Add(new("title", ControlKind.Title, "Usage Bar", new(Pad, y, Inner, 24)));
        // `update`: the version of a newer release, when there is one. A pill in the title row opens its page in the browser.
        if (update is { Length: > 0 }) list.Add(new("update", ControlKind.Button, "Get " + update, new(Pad, y - 1, 34 + 7.4f * update.Length, 26)));
        list.Add(new("exit", ControlKind.Button, "Exit", new(Pad + Inner - 56, y - 1, 56, 26))); y += 36;      // closes the app; small and out of the way, in the title row
        var box = new Area(Pad, y, Inner, previewH);
        list.Add(new("preview", ControlKind.Preview, "", box));
        // A provider that is switched off waits in a corner of the preview as "+ Name": a click puts it back on the bar. (One that is on
        // has a small x on its gauge in the preview.) The corner is one the bar does not use on this edge.
        var ax = side == Side.Left ? box.Right - 10 : box.X + 10; var ay = side == Side.Bottom ? box.Y + 10 : box.Bottom - 10 - 24;
        foreach (var p in providers ?? [])
        {
            if (p.Enabled) continue;
            var aw = 30 + 7.2f * p.Name.Length;
            list.Add(new("prov:" + p.Id, ControlKind.Add, p.Name, new(side == Side.Left ? ax - aw : ax, ay, aw, 24)));
            ax += (side == Side.Left ? -1 : 1) * (aw + 6);
        }
        y += previewH + 8;
        list.Add(new("hint", ControlKind.Caption, "Drag the bar to an edge, its dot to resize, the text or a gauge.", new(Pad, y, Inner, 16))); y += 24;
        list.Add(new("tab", ControlKind.Segmented, "", new(Pad, y, Inner, 32), new(Pad, y, Inner, 32), Tabs)); y += 32 + 12;
        return tab == 1 ? Behavior(list, y) : Look(list, y, providers, picker);
    }

    private static (IReadOnlyList<Control> Controls, float Height) Behavior(List<Control> list, float y)
    {
        // How the bar rests: four small pictures to choose from, instead of a list of names and an "always open" switch.
        list.Add(new("idle", ControlKind.Tiles, "When idle", new(Pad, y, Inner, 22 + TileH), new(Pad, y + 22, Inner, TileH), ["Open", "Gauges", "Slim", "Slim + click"])); y += 22 + TileH + 6;
        // The four scheduled intervals fill the row; the manual command is in the footer.
        list.Add(new("interval", ControlKind.Tiles, "Refresh every", new(Pad, y, Inner, 22 + SmallTileH), new(Pad, y + 22, Inner, SmallTileH), ["1 min", "5 min", "15 min", "30 min"])); y += 22 + SmallTileH + 5;
        // Position: one choice instead of switches, from most free to least. Any screen: the drop can be carried or thrown onto another
        // monitor; This screen: it can be thrown about but stays on its monitor; Keep edge: the bar slides but stays on its edge; Fixed: it does not move.
        list.Add(new("position", ControlKind.Tiles, "Position", new(Pad, y, Inner, 22 + PlaceTileH), new(Pad, y + 22, Inner, PlaceTileH), ["Any screen", "This screen", "Keep edge", "Fixed"])); y += 22 + PlaceTileH + 6;
        // Their names are short on purpose: each must fit under its own tile, on one line, at the size of every other tile name.
        // The four yes/no settings as a row of picture tiles, like the choices above; a tile is lit while its setting is on.
        const float gap = 8, th = ToggleTileH; var tw = (Inner - 3 * gap) / 4; var k = 0;
        foreach (var (id, label) in new[] { ("ontop", "Keep on top"), ("forecast", "Low warning"), ("fullscreen", "Auto-hide"), ("autostart", "Start at login") })
        {
            list.Add(new(id, ControlKind.IconToggle, label, new(Pad + k * (tw + gap), y, tw, th))); k++;
        }
        y += th + 5;
        // How fast the bar opens and closes. Calm is the liquid motion it has always had; Instant has no motion at all.
        list.Add(new("speed", ControlKind.Tiles, "Open and close", new(Pad, y, Inner, 22 + SmallTileH), new(Pad, y + 22, Inner, SmallTileH), ["Calm", "Quick", "Instant"])); y += 22 + SmallTileH + 6;
        // One-shot commands, not modes. Keep the full Reset position label so it can't be read as resetting usage limits.
        const float actionGap = 8, actionW = (Inner - actionGap) / 2, actionH = 45;
        var left = (Width - 2 * actionW - actionGap) / 2;
        list.Add(new("refresh", ControlKind.Button, "Refresh now", new(left, y, actionW, actionH)));
        list.Add(new("reset", ControlKind.Button, "Reset position", new(left + actionW + actionGap, y, actionW, actionH))); y += actionH;
        return (list, y + 4);      // tight: the tab must fit a 1080p screen at 125% without shrinking
    }

    private static (IReadOnlyList<Control> Controls, float Height) Look(List<Control> list, float y, IReadOnlyList<PanelProvider>? providers, string? picker)
    {
        const float inner = Inner;
        // What is written by the gauges, and what the rings count: five small pictures in one row, in two groups.
        const float tgap = 6, group = 18; var ctw = (inner - 4 * tgap - group) / 5;
        list.Add(new("under", ControlKind.Tiles, "Text", new(Pad, y, 3 * ctw + 2 * tgap, 22 + ColorTileH), new(Pad, y + 22, 3 * ctw + 2 * tgap, ColorTileH), ["Names + %", "% only", "None"]));
        var gx = Pad + 3 * (ctw + tgap) - tgap + group;
        list.Add(new("show", ControlKind.Tiles, "Rings show", new(gx, y, 2 * ctw + tgap, 22 + ColorTileH), new(gx, y + 22, 2 * ctw + tgap, ColorTileH), ["Remaining", "Used"]));
        y += 22 + ColorTileH + 10;
        // The colour sets as three tiles showing their real colours.
        list.Add(new("colors", ControlKind.Tiles, "Colors", new(Pad, y, inner, 22 + ColorTileH), new(Pad, y + 22, inner, ColorTileH), ["Standard", "Color-blind safe", "Mono"])); y += 22 + ColorTileH + 10;
        var sw = (inner - 22) / 2; var sx = Pad;
        foreach (var (id, label, min, max) in new[] { ("size", "Size", 60.0, 120.0), ("opacity", "Opacity", 0.0, 100.0) })
        {
            list.Add(new(id, ControlKind.Slider, label, new(sx, y, sw, 44), new(sx + 9, y + 22, sw - 18, 20), null, min, max, 5)); sx += sw + 22;
        }
        y += 52;
        // The line round the bar's body: a chip switches it on and off, its dot opens the colours (as for a ring).
        list.Add(new("outline:title", ControlKind.Caption, "Bar outline", new(Pad, y, inner, 16))); y += 20;
        var ow = (inner - 3 * 6) / 4;
        list.Add(new("outline", ControlKind.Chip, "Outline", new(Pad, y, ow, 24)));
        list.Add(new("outline:color", ControlKind.Swatch, "", new(Pad, y, 22, 24)));
        y += 32;
        if (picker == "outline:color")
        {
            var pw = inner / BarSettings.OutlineColors.Length;
            for (var c = 0; c < BarSettings.OutlineColors.Length; c++) list.Add(new($"outline:pick:{c}", ControlKind.Pick, "", new(Pad + c * pw, y - 4, pw, 30)));
            y += 34;
        }
        if (providers is { Count: > 0 })
        {
            // Which limits each provider on the bar shows as rings. (Providers themselves are added and removed in the preview.)
            foreach (var p in providers)
            {
                if (!p.Enabled || p.Limits.Count < 1) continue;
                list.Add(new("limits:" + p.Id, ControlKind.Caption, p.Name + " rings", new(Pad, y, inner, 16))); y += 20;
                const int perLine = 4; const float gap = 6; var cw = (inner - (perLine - 1) * gap) / perLine;
                for (var k = 0; k < p.Limits.Count; k++)
                {
                    if (k > 0 && k % perLine == 0) y += 30;
                    var cx = Pad + (k % perLine) * (cw + gap);
                    list.Add(new($"limit:{p.Id}:{p.Limits[k].Key}", ControlKind.Chip, p.Limits[k].Label, new(cx, y, cw, 24)));
                    list.Add(new($"color:{p.Id}:{p.Limits[k].Key}", ControlKind.Swatch, "", new(cx, y, 22, 24)));   // the colour dot at the start of the chip; a click opens its colour choices
                }
                y += 32;
                if (picker is not null && p.Limits.FirstOrDefault(l => picker == $"color:{p.Id}:{l.Key}") is { Key: { } openKey })
                {
                    var pw = inner / ProviderView.Palette.Length;
                    for (var c = 0; c < ProviderView.Palette.Length; c++) list.Add(new($"pick:{p.Id}:{c}:{openKey}", ControlKind.Pick, "", new(Pad + c * pw, y - 4, pw, 30)));
                    y += 34;
                }
            }
        }
        return (list, y + 8);
    }

    /// The clickable control at a point, or null. Titles and captions never react.
    public static Control? HitControl(IReadOnlyList<Control> controls, float x, float y)
    {
        for (var i = controls.Count - 1; i >= 0; i--)      // later controls lie on top of earlier ones
        {
            var c = controls[i];
            if (c.Kind is ControlKind.Title or ControlKind.Caption) continue;
            var area = c.Kind is ControlKind.Slider or ControlKind.Segmented or ControlKind.Tiles ? c.Track : c.Bounds;
            if (c.Kind == ControlKind.Slider) area = new Area(c.Bounds.X, c.Track.Y - 6, c.Bounds.W, c.Track.H + 12);   // a generous grab area
            if (!area.Contains(x, y)) continue;
            return c;
        }
        return null;
    }

    public static int SegmentAt(Control segmented, float x)
    {
        var count = segmented.Options!.Length;
        return Math.Clamp((int)((x - segmented.Track.X) / (segmented.Track.W / count)), 0, count - 1);
    }

    /// Slider position to value: snapped to the step and kept inside the range, also when the pointer is dragged past the ends.
    public static double SliderValue(Control slider, float x)
    {
        var fraction = Math.Clamp((x - slider.Track.X) / slider.Track.W, 0f, 1f);
        var raw = slider.Min + fraction * (slider.Max - slider.Min);
        return Math.Clamp(Math.Round(raw / slider.Step) * slider.Step, slider.Min, slider.Max);
    }
}

/// Reads and writes BarSettings by control id, so the panel code never touches fields directly.
public sealed class SettingsModel(BarSettings settings, Func<bool> getAutostart, Action<bool> setAutostart, Func<IReadOnlyList<ProviderUsage>>? usage = null)
{
    /// The providers in the user's order, each with the limits it reports right now.
    public IReadOnlyList<PanelProvider> Providers()
    {
        var data = usage?.Invoke() ?? [];
        return settings.Providers.Select(p => new PanelProvider(p.Id, ProviderView.Known.FirstOrDefault(k => k.Id == p.Id).Name ?? p.Id, p.Enabled,
            (data.FirstOrDefault(u => u.Id == p.Id)?.Windows ?? []).Select(w => (w.Id, w.Label)).ToList())).ToList();
    }

    /// Where the text is written around each gauge, and a provider's place in the order (both set by dragging in the preview).
    public TextPlace Place { get => settings.TextPlace; set => settings.TextPlace = value; }
    public Side Side { get => settings.Side; set => settings.Side = value; }      // the edge asked for; the bar may refuse one that is taken
    /// The version of a newer release, when the daily look found one (see UpdateCheck); null otherwise.
    public string? Update { get; set; }
    /// The tab the settings window shows: 0 Look, 1 Behavior. Remembered, so it opens where it was left.
    public int Tab { get => Math.Clamp(settings.PanelTab, 0, PanelLayout.Tabs.Length - 1); set => settings.PanelTab = Math.Clamp(value, 0, PanelLayout.Tabs.Length - 1); }
    public bool MoveTo(string id, int index) => ProviderView.MoveTo(settings.Providers, id, index);
    /// The limits a provider's gauge shows, inner ring first (for a click on a ring in the preview).
    public IReadOnlyList<string> RingKeys(string id) =>
        ProviderView.Select(usage?.Invoke() ?? [], settings.Providers).FirstOrDefault(u => u.Id == id)?.Shown.Take(ProviderView.MaxSmall).Select(w => w.Id).ToList() ?? [];

    private static (string Provider, string Key) Limit(string id) { var parts = id.Split(':', 3); return parts.Length == 3 ? (parts[1], parts[2]) : ("", ""); }

    /// A colour choice ("pick:..." or "outline:pick:..."): sets that colour. False when it did nothing.
    public bool Press(string id)
    {
        if (OutlinePlace(id) is var chosen and >= 0) { settings.OutlineColor = $"#{BarSettings.OutlineColors[chosen]:X6}"; settings.Outline = true; return true; }   // choosing a colour also switches the outline on
        return Pick(id) is var (pid, place, key) && pid.Length > 0 && ProviderView.SetColor(settings.Providers, pid, key, place);
    }

    /// The parts of a colour choice "pick:<id>:<place>:<key>" (the key may itself contain colons).
    private static (string Provider, int Place, string Key) Pick(string id)
    {
        var parts = id.Split(':', 4);
        return parts.Length == 4 && parts[0] == "pick" && int.TryParse(parts[2], out var place) ? (parts[1], place, parts[3]) : ("", -1, "");
    }

    /// The place in BarSettings.OutlineColors an outline choice "outline:pick:<place>" stands for, or -1.
    private static int OutlinePlace(string id) =>
        id.StartsWith("outline:pick:", StringComparison.Ordinal) && int.TryParse(id.AsSpan(13), out var place) && place >= 0 && place < BarSettings.OutlineColors.Length ? place : -1;
    private int Safe(int rgb) => settings.ColorBlindSafe ? ProviderView.SafeOf(rgb) : rgb;

    /// The colour a choice shows (safe counterpart when that option is on), and whether it is the limit's current colour.
    public int PickTint(string id) => OutlinePlace(id) is var outline and >= 0 ? Safe(BarSettings.OutlineColors[outline]) : Pick(id).Place is var place && place >= 0 && place < ProviderView.Palette.Length
        ? (settings.ColorBlindSafe ? ProviderView.SafePalette[place] : ProviderView.Palette[place]) : 0;
    public bool IsPicked(string id)
    {
        if (OutlinePlace(id) is var outline and >= 0) return settings.OutlineRgb == BarSettings.OutlineColors[outline];
        var (pid, place, key) = Pick(id);
        return place >= 0 && place < ProviderView.Palette.Length
            && ProviderView.TintOf(settings.Providers.FirstOrDefault(p => p.Id == pid), pid, key, IndexOf(pid, key)) == ProviderView.Palette[place];
    }

    private int IndexOf(string pid, string key) =>
        Math.Max(0, (Providers().FirstOrDefault(p => p.Id == pid)?.Limits.Select(l => l.Key).ToList() ?? []).IndexOf(key));

    /// The colour (0xRRGGBB) of the limit a "color:<id>:<key>" or "limit:<id>:<key>" control stands for.
    public int Tint(string id)
    {
        if (id == "outline:color") return Safe(settings.OutlineRgb);
        var (pid, key) = Limit(id);
        var rgb = ProviderView.TintOf(settings.Providers.FirstOrDefault(p => p.Id == pid), pid, key, IndexOf(pid, key));
        return settings.ColorBlindSafe ? ProviderView.SafeOf(rgb) : rgb;
    }

    public double Number(string id) => id switch { "opacity" => settings.OpacityPercent, "size" => settings.SizePercent, _ => 0 };

    public void SetNumber(string id, double value)
    {
        if (id == "opacity") settings.OpacityPercent = (int)value;
        else if (id == "size") settings.SizePercent = (int)value;
        settings.Normalize();
    }

    public int Index(string id) => id switch
    {
        "show" => settings.ShowRemaining ? 0 : 1,
        // 0 always open, 1 gauges, 2 slim edge, 3 slim + click
        "idle" => settings.AlwaysOpen ? 0 : !settings.SlimIdle ? 1 : settings.DetailsOnClick ? 3 : 2,
        "position" => settings.LockPosition ? 3 : settings.LockSide ? 2 : settings.StayOnScreen ? 1 : 0,
        "tab" => Tab,
        "speed" => settings.MotionSpeed,
        "under" => !settings.ShowNumbers ? 2 : settings.LimitNames ? 0 : 1,
        "colors" => settings.MonoColors ? 2 : settings.ColorBlindSafe ? 1 : 0,
        "interval" => Math.Max(0, Array.IndexOf(BarSettings.Intervals, settings.IntervalMinutes)),
        _ => 0,
    };

    public void SetIndex(string id, int index)
    {
        if (id == "show") settings.ShowRemaining = index == 0;
        else if (id == "colors") { settings.MonoColors = index == 2; settings.ColorBlindSafe = index == 1; }
        else if (id == "under") { settings.ShowNumbers = index < 2; settings.LimitNames = index == 0; }
        else if (id == "idle") { settings.AlwaysOpen = index == 0; if (index > 0) { settings.SlimIdle = index >= 2; settings.DetailsOnClick = index == 3; } }   // "open" keeps the resting look it had
        else if (id == "tab") Tab = index;
        else if (id == "speed") settings.MotionSpeed = Math.Clamp(index, 0, 2);
        else if (id == "position") { settings.StayOnScreen = index >= 1; settings.LockSide = index >= 2; settings.LockPosition = index == 3; }
        else if (id == "interval") settings.IntervalMinutes = BarSettings.Intervals[Math.Clamp(index, 0, BarSettings.Intervals.Length - 1)];
    }

    public bool Flag(string id) => id switch
    {
        _ when id.StartsWith("limit:", StringComparison.Ordinal) => Limit(id) is var (pid, key) && !settings.Providers.Any(p => p.Id == pid && p.Hidden.Contains(key)),
        "ontop" => settings.KeepOnTop, "forecast" => settings.ShowForecast, "fullscreen" => settings.HideInFullscreen, "autostart" => getAutostart(),
        "outline" => settings.Outline, _ => false,
    };

    public void Toggle(string id)
    {
        if (id.StartsWith("prov:", StringComparison.Ordinal)) { ProviderView.ToggleProvider(settings.Providers, id[5..]); return; }
        if (id.StartsWith("limit:", StringComparison.Ordinal))
        {
            var (pid, key) = Limit(id);
            ProviderView.ToggleLimit(settings.Providers, pid, key, Providers().FirstOrDefault(p => p.Id == pid)?.Limits.Select(l => l.Key).ToList() ?? []);
            return;
        }
        var now = !Flag(id);
        switch (id)
        {
            case "ontop": settings.KeepOnTop = now; break;
            case "forecast": settings.ShowForecast = now; break;
            case "fullscreen": settings.HideInFullscreen = now; break;
            case "autostart": setAutostart(now); break;
            case "outline": settings.Outline = now; break;
        }
    }

    public string Display(Control c) => c.Kind == ControlKind.Slider ? $"{(int)Number(c.Id)}%" : "";
}
