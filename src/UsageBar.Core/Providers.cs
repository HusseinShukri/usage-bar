namespace UsageBar.Core;

/// What the user chose for one provider: shown or not, and which of its limits stay out of the small view.
/// `Hidden` lists keys to leave out, so a limit that appears later shows up by itself.
public sealed class ProviderPref
{
    public string Id { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public List<string> Hidden { get; set; } = [];
    /// Ring and number colour per limit key, as "#RRGGBB". A limit without an entry uses the provider's default for its place in the list.
    public Dictionary<string, string> Colors { get; set; } = [];
    /// Limit keys in the order they were switched on: the first is the inner ring, each later one a ring further out.
    /// A limit that is not listed (never touched, or newly detected) comes after the listed ones, in the provider's own order.
    public List<string> Order { get; set; } = [];
}

/// Where the names and numbers of a gauge are written in the small view: under it, to its right, above it, or to its left.
public enum TextPlace { Below, Right, Above, Left }

/// Where one provider's gauge and its text ended up in a drawn small view (any one coordinate space): the ring's middle and outer
/// radius, and the box around its text (empty when nothing is written). The settings preview uses it to tell what the pointer is on.
public sealed record SmallHit(string Id, float Cx, float Cy, float R, Area Text);

/// Which providers and limits are drawn, in which order. Pure, so every rule is tested without a screen.
public static class ProviderView
{
    public static readonly (string Id, string Name)[] Known = [("claude", "Claude"), ("codex", "Codex")];
    public const int MaxSmall = 3;   // limits per provider in the small view

    /// The colours a limit can have (0xRRGGBB). Clicking a limit's colour dot in the settings shows them all to pick from.
    public static readonly int[] Palette = [0xE86A3F, 0xFFC94D, 0xFF6FA8, 0x3DDC97, 0x4DD6E8, 0x4DA3FF, 0xB18CFF, 0xF2F2F2];

    /// The same eight places in colours that stay apart for people with red-green (protan, deutan) and blue-yellow (tritan) colour
    /// blindness: the Okabe-Ito set. A colour keeps its place, so the user's choices carry over when the option is switched.
    public static readonly int[] SafePalette = [0xE69F00, 0x56B4E9, 0xCC79A7, 0x009E73, 0xF0E442, 0x0072B2, 0xD55E00, 0xF2F2F2];   // ordered so each provider's three default colours are far apart

    /// A standard colour's colour-blind safe counterpart (anything not in the palette is returned as it is).
    public static int SafeOf(int rgb) => Array.IndexOf(Palette, rgb) is var at && at >= 0 ? SafePalette[at] : rgb;

    /// The default colour of a provider's n-th limit: its brand colour first, then neighbours of it (warm for Claude, cool for the others).
    public static int DefaultTint(string providerId, int index) => Palette[((providerId == "claude" ? 0 : 3) + Math.Max(0, index)) % Palette.Length];

    public static int TintOf(ProviderPref? pref, string providerId, string key, int index) =>
        pref is not null && pref.Colors.TryGetValue(key, out var hex) && ParseHex(hex) is { } rgb ? rgb : DefaultTint(providerId, index);

    internal static int? ParseHex(string? hex) =>
        hex is { Length: 7 } && hex[0] == '#' && int.TryParse(hex.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out var v) ? v : null;

    /// Gives a limit the colour at a place of the palette.
    public static bool SetColor(List<ProviderPref> prefs, string id, string key, int place)
    {
        if (prefs.FirstOrDefault(p => p.Id == id) is not { } pref || place < 0 || place >= Palette.Length || key.Length == 0) return false;
        pref.Colors[key] = "#" + Palette[place].ToString("X6");
        return true;
    }

    /// Radius of the gauge in design units: a little bigger when it holds two or three rings.
    public const float RingBase = 20f, RingStroke = 4.2f, RingPitch = RingStroke + 1.5f;
    /// Outer radius of the gauge in design units. The first ring and the icon never change size; every further limit adds a ring outside.
    public static float RingR(int lines) => RingBase + (Math.Clamp(lines, 1, MaxSmall) - 1) * RingPitch;
    /// Height of a gauge with its small-view text under it.
    public static float SmallTotal(int lines) => 2 * RingR(lines) + 6f + TextH(lines);

    // ---- the small view of one provider: its gauge and the text block next to it --------------------------------------------

