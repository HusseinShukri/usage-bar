namespace UsageBar.Core;

public enum DropEvent { None, Bounce, Splash, Rest }

/// The bar as a drop of liquid: it follows the pointer while held, flies when thrown, bounces off walls it may not use and splashes into
/// a free edge when it hits it fast enough. Pure maths in screen pixels and seconds, so every rule is tested without a screen.
public sealed class DropPhysics
{
    public const double Friction = 1.4;            // per second: v *= exp(-Friction * dt). A throw travels about v0 / Friction pixels.
    public const double SplashSpeed = 500;         // px/s into a free wall: at or above this it splashes and docks, below it bounces
    public const double Restitution = 0.45;        // speed kept after a bounce
    public const double RestSpeed = 14;            // below this the drop stops
    private static readonly Side[] Walls = [Side.Left, Side.Right, Side.Top, Side.Bottom];   // the order the walls are tried in
    public const double FollowStiffness = 260, FollowDamping = 22;   // while held: a slightly springy follow, so the drop lags and wobbles

    public double X, Y, Vx, Vy, Radius = 30;
    /// The wall of the last Bounce or Splash.
    public Side HitSide { get; private set; }
    public double Speed => Math.Sqrt(Vx * Vx + Vy * Vy);

    /// While the pointer holds the drop. Walls only stop it: nothing splashes while it is held.
    public void Follow(double px, double py, double dt, Box bounds)
    {
        for (var left = Math.Min(dt, 0.1); left > 1e-6;)
        {
            var h = Math.Min(left, 1 / 240.0); left -= h;
            Vx += (FollowStiffness * (px - X) - FollowDamping * Vx) * h; Vy += (FollowStiffness * (py - Y) - FollowDamping * Vy) * h;
            X += Vx * h; Y += Vy * h;
        }
        var (cx, cy) = ClampInto(X, Y, Radius, bounds);
        if (cx != X) Vx = 0;
        if (cy != Y) Vy = 0;
        X = cx; Y = cy;
    }

    /// Free flight. The step is cut into pieces no longer than a quarter of the radius, so even a very fast throw cannot pass through a wall.
    public DropEvent Step(double dt, Box bounds, Sides free)
    {
        var result = DropEvent.None;
        for (var left = Math.Min(dt, 0.1); left > 1e-6;)
        {
            var h = Math.Min(left, 1 / 240.0);
            var speed = Speed;
            if (speed * h > Radius / 4) h = Radius / 4 / speed;
            left -= h;
            var decay = Math.Exp(-Friction * h); Vx *= decay; Vy *= decay;
            X += Vx * h; Y += Vy * h;
            foreach (var side in Walls)
            {
                var (over, into) = side switch
                {
                    Side.Left => (bounds.Left + Radius - X, -Vx), Side.Right => (X - (bounds.Right - Radius), Vx),
                    Side.Top => (bounds.Top + Radius - Y, -Vy), _ => (Y - (bounds.Bottom - Radius), Vy),
                };
                if (over <= 0 || into <= 0) continue;
                (X, Y) = ClampInto(X, Y, Radius, bounds);
                HitSide = side;
                if ((free & side.Flag()) != 0 && into >= SplashSpeed) { Vx = Vy = 0; return DropEvent.Splash; }
                if (side.IsVertical()) { Vx = -Vx * Restitution; Vy *= 0.85; } else { Vy = -Vy * Restitution; Vx *= 0.85; }
                result = DropEvent.Bounce;
            }
        }
        if (Speed < RestSpeed) { Vx = Vy = 0; (X, Y) = ClampInto(X, Y, Radius, bounds); return DropEvent.Rest; }
        return result;
    }

    /// The nearest point where a drop of radius r is fully inside the bounds (a screen change may leave it outside).
    public static (double X, double Y) ClampInto(double x, double y, double r, Box bounds) =>
        (Math.Clamp(x, bounds.Left + r, Math.Max(bounds.Left + r, bounds.Right - r)), Math.Clamp(y, bounds.Top + r, Math.Max(bounds.Top + r, bounds.Bottom - r)));

    /// A free side the drop is touching or nearly touching (within `slack` pixels), nearest first. Used when it is let go next to an edge.
    public Side? Touching(Box bounds, Sides free, double slack)
    {
        Side? best = null; var bestD = double.MaxValue;
        foreach (var side in new[] { Side.Right, Side.Left, Side.Top, Side.Bottom })
        {
            if ((free & side.Flag()) == 0) continue;
            var d = DockGeometry.DistanceToEdge(side, (int)Math.Round(X), (int)Math.Round(Y), bounds) - Radius;
            if (d <= slack && d < bestD) { bestD = d; best = side; }
        }
        return best;
    }

    /// The speed needed to reach a wall `distance` pixels away and still splash into it.
    public static double ThrowSpeedFor(double distance) => (SplashSpeed + 200) + Friction * Math.Max(0, distance) * 1.15;
}
