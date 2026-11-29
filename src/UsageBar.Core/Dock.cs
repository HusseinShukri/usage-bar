namespace UsageBar.Core;

/// The four screen edges the bar can sit on.
public enum Side { Left, Top, Right, Bottom }

[Flags] public enum Sides { None = 0, Left = 1, Top = 2, Right = 4, Bottom = 8, All = 15 }

public static class SideExtensions
{
    public static Sides Flag(this Side side) => side switch { Side.Left => Sides.Left, Side.Top => Sides.Top, Side.Right => Sides.Right, _ => Sides.Bottom };
    public static bool IsVertical(this Side side) => side is Side.Left or Side.Right;   // the bar runs up and down along a left or right edge
}

/// Which side the bar really uses, and where it goes. All pure, so every rule is unit-tested without a screen.
public static class DockPlanner
{
    private static readonly Side[][] Fallback =
    [
        /* Left   */ [Side.Right, Side.Top, Side.Bottom],
        /* Top    */ [Side.Bottom, Side.Right, Side.Left],
        /* Right  */ [Side.Left, Side.Top, Side.Bottom],
        /* Bottom */ [Side.Top, Side.Right, Side.Left],
    ];

    /// The sides a taskbar (or other docked toolbar) takes: wherever the work area is smaller than the monitor, plus any extra side
    /// (an auto-hiding taskbar leaves the work area untouched, so its edge is passed in separately).
    public static Sides Blocked(Box monitor, Box work, Sides extra = Sides.None)
    {
        var s = extra;
        if (work.Left > monitor.Left) s |= Sides.Left;
        if (work.Top > monitor.Top) s |= Sides.Top;
        if (work.Right < monitor.Right) s |= Sides.Right;
        if (work.Bottom < monitor.Bottom) s |= Sides.Bottom;
        return s;
    }

    /// The side to use now. The ASSIGNED side is what the user chose; it is never changed here, so when the taskbar moves away the
    /// bar returns to it. If every side is blocked (cannot normally happen) the assigned side is used anyway: the bar must stay reachable.
    public static Side Effective(Side assigned, Sides blocked)
    {
        if ((blocked & assigned.Flag()) == 0) return assigned;
        foreach (var s in Fallback[(int)assigned]) if ((blocked & s.Flag()) == 0) return s;
        return assigned;
    }

    public static Sides Free(Sides blocked) => Sides.All & ~blocked;
}

public static class DockGeometry
{
    /// The window rectangle for a bar docked on `side`. `thickness` is the canvas size across the edge (depth), `length` along it.
    /// The bar is positioned by the centre of its full-size length, so a growing or shrinking bar stays around one point. The edge used
    /// is the monitor edge (a free side has no taskbar); the range along the edge is the work area, and the result is kept on the monitor.
    public static Box Place(Side side, double along, Box monitor, Box work, int thickness, int length, int fullLength)
    {
        along = double.IsNaN(along) ? 0.5 : Math.Clamp(along, 0, 1);
        if (side.IsVertical())
        {
            var span = work.Bottom - work.Top;
            var start = work.Top + (int)Math.Round(Math.Max(0, span - fullLength) * along) + (fullLength - length) / 2;
            start = Math.Clamp(start, monitor.Top, Math.Max(monitor.Top, monitor.Bottom - length));
            var x = side == Side.Right ? monitor.Right - thickness : monitor.Left;
            return new Box(x, start, x + thickness, start + length);
        }
        else
        {
            var span = work.Right - work.Left;
            var start = work.Left + (int)Math.Round(Math.Max(0, span - fullLength) * along) + (fullLength - length) / 2;
            start = Math.Clamp(start, monitor.Left, Math.Max(monitor.Left, monitor.Right - length));
            var y = side == Side.Bottom ? monitor.Bottom - thickness : monitor.Top;
            return new Box(start, y, start + length, y + thickness);
        }
    }

    /// The inverse: the 0..1 position along the edge for a bar whose centre is at `centre` (screen coordinate along the edge).
    public static double AlongFor(Side side, int centre, Box work, int fullLength)
    {
        var (a, b) = side.IsVertical() ? (work.Top, work.Bottom) : (work.Left, work.Right);
        var free = (b - a) - fullLength;
        return free <= 0 ? 0.5 : Math.Clamp((centre - fullLength / 2.0 - a) / free, 0, 1);
    }

    public static double DistanceToEdge(Side side, int x, int y, Box monitor) => side switch
    {
        Side.Left => x - monitor.Left, Side.Right => monitor.Right - x, Side.Top => y - monitor.Top, _ => monitor.Bottom - y,
    };

    /// The free edge nearest to the point (ties go to Right, Left, Top, Bottom). Null when no side is free.
    public static Side? NearestFree(int x, int y, Box monitor, Sides free)
    {
        Side? best = null; var bestD = double.MaxValue;
        foreach (var s in new[] { Side.Right, Side.Left, Side.Top, Side.Bottom })
        {
            if ((free & s.Flag()) == 0) continue;
            var d = DistanceToEdge(s, x, y, monitor);
            if (d < bestD) { bestD = d; best = s; }
        }
        return best;
    }

}

/// Several monitors: where one ends and a neighbour begins (a "seam"), the drop is not stopped. All pure; the window asks Windows
/// which monitor is at a point and passes the rectangles in.
public static class Seams
{
    /// The point to ask about: `by` pixels beyond `side` of the monitor, level with (x, y). A monitor there means the side is open.
    public static (int X, int Y) Probe(Side side, int x, int y, Box monitor, int by = 8) => side switch
    {
        Side.Left => (monitor.Left - by, y), Side.Right => (monitor.Right - 1 + by, y),
        Side.Top => (x, monitor.Top - by), _ => (x, monitor.Bottom - 1 + by),
    };

    /// The drop's walls with `side` opened onto a neighbour: that wall moves out to the far side of the neighbour's work area. The
    /// other three walls stay, so the drop can only leave through the seam itself.
    public static Box Extend(Box walls, Side side, Box neighbourWork) => side switch
    {
        Side.Left => walls with { Left = Math.Min(walls.Left, neighbourWork.Left) }, Side.Right => walls with { Right = Math.Max(walls.Right, neighbourWork.Right) },
        Side.Top => walls with { Top = Math.Min(walls.Top, neighbourWork.Top) }, _ => walls with { Bottom = Math.Max(walls.Bottom, neighbourWork.Bottom) },
    };

    /// The centre of a monitor: what is saved to find the bar's monitor again.
    public static (int X, int Y) Centre(Box monitor) => ((monitor.Left + monitor.Right) / 2, (monitor.Top + monitor.Bottom) / 2);
}