    public const float TextGap = 8f;                                             // between a gauge and text written beside it
    public static float RingD(int lines) => 2 * RingR(lines) + RingStroke;       // the gauge from outer edge to outer edge
    public const float NamedTextW = 78f;                                         // room for a limit name and its number
    public static float TextH(int lines) => 18f * Math.Clamp(lines, 1, MaxSmall);
    public static bool Sideways(TextPlace place) => place is TextPlace.Left or TextPlace.Right;

    /// The size of a gauge together with its text, for a text place. Without numbers it is just the gauge.
    /// `numberW`: the room for the numbers when no names are written (see NumberRoom).
    public static (float W, float H) SmallBlock(int lines, bool names, bool numbers, TextPlace place, float numberW = 56f)
    {
        var d = RingD(lines);
        if (!numbers) return (d, d);
        var tw = names ? NamedTextW : numberW;
        return Sideways(place) ? (d + TextGap + tw, Math.Max(d, TextH(lines))) : (Math.Max(d, tw), SmallTotal(lines));
    }

    /// How wide the widest number on the bar is when numbers are written without names ("65%", "100%", "≈8%", "9%!"), in design
    /// units, so the body is no wider than the numbers on it. (It was a fixed 56: with "65%" beside a gauge that left 22 units of
    /// empty body between the number and the edge.) One width for the whole bar, so the gauges stay in one line. Never less than two
    /// digits, so the bar does not change size when a number drops under 10. The widths are those of Segoe UI Bold at 17 units.
    public static float NumberRoom(IReadOnlyList<ProviderUsage> rows, bool remaining = true, bool safe = false)
    {
        const float digit = 9.8f, percent = 14.7f, approx = 12f, mark = 5.6f;
        var widest = 2 * digit + percent;
        foreach (var r in rows)
            foreach (var w in r.Shown)
            {
                var digits = Math.Round(remaining ? w.Remaining : w.Used) >= 100 ? 3 : 2;
                widest = Math.Max(widest, digits * digit + percent + (w.Approx ? approx : 0) + (safe && w.Remaining < 15 ? mark : 0));
            }
        return (float)Math.Ceiling(widest + 1);
    }

    /// Where the middle of the gauge is, measured from the middle of that block.
    public static (float Dx, float Dy) RingOffset(int lines, bool names, bool numbers, TextPlace place, float numberW = 56f)
    {
        if (!numbers) return (0, 0);
        var (w, h) = SmallBlock(lines, names, true, place, numberW); var r = RingR(lines); var d = RingD(lines);
        return place switch { TextPlace.Below => (0, -h / 2 + r), TextPlace.Above => (0, h / 2 - r), TextPlace.Right => (-w / 2 + d / 2, 0), _ => (w / 2 - d / 2, 0) };
    }

    // ---- the bar in the settings preview: it can be dragged to another edge, and a handle on its inner edge sets the size ----

    /// How large the preview draws the bar for a size setting, as a share of the largest (120%). A little gentler than the real ratio (60% draws
    /// at 0.6 of the largest, not 0.5), so the smallest bar can still be read and dragged in the preview.
    public static float PreviewGrow(int sizePercent) => 0.6f + 0.4f * (Math.Clamp(sizePercent, 60, 120) - 60) / 60f;

    /// The size setting for a share of the largest preview bar: the reverse of PreviewGrow, kept between 60 and 120.
    public static int SizeForGrow(float grow) => (int)Math.Round(Math.Clamp(60 + (grow - 0.6f) / 0.4f * 60, 60, 120));

    /// The size the handle asks for: the bar is as thick as the pointer is far from the edge the bar is on. `startDepth`: how thick it
    /// was drawn at `startSize`, when the drag began.
    public static int SizeForDrag(int startSize, float startDepth, float depth) =>
        startDepth <= 0 ? startSize : SizeForGrow(PreviewGrow(startSize) * depth / startDepth);

    /// How far a point is from the edge of the preview box the bar is docked to.
    public static float DepthAt(Area box, Side side, float x, float y) =>
        side switch { Side.Right => box.Right - x, Side.Left => x - box.X, Side.Top => y - box.Y, _ => box.Bottom - y };

    /// Where the size handle sits: the middle of the bar's inner edge (the one away from the screen edge).
    public const float HandleR = 7f;
    public static (float X, float Y) HandleAt(Area bar, Side side) => side switch
    {
        Side.Right => (bar.X, bar.Y + bar.H / 2), Side.Left => (bar.Right, bar.Y + bar.H / 2),
        Side.Top => (bar.X + bar.W / 2, bar.Bottom), _ => (bar.X + bar.W / 2, bar.Y),
    };

