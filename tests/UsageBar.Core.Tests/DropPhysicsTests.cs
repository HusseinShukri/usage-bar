using Xunit;

namespace UsageBar.Core.Tests;

public class DropPhysicsTests
{
    private static readonly Box Screen = new(0, 0, 2000, 1100);
    private const Sides ThreeFree = Sides.Left | Sides.Top | Sides.Right;   // the taskbar has the bottom

    private static (DropEvent Last, DropPhysics Drop, double Seconds) Fly(DropPhysics d, Sides free, double maxSeconds = 8, double dt = 0.016)
    {
        var t = 0.0;
        while (t < maxSeconds)
        {
            var e = d.Step(dt, Screen, free); t += dt;
            Assert.InRange(d.X, Screen.Left + d.Radius - 0.01, Screen.Right - d.Radius + 0.01);     // never outside, at any step
            Assert.InRange(d.Y, Screen.Top + d.Radius - 0.01, Screen.Bottom - d.Radius + 0.01);
            if (e is DropEvent.Splash or DropEvent.Rest) return (e, d, t);
        }
        return (DropEvent.None, d, t);
    }

    [Fact] public void A_fast_throw_at_a_free_side_splashes_there()
    {
        var (e, d, _) = Fly(new DropPhysics { X = 1000, Y = 500, Vx = -3000 }, ThreeFree);
        Assert.Equal(DropEvent.Splash, e); Assert.Equal(Side.Left, d.HitSide); Assert.Equal(d.Radius, d.X, 3); Assert.Equal(500, d.Y, 1);
    }

    [Fact] public void A_fast_throw_at_the_taskbar_side_bounces_and_never_docks_there()
    {
        var d = new DropPhysics { X = 1000, Y = 800, Vy = 3000 };
        var first = DropEvent.None;
        for (var i = 0; i < 40 && first == DropEvent.None; i++) first = d.Step(0.016, Screen, ThreeFree);
        Assert.Equal(DropEvent.Bounce, first); Assert.Equal(Side.Bottom, d.HitSide); Assert.True(d.Vy < 0);   // going back up
        var (e, end, _) = Fly(d, ThreeFree);
        Assert.NotEqual(Side.Bottom, e == DropEvent.Splash ? end.HitSide : Side.Top);                          // wherever it ends, not in the taskbar side
    }

    [Fact] public void A_slow_drift_into_a_free_side_bounces_and_comes_to_rest()
    {
        var (e, d, _) = Fly(new DropPhysics { X = 200, Y = 500, Vx = -400 }, ThreeFree);
        Assert.Equal(DropEvent.Rest, e); Assert.Equal(0, d.Speed);
    }

    [Fact] public void A_weak_throw_stops_in_the_open_after_about_v_over_friction()
    {
        var (e, d, seconds) = Fly(new DropPhysics { X = 1000, Y = 500, Vx = 700 }, ThreeFree);
        Assert.Equal(DropEvent.Rest, e);
        Assert.InRange(d.X - 1000, 700 / DropPhysics.Friction * 0.9, 700 / DropPhysics.Friction * 1.02);
        Assert.True(seconds < 5);
    }

    [Theory] [InlineData(0.016)] [InlineData(0.05)] [InlineData(0.1)] [InlineData(3.0)]
    public void An_absurdly_fast_throw_cannot_tunnel_through_a_wall(double dt)
    {
        var d = new DropPhysics { X = 1000, Y = 500, Vx = 250000, Vy = -90000 };
        var e = DropEvent.None;
        for (var i = 0; i < 400 && e is not (DropEvent.Splash or DropEvent.Rest); i++)
        {
            e = d.Step(dt, Screen, Sides.None);                 // no free side at all: it can only bounce
            Assert.InRange(d.X, d.Radius - 0.01, 2000 - d.Radius + 0.01); Assert.InRange(d.Y, d.Radius - 0.01, 1100 - d.Radius + 0.01);
        }
        Assert.Equal(DropEvent.Rest, e);
    }

    [Fact] public void Diagonal_throw_into_a_corner_splashes_into_a_free_side_only()
    {
        var (e, d, _) = Fly(new DropPhysics { X = 1700, Y = 800, Vx = 2500, Vy = 2500 }, ThreeFree);   // bottom-right corner: bottom is taken
        Assert.Equal(DropEvent.Splash, e); Assert.Equal(Side.Right, d.HitSide);
    }

    [Fact] public void Held_drop_follows_the_pointer_and_stays_on_the_screen()
    {
        var d = new DropPhysics { X = 100, Y = 100 };
        for (var i = 0; i < 120; i++) d.Follow(900, 600, 0.016, Screen);
        Assert.Equal(900, d.X, 0); Assert.Equal(600, d.Y, 0);
        for (var i = 0; i < 120; i++) d.Follow(5000, -400, 0.016, Screen);          // pointer far outside: the drop stops at the walls
        Assert.Equal(2000 - d.Radius, d.X, 3); Assert.Equal(d.Radius, d.Y, 3);
    }

    [Fact] public void Release_while_following_keeps_the_pointer_speed()
    {
        var d = new DropPhysics { X = 1500, Y = 500 };
        var px = 1500.0;
        for (var i = 0; i < 30; i++) { px -= 40; d.Follow(px, 500, 0.016, Screen); }   // pointer moving left at 2500 px/s
        Assert.InRange(d.Vx, -3200, -1800);
        var (e, end, _) = Fly(d, ThreeFree);
        Assert.Equal(DropEvent.Splash, e); Assert.Equal(Side.Left, end.HitSide);
    }

    [Fact] public void Clamp_brings_a_lost_drop_back_and_handles_a_tiny_screen()
    {
        Assert.Equal((1970.0, 30.0), DropPhysics.ClampInto(9000, -50, 30, Screen));
        Assert.Equal((500.0, 500.0), DropPhysics.ClampInto(500, 500, 30, Screen));
        var (x, y) = DropPhysics.ClampInto(10, 10, 30, new Box(0, 0, 40, 40)); Assert.Equal(30, x); Assert.Equal(30, y);   // does not throw
    }

    [Fact] public void Touching_finds_the_near_free_side_only()
    {
        Assert.Equal(Side.Left, new DropPhysics { X = 50, Y = 500 }.Touching(Screen, ThreeFree, 30));
        Assert.Null(new DropPhysics { X = 1000, Y = 1060 }.Touching(Screen, ThreeFree, 30));     // next to the taskbar side: not offered
        Assert.Null(new DropPhysics { X = 1000, Y = 500 }.Touching(Screen, ThreeFree, 30));
    }

    [Theory] [InlineData(300)] [InlineData(1200)] [InlineData(1900)]
    public void Throw_speed_for_a_distance_is_enough_to_splash(double distance)
    {
        var d = new DropPhysics { X = 30 + distance, Y = 500, Vx = -DropPhysics.ThrowSpeedFor(distance) };
        var (e, end, _) = Fly(d, ThreeFree);
        Assert.Equal(DropEvent.Splash, e); Assert.Equal(Side.Left, end.HitSide);
    }
}