    /// The edge a bar dragged inside the preview box asks for: the one the pointer is nearest to, once it is within `reach` of it.
    /// None in the middle of the box, so a bar carried across it does not jump to an edge on the way.
    public static Side? SideAt(Area box, float x, float y, float reach = 60f)
    {
        float l = x - box.X, r = box.Right - x, t = y - box.Y, b = box.Bottom - y; var least = Math.Min(Math.Min(l, r), Math.Min(t, b));
        if (least > reach) return null;
        return least == r ? Side.Right : least == l ? Side.Left : least == t ? Side.Top : Side.Bottom;
    }

    /// What a point in the preview is on, the bar included: the x on a gauge, the size handle ("size"), a text, a gauge, or the bar
    /// itself ("bar"). `bar`: where the bar is drawn (nothing when its width is 0).
    public static (string Kind, string Id)? HitAt(IReadOnlyList<SmallHit> hits, Area bar, Side side, float x, float y, TextPlace? badges = null)
    {
        if (HitAt(hits, x, y, badges: badges) is { Kind: "remove" } gone) return gone;
        if (bar.W > 0)
        {
            var (hx, hy) = HandleAt(bar, side);
            if ((x - hx) * (x - hx) + (y - hy) * (y - hy) <= (HandleR + 4) * (HandleR + 4)) return ("size", "");
        }
        return HitAt(hits, x, y) ?? (bar.W > 0 && bar.Contains(x, y) ? ("bar", "") : null);
    }

    /// The text place a pointer asks for when the text is dragged around its gauge: the side of the gauge the pointer is on.
    public static TextPlace PlaceFor(float dx, float dy) =>
        Math.Abs(dx) > Math.Abs(dy) ? (dx > 0 ? TextPlace.Right : TextPlace.Left) : dy > 0 ? TextPlace.Below : TextPlace.Above;

    /// Which ring of a drawn gauge a point is on: 0 is the inner one. `rings` is how many the gauge has; the hit's radius is its outer edge.
    public static int RingIndexAt(SmallHit hit, float x, float y, int rings)
    {
        rings = Math.Clamp(rings, 1, MaxSmall);
        var unit = hit.R / (RingR(rings) + RingStroke / 2);                       // drawn units per design unit
        var d = MathF.Sqrt((x - hit.Cx) * (x - hit.Cx) + (y - hit.Cy) * (y - hit.Cy)) / unit;
        return Math.Clamp((int)MathF.Round((d - RingBase) / RingPitch), 0, rings - 1);
    }

    /// Where the small x that removes a provider sits on its drawn gauge: on the gauge's rim, at the corner away from its text.
    public const float BadgeR = 7f;
    public static (float X, float Y) BadgeAt(SmallHit h, TextPlace place)
    {
        var k = (h.R + 2) * 0.7071f;
        return (h.Cx + (place == TextPlace.Right ? -k : k), h.Cy + (place == TextPlace.Above ? k : -k));
    }

    /// What a point in a drawn small view is on: a provider's text ("text") or its gauge ("ring"), or nothing. The text wins. With
    /// `badges` (the text place) and more than one provider drawn, the x on each gauge comes first ("remove").
    public static (string Kind, string Id)? HitAt(IReadOnlyList<SmallHit> hits, float x, float y, float slack = 5f, TextPlace? badges = null)
    {
        if (badges is { } place && hits.Count > 1)
            foreach (var h in hits)
            {
                var (bx, by) = BadgeAt(h, place);
                if ((x - bx) * (x - bx) + (y - by) * (y - by) <= (BadgeR + 2) * (BadgeR + 2)) return ("remove", h.Id);
            }
        foreach (var h in hits)
            if (h.Text.W > 0 && new Area(h.Text.X - slack, h.Text.Y - slack, h.Text.W + 2 * slack, h.Text.H + 2 * slack).Contains(x, y)) return ("text", h.Id);
        foreach (var h in hits)
            if ((x - h.Cx) * (x - h.Cx) + (y - h.Cy) * (y - h.Cy) <= (h.R + slack) * (h.R + slack)) return ("ring", h.Id);
        return null;
    }

    /// The place in the order a dragged gauge asks for: before or after the middle between the two gauges, along the line they are
    /// laid out on. -1 when there is only one gauge. `hits` are taken when the drag starts, so the middle does not move under the pointer.
    public static int OrderIndexAt(IReadOnlyList<SmallHit> hits, float x, float y)
    {
        if (hits.Count < 2) return -1;
        var a = hits[0]; var b = hits[1];
        return Math.Abs(b.Cx - a.Cx) >= Math.Abs(b.Cy - a.Cy) ? (x < (a.Cx + b.Cx) / 2 == a.Cx < b.Cx ? 0 : 1) : (y < (a.Cy + b.Cy) / 2 == a.Cy < b.Cy ? 0 : 1);
    }

    /// A usable list from whatever the settings file held: known providers only, each once, missing ones added at the end in the built-in
    /// order (so an old file gives the old behaviour), never a null list, and at least one provider switched on.
    public static List<ProviderPref> Normalize(List<ProviderPref>? prefs)
    {
        var result = new List<ProviderPref>();
        foreach (var p in prefs ?? [])
        {
            if (p?.Id is not { Length: > 0 } id || !Known.Any(k => k.Id == id) || result.Any(r => r.Id == id)) continue;
            p.Hidden = (p.Hidden ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToList();
            p.Order = (p.Order ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct().ToList();
            p.Colors = (p.Colors ?? []).Where(c => ParseHex(c.Value) is not null).ToDictionary(c => c.Key, c => c.Value);
            result.Add(p);
        }
        foreach (var (id, _) in Known) if (result.All(r => r.Id != id)) result.Add(new ProviderPref { Id = id });
        if (result.All(r => !r.Enabled)) result[0].Enabled = true;
        return result;
    }

    /// What the bar holds the moment it starts: the saved numbers, and "Loading" for each provider that has none saved (a first run).
    public static IReadOnlyList<ProviderUsage> Starting(IReadOnlyList<ProviderUsage> saved) =>
        [.. saved, .. Known.Where(k => saved.All(s => s.Id != k.Id)).Select(k => ProviderUsage.Empty(k.Id, k.Name, ProviderStatus.Loading))];

    /// The rows to draw: the providers that are switched on, in the user's order, each with the limits chosen for the small view.
    /// A provider with no login on this PC is left out, unless that would leave nothing to show.
    public static IReadOnlyList<ProviderUsage> Select(IReadOnlyList<ProviderUsage> usage, IReadOnlyList<ProviderPref> prefs)
    {
        var rows = new List<ProviderUsage>();
        foreach (var pref in prefs.Where(p => p.Enabled))
        {
            var name = Known.FirstOrDefault(k => k.Id == pref.Id).Name ?? pref.Id;
            var u = usage.FirstOrDefault(x => x.Id == pref.Id) ?? ProviderUsage.Empty(pref.Id, name, ProviderStatus.NotInstalled);
            var tints = new Dictionary<string, int>();
            for (var i = 0; i < u.Windows.Count; i++) tints.TryAdd(u.Windows[i].Id, TintOf(pref, u.Id, u.Windows[i].Id, i));
            rows.Add(u with { SmallKeys = SmallKeys(u.Windows, pref.Hidden, pref.Order), HiddenKeys = pref.Hidden, Tints = tints });
        }
        var signedIn = rows.Where(r => r.Status != ProviderStatus.NotInstalled || r.HasData).ToList();
        return signedIn.Count > 0 ? signedIn : rows;
    }

    /// Up to three limits for the small view: the ones not hidden (all of them if every one is hidden, so a ring is never empty).
    /// When there are more than three, the tightest one is always among them.
    /// They come out in ring order, inner ring first: the order they were switched on (see ProviderPref.Order).
    private static List<string> SmallKeys(IReadOnlyList<UsageWindow> windows, IReadOnlyList<string> hidden, List<string> order)
    {
        var shown = windows.Where(w => !hidden.Contains(w.Id)).ToList();
        if (shown.Count == 0) shown = windows.ToList();
        if (shown.Count > MaxSmall)
        {
            var tightest = (shown.Where(w => w.Id != "spend").DefaultIfEmpty(shown[0])).MinBy(w => w.Remaining)!;
            var keep = new List<UsageWindow> { tightest };
            keep.AddRange(shown.Where(w => w != tightest).Take(MaxSmall - 1));
            shown = shown.Where(keep.Contains).ToList();     // back in the provider's own order
        }
        return InRingOrder(shown.Select(w => w.Id), order);
    }

    private static List<string> InRingOrder(IEnumerable<string> keys, List<string> order) =>
        keys.Select((k, i) => (k, i)).OrderBy(x => order.IndexOf(x.k) is var at && at >= 0 ? at : int.MaxValue).ThenBy(x => x.i).Select(x => x.k).ToList();

    /// The height of one provider's row in an open side bar, in design units: its gauge with its text plus the same air (RowAir)
    /// every row gets (so the gap between two providers is the same however many lines each has), and at least what the open view
    /// needs to list every limit.
    public static float RowUnits(ProviderUsage r, bool text = true, TextPlace place = TextPlace.Below, bool names = true)
    {
        var open = 21.5f * (2 + r.Listed.Count) + 8f;           // name, one line per limit, one line for the forecast or a status
        return Math.Min(Math.Max(ClosedRowUnits(r, text, place, names), open), 172f);
    }

    /// The row's height while the bar is closed. With rings only it is just the rings and a margin, and grows as the details come out.
    public static float ClosedRowUnits(ProviderUsage r, bool text = true, TextPlace place = TextPlace.Below, bool names = true) =>
        text ? SmallBlock(r.Shown.Count, names, true, place).H + RowAir : RingD(r.Shown.Count) + 24f;

    /// The air a row adds to its gauge and text: half above, half below, so this is also the gap between one provider's text and the
    /// next provider's gauge.
    public const float RowAir = 26f;

    /// How deep a top or bottom strip reaches into the screen, in design units, closed and open. Closed it hugs the gauges and their
    /// text with the same small margin the side bar has (a little more under text, so its last line does not sit on the edge); open it
    /// has room for the tallest details block.
    public static (float Closed, float Open) StripUnits(IReadOnlyList<ProviderUsage> rows, bool text = true, TextPlace place = TextPlace.Below, bool names = true)
    {
        var closed = rows.Select(r => SmallBlock(r.Shown.Count, names, text, place).H).DefaultIfEmpty(60f).Max() + (text && !Sideways(place) ? 26f : 20f);
        var open = rows.Select(r => 21.5f * (2 + r.Listed.Count) + 16f).DefaultIfEmpty(0f).Max();
        return (closed, Math.Min(Math.Max(closed, open), 168f));
    }

    /// How wide one gauge cell is (how far a side bar reaches into the screen, or how long a strip's cell is), in design units: the
    /// widest gauge-with-text plus padding, so the black body is no bigger than what is on it and no text touches its edge.
    public static float CellUnits(IReadOnlyList<ProviderUsage> rows, bool names, bool numbers, TextPlace place = TextPlace.Below, float numberW = 56f)
    {
        var w = rows.Select(r => SmallBlock(r.Shown.Count, names, numbers, place, numberW).W).DefaultIfEmpty(numbers ? names ? NamedTextW : numberW : 44f).Max();
        return Math.Max(60f, w + (!numbers ? 20f : Sideways(place) ? 26f : names ? 22f : 20f));
    }

    // ---- changes made from the settings panel; each returns false when it is refused --------------------------------------

    /// Shows or hides a provider. The last one that is on cannot be switched off: the bar would be empty.
    public static bool ToggleProvider(List<ProviderPref> prefs, string id)
    {
        if (prefs.FirstOrDefault(p => p.Id == id) is not { } pref) return false;
        if (pref.Enabled && prefs.Count(p => p.Enabled) <= 1) return false;
        pref.Enabled = !pref.Enabled;
        return true;
    }

    /// Moves a provider to a place among the ones that are switched on (0 is first). False when it is already there.
    public static bool MoveTo(List<ProviderPref> prefs, string id, int index)
    {
        var shown = prefs.Where(p => p.Enabled).ToList(); var cur = shown.FindIndex(p => p.Id == id);
        if (cur < 0 || shown.Count < 2) return false;
        index = Math.Clamp(index, 0, shown.Count - 1);
        if (index == cur) return false;
        var item = shown[cur]; var target = shown[index];
        prefs.Remove(item);
        prefs.Insert(prefs.IndexOf(target) + (index > cur ? 1 : 0), item);
        return true;
    }

    /// Shows or hides one limit in the small view. The last shown one of the limits the provider has now cannot be hidden.
    public static bool ToggleLimit(List<ProviderPref> prefs, string id, string key, IReadOnlyList<string> detected)
    {
        if (prefs.FirstOrDefault(p => p.Id == id) is not { } pref) return false;
        // Write down the ring order as it is now, so "the newest one goes outside" is well defined for limits that were never touched.
        pref.Order = InRingOrder(detected.Where(k => !pref.Hidden.Contains(k)), pref.Order);
        if (pref.Hidden.Remove(key)) { pref.Order.Remove(key); pref.Order.Add(key); return true; }   // switched on: the new outer ring
        if (pref.Order.Count <= 1) return false;
        pref.Hidden.Add(key); pref.Order.Remove(key);                                                // switched off: the rings outside it move in
        return true;
    }
}
