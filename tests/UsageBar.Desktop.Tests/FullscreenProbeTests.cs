using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using UsageBar.Core;
using UsageBar.Desktop;
using Xunit;

namespace UsageBar.Desktop.Tests;

public class CoversTests
{
    private static readonly Box Monitor = new(0, 0, 1920, 1080);

    [Fact] public void ExactFitCovers() => Assert.True(FullscreenRules.Covers(Monitor, Monitor));
    [Fact] public void LargerWindowCovers() => Assert.True(FullscreenRules.Covers(new(-8, -8, 1928, 1088), Monitor));
    [Fact] public void TwoPixelsShortStillCovers() => Assert.True(FullscreenRules.Covers(new(2, 2, 1918, 1078), Monitor));
    [Fact] public void ThreePixelsShortDoesNot() => Assert.False(FullscreenRules.Covers(new(0, 3, 1920, 1080), Monitor));

    [Fact] public void MaximizedBelowMacMenuBarDoesNotCount() => Assert.False(FullscreenRules.Covers(new(0, 25, 1920, 1080), Monitor));
    [Fact] public void MaximizedAboveLinuxBottomPanelDoesNotCount() => Assert.False(FullscreenRules.Covers(new(0, 0, 1920, 1048), Monitor));
    [Fact] public void MaximizedBesideSideDockDoesNotCount() => Assert.False(FullscreenRules.Covers(new(64, 0, 1920, 1080), Monitor));

    [Fact]
    public void FullscreenOnTheOtherMonitorDoesNotCover()
    {
        var right = new Box(1920, 0, 4480, 1440);
        Assert.False(FullscreenRules.Covers(right, Monitor));
        Assert.True(FullscreenRules.Covers(right, right));
    }

    [Fact] public void SpanningBothMonitorsCovers() => Assert.True(FullscreenRules.Covers(new(0, 0, 4480, 1440), Monitor));
    [Fact] public void MonitorLeftOfPrimaryWithNegativeOrigin() => Assert.True(FullscreenRules.Covers(new(-2560, -360, 0, 1080), new(-2560, -360, 0, 1080)));

    [Theory]
    [InlineData(0, 0, 0, 0)]
    [InlineData(10, 10, 5, 20)]
    [InlineData(10, 10, 20, 10)]
    [InlineData(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue)]
    public void ImplausibleWindowNeverCovers(int l, int t, int r, int b)
    {
        Assert.False(FullscreenRules.Covers(new(l, t, r, b), Monitor));
        Assert.False(FullscreenRules.Covers(Monitor, new(l, t, r, b)));
    }

    [Fact] public void NegativeToleranceNeverCovers() => Assert.False(FullscreenRules.Covers(Monitor, Monitor, -1));

    [Fact]
    public void ExtremeCoordinatesDoNotOverflow()
    {
        var edge = new Box(int.MaxValue - 100, int.MaxValue - 100, int.MaxValue, int.MaxValue);
        Assert.True(FullscreenRules.Covers(edge, edge));
        var low = new Box(int.MinValue, int.MinValue, int.MinValue + 100, int.MinValue + 100);
        Assert.True(FullscreenRules.Covers(low, low));
        Assert.False(FullscreenRules.Covers(low, edge));
    }

    [Fact]
    public void WithZeroToleranceAgreesWithCoreFullscreenCovers()
    {
        int[] edges = [-10, -1, 0, 1, 10];
        var checkedCases = 0;
        foreach (var dl in edges) foreach (var dt in edges) foreach (var dr in edges) foreach (var db in edges)
        {
            var w = new Box(Monitor.Left + dl, Monitor.Top + dt, Monitor.Right + dr, Monitor.Bottom + db);
            Assert.Equal(UsageBar.Core.Fullscreen.Covers(w, Monitor, "SomeAppWindow"), FullscreenRules.Covers(w, Monitor, 0));
            checkedCases++;
        }
        Assert.Equal(625, checkedCases);
    }

    [Fact]
    public void ToleranceOnlyLoosensNeverTightens()
    {
        var rng = new Random(7);
        for (var i = 0; i < 2000; i++)
        {
            var w = new Box(rng.Next(-20, 20), rng.Next(-20, 20), 1920 + rng.Next(-20, 20), 1080 + rng.Next(-20, 20));
            if (FullscreenRules.Covers(w, Monitor, 0)) Assert.True(FullscreenRules.Covers(w, Monitor));
        }
    }
}

public class UnitsTests
{
    [Fact] public void PointsPerUnitOneIsIdentity() => Assert.Equal(new Box(-1512, -982, 0, 0), FullscreenRules.ToMacPoints(new(-1512, -982, 0, 0), 1.0));

    [Fact]
    public void RetinaPixelsToPoints()
    {
        Assert.Equal(new Box(0, 0, 1512, 982), FullscreenRules.ToMacPoints(new(0, 0, 3024, 1964), 0.5));
        Assert.Equal(new Box(1512, -100, 3432, 980), FullscreenRules.ToMacPoints(new(3024, -200, 6864, 1960), 0.5));
    }

    [Fact]
    public void FractionalScaleRoundsToNearest()
    {
        // 1.5x: 2880x1620 px -> 1920x1080 pt; odd pixel edges land on the nearest point.
        Assert.Equal(new Box(0, 0, 1920, 1080), FullscreenRules.ToMacPoints(new(0, 0, 2880, 1620), 1 / 1.5));
        Assert.Equal(new Box(1, 1, 1921, 1079), FullscreenRules.ToMacPoints(new(1, 1, 2881, 1619), 1 / 1.5));   // 0.67, 1920.67, 1079.33
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(-0.5)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void InvalidScaleGivesEmptyBox(double s) => Assert.False(FullscreenRules.Plausible(FullscreenRules.ToMacPoints(new(0, 0, 100, 100), s)));

    [Fact] public void HugeScaleClampsInsteadOfOverflowing() => Assert.Equal(int.MaxValue, FullscreenRules.ToMacPoints(new(0, 0, 1_000_000, 10), 1e6).Right);

    [Fact] public void CGRectIntegral() => Assert.Equal(new Box(0, -25, 1512, 957), FullscreenRules.FromCGRect(0, -25, 1512, 982));
    [Fact] public void CGRectRoundsOutwards() => Assert.Equal(new Box(10, 20, 111, 221), FullscreenRules.FromCGRect(10.5, 20.25, 100.25, 200.5));
    [Fact] public void CGRectNegativeFractionsRoundOutwards() => Assert.Equal(new Box(-11, -1, 0, 0), FullscreenRules.FromCGRect(-10.5, -0.5, 10.5, 0.5));

    [Theory]
    [InlineData(double.NaN, 0, 10, 10)]
    [InlineData(0, double.NegativeInfinity, 10, 10)]
    [InlineData(0, 0, -1, 10)]
    [InlineData(0, 0, 10, double.PositiveInfinity)]
    public void BadCGRectIsEmpty(double x, double y, double w, double h) => Assert.Equal(default, FullscreenRules.FromCGRect(x, y, w, h));

    [Fact] public void CGRectBeyondIntRangeClamps() => Assert.Equal(int.MaxValue, FullscreenRules.FromCGRect(0, 0, 1e12, 1).Right);

    [Fact] public void X11BoxFromOriginAndSize() => Assert.Equal(new Box(1920, 0, 4480, 1440), FullscreenRules.X11WindowBox(1920, 0, 2560, 1440));
    [Fact] public void X11ZeroSizeIsEmpty() => Assert.False(FullscreenRules.Plausible(FullscreenRules.X11WindowBox(0, 0, 0, 1080)));
    [Fact] public void X11AbsurdSizeIsEmpty() => Assert.False(FullscreenRules.Plausible(FullscreenRules.X11WindowBox(0, 0, uint.MaxValue, 1080)));
    [Fact] public void X11NegativeOrigin() => Assert.Equal(new Box(-1080, -200, 0, 1720), FullscreenRules.X11WindowBox(-1080, -200, 1080, 1920));
}

public class MacRulesTests
{
    private const int Own = 4242;
    private static readonly Box Monitor = new(0, 0, 1512, 982);
    private static MacWindow App(Box bounds, int pid = 100, int layer = 0, bool system = false, double alpha = 1) => new(layer, pid, system, alpha, bounds);

    [Theory]
    [InlineData("Window Server", true)]
    [InlineData("Dock", true)]
    [InlineData("Dock\0\0garbage", true)]
    [InlineData("dock", false)]
    [InlineData("Docker", false)]
    [InlineData("Dock ", false)]
    [InlineData("WindowServer", false)]
    [InlineData("Safari", false)]
    [InlineData("", false)]
    public void SystemOwners(string owner, bool expected) => Assert.Equal(expected, FullscreenRules.IsSystemOwner(System.Text.Encoding.UTF8.GetBytes(owner)));

    [Fact] public void NormalAppWindowCounts() => Assert.True(FullscreenRules.CountsOnMac(App(new(10, 40, 800, 600)), Own));
    [Fact] public void OtherLayersDoNotCount() { Assert.False(FullscreenRules.CountsOnMac(App(Monitor, layer: 3), Own)); Assert.False(FullscreenRules.CountsOnMac(App(Monitor, layer: 25), Own)); Assert.False(FullscreenRules.CountsOnMac(App(Monitor, layer: -2147483623), Own)); }
    [Fact] public void OwnNormalWindowParticipatesInForegroundOrdering() => Assert.True(FullscreenRules.CountsOnMac(App(Monitor, pid: Own), Own));

    [Fact]
    public void OwnNormalForegroundWindowDoesNotLookThroughToAnotherAppsFullscreen()
    {
        MacWindow[] list = [App(new(100, 100, 900, 700), pid: Own), App(Monitor, pid: 500)];
        Assert.False(FullscreenRules.DecideMac(list, Monitor, Own, out var i));
        Assert.Equal(0, i);
    }
    [Fact] public void SystemOwnerDoesNotCount() => Assert.False(FullscreenRules.CountsOnMac(App(Monitor, system: true), Own));
    [Fact] public void TransparentDoesNotCount() { Assert.False(FullscreenRules.CountsOnMac(App(Monitor, alpha: 0), Own)); Assert.False(FullscreenRules.CountsOnMac(App(Monitor, alpha: double.NaN), Own)); }
    [Fact] public void EmptyBoundsDoNotCount() => Assert.False(FullscreenRules.CountsOnMac(App(default), Own));

    [Fact]
    public void FrontmostFullscreenAppHides()
    {
        MacWindow[] list = [App(new(1300, 0, 1340, 24), layer: 25, pid: 1), App(Monitor, pid: 500), App(new(100, 100, 400, 400))];
        Assert.True(FullscreenRules.DecideMac(list, Monitor, Own, out var i));
        Assert.Equal(1, i);
    }

    [Fact]
    public void FullscreenBehindANormalWindowDoesNotHide()
    {
        MacWindow[] list = [App(new(100, 100, 900, 700), pid: 7), App(Monitor, pid: 500)];
        Assert.False(FullscreenRules.DecideMac(list, Monitor, Own, out var i));
        Assert.Equal(0, i);
    }

    [Fact]
    public void OwnBarAndSystemWindowsInFrontAreSkipped()
    {
        MacWindow[] list = [App(new(0, 0, 1512, 30), pid: Own, layer: 3), App(Monitor, pid: 88, system: true), App(Monitor, pid: 9, alpha: 0), App(Monitor, pid: 500)];
        Assert.True(FullscreenRules.DecideMac(list, Monitor, Own, out var i));
        Assert.Equal(3, i);
    }

    [Fact] public void ZoomedWindowBelowMenuBarDoesNotHide() => Assert.False(FullscreenRules.DecideMac([App(new(0, 25, 1512, 982))], Monitor, Own, out _));

    [Fact]
    public void FullscreenOnOtherDisplayDoesNotHideThisOne()
    {
        var external = new Box(1512, -300, 4072, 1140);
        Assert.False(FullscreenRules.DecideMac([App(external)], Monitor, Own, out _));
        Assert.True(FullscreenRules.DecideMac([App(external)], external, Own, out _));
    }

    [Fact] public void EmptyListDoesNotHide() { Assert.False(FullscreenRules.DecideMac([], Monitor, Own, out var i)); Assert.Equal(-1, i); }
    [Fact] public void OnlyOwnWindowsDoesNotHide() { Assert.False(FullscreenRules.DecideMac([App(Monitor, pid: Own)], Monitor, Own, out var i)); Assert.Equal(0, i); }
}

public class X11RulesTests
{
    private const int Own = 4242;
    private static readonly Box Monitor = new(0, 0, 2560, 1440);

    private static byte[] Longs(int size, params ulong[] values)
    {
        var bytes = new byte[values.Length * size];
        for (var i = 0; i < values.Length; i++)
            if (size == 8) MemoryMarshal.Write(bytes.AsSpan(i * 8), in values[i]);
            else { var v = (uint)values[i]; MemoryMarshal.Write(bytes.AsSpan(i * 4), in v); }
        return bytes;
    }

    [Fact]
    public void ReadsLp64Longs()
    {
        Span<ulong> dest = stackalloc ulong[8];
        var n = FullscreenRules.ReadFormat32(Longs(8, 301, 302, 0x1C00007), 8, dest);
        Assert.Equal(3, n);
        Assert.Equal([301UL, 302UL, 0x1C00007UL], dest[..n].ToArray());
    }

    [Fact]
    public void ReadsIlp32Longs()
    {
        Span<ulong> dest = stackalloc ulong[8];
        var n = FullscreenRules.ReadFormat32(Longs(4, 301, 0xFFFFFFFF), 4, dest);
        Assert.Equal([301UL, 0xFFFFFFFFUL], dest[..n].ToArray());
    }

    [Fact]
    public void KeepsOnlyLow32BitsOfEachLong()
    {
        Span<ulong> dest = stackalloc ulong[1];
        Assert.Equal(1, FullscreenRules.ReadFormat32(Longs(8, 0xFFFFFFFF_00000123), 8, dest));
        Assert.Equal(0x123UL, dest[0]);
    }

    [Fact]
    public void TruncatedBufferReadsWholeItemsOnly()
    {
        Span<ulong> dest = stackalloc ulong[8];
        Assert.Equal(1, FullscreenRules.ReadFormat32(Longs(8, 1, 2).AsSpan(0, 15), 8, dest));
        Assert.Equal(0, FullscreenRules.ReadFormat32(ReadOnlySpan<byte>.Empty, 8, dest));
    }

    [Fact]
    public void DestinationLimitsCount()
    {
        Span<ulong> dest = stackalloc ulong[2];
        Assert.Equal(2, FullscreenRules.ReadFormat32(Longs(8, 1, 2, 3, 4), 8, dest));
        Assert.Equal(0, FullscreenRules.ReadFormat32(Longs(8, 1), 8, Span<ulong>.Empty));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(16)]
    [InlineData(-8)]
    public void OddItemSizeReadsNothing(int size)
    {
        Span<ulong> dest = stackalloc ulong[4];
        Assert.Equal(0, FullscreenRules.ReadFormat32(new byte[64], size, dest));
    }

    [Theory]
    [InlineData(4UL, 4UL, 32, 1UL, true)]
    [InlineData(33UL, 33UL, 32, 1UL, true)]
    [InlineData(0UL, 4UL, 0, 0UL, false)]      // property absent: None type, format 0
    [InlineData(6UL, 4UL, 32, 1UL, false)]     // CARDINAL where ATOM was asked
    [InlineData(4UL, 4UL, 8, 4UL, false)]      // wrong format
    [InlineData(4UL, 4UL, 16, 2UL, false)]
    [InlineData(4UL, 4UL, 32, 0UL, false)]     // empty list
    [InlineData(0UL, 0UL, 32, 1UL, false)]     // AnyPropertyType is not used
    public void PropertyShape(ulong actual, ulong expected, int format, ulong items, bool ok) =>
        Assert.Equal(ok, FullscreenRules.PropertyShapeOk(actual, expected, format, items));

    [Fact]
    public void FindsFullscreenAtomInState()
    {
        ulong[] state = [310, 311, 315];
        Assert.True(FullscreenRules.HasAtom(state, 315));
        Assert.False(FullscreenRules.HasAtom(state, 316));
        Assert.False(FullscreenRules.HasAtom(state, 0));
        Assert.False(FullscreenRules.HasAtom([], 315));
    }

    [Fact] public void FullscreenStateCoveringMonitorHides() => Assert.True(FullscreenRules.DecideX11(true, 900, Own, Monitor, Monitor));
    [Fact] public void UnknownPidStillHides() => Assert.True(FullscreenRules.DecideX11(true, -1, Own, Monitor, Monitor));
    [Fact] public void NoFullscreenStateDoesNotHideEvenIfItCovers() => Assert.False(FullscreenRules.DecideX11(false, 900, Own, Monitor, Monitor));
    [Fact] public void OwnWindowDoesNotHide() => Assert.False(FullscreenRules.DecideX11(true, Own, Own, Monitor, Monitor));
    [Fact] public void NoGeometryDoesNotHide() => Assert.False(FullscreenRules.DecideX11(true, 900, Own, null, Monitor));
    [Fact] public void FullscreenOnOtherMonitorDoesNotHide() => Assert.False(FullscreenRules.DecideX11(true, 900, Own, new Box(2560, 0, 4480, 1080), Monitor));
    [Fact] public void FullscreenSpanningMonitorsHides() => Assert.True(FullscreenRules.DecideX11(true, 900, Own, new Box(0, 0, 4480, 1440), Monitor));
    [Fact] public void FullscreenStateButStillSizingDoesNotHide() => Assert.False(FullscreenRules.DecideX11(true, 900, Own, new Box(0, 0, 1280, 720), Monitor));

    [Fact]
    public void ErrorEventLayoutMatchesXlib()
    {
        if (IntPtr.Size != 8) return;   // the shipped targets are all 64-bit
        Assert.Equal(32, (int)Marshal.OffsetOf<FullscreenX11.XErrorEvent>(nameof(FullscreenX11.XErrorEvent.ErrorCode)));
        Assert.Equal(8, (int)Marshal.OffsetOf<FullscreenX11.XErrorEvent>(nameof(FullscreenX11.XErrorEvent.Display)));
        Assert.Equal(40, Marshal.SizeOf<FullscreenX11.XErrorEvent>());
    }

    [Fact] public void CGRectIsFourDoubles() => Assert.Equal(32, Marshal.SizeOf<FullscreenMac.CGRect>());

    [Fact]
    public void AtomConstantsMatchXatomH()
    {
        Assert.Equal(4UL, FullscreenX11.XaAtom);
        Assert.Equal(6UL, FullscreenX11.XaCardinal);
        Assert.Equal(33UL, FullscreenX11.XaWindow);
    }

    [Fact]
    public void MacConstantsMatchHeaders()
    {
        Assert.Equal(1u, FullscreenMac.OnScreenOnly);
        Assert.Equal(16u, FullscreenMac.ExcludeDesktopElements);
        Assert.Equal(0u, FullscreenMac.NullWindowId);
        Assert.Equal(3, (int)FullscreenMac.SInt32Type);
        Assert.Equal(13, (int)FullscreenMac.DoubleType);
        Assert.Equal(0x08000100u, FullscreenMac.Utf8);
    }
}

public class CliTests
{
    [Fact] public void ParsesMonitor() { Assert.True(FullscreenRules.TryParseMonitor("1512, -300 ,2560,1440", out var m)); Assert.Equal(new Box(1512, -300, 4072, 1140), m); }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1,2,3")]
    [InlineData("1,2,3,4,5")]
    [InlineData("a,0,10,10")]
    [InlineData("0,0,0,10")]
    [InlineData("0,0,10,-1")]
    [InlineData("0,0,1.5,10")]
    [InlineData("0,0,99999999,10")]
    public void RejectsBadMonitor(string? text) => Assert.False(FullscreenRules.TryParseMonitor(text, out _));

    [Fact]
    public void DescribeIsOneLine()
    {
        var s = new FullscreenObservation { Verdict = FullscreenVerdict.Fullscreen, Monitor = new(0, 0, 10, 10), HasWindow = true, Window = new(0, 0, 10, 10), Pid = 5, Layer = 0, Error = "synthetic-private-error\nsynthetic-private-owner" };
        var line = FullscreenRules.Describe(true, s);
        Assert.Equal("HIDE Fullscreen", line);
        Assert.DoesNotContain('\n', line);
    }

    [Fact]
    public void DescribeX11()
    {
        var s = new FullscreenObservation { Verdict = FullscreenVerdict.NotFullscreenState, Monitor = new(0, 0, 10, 10), WindowId = 0x3a00007, Pid = -1, Layer = int.MinValue };
        Assert.Equal("show NotFullscreenState", FullscreenRules.Describe(false, s));
    }
}

/// This host is Windows: the probe must answer false at once, never throw, and never touch the macOS/Linux libraries.
public class WindowsBehaviourTests
{
    [Fact]
    public void NeverHidesOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows-only expectation");
        Box[] monitors = [new(0, 0, 1920, 1080), new(-2560, -400, 0, 1040), default, new(int.MinValue, int.MinValue, int.MaxValue, int.MaxValue), new(5, 5, 1, 1)];
        int[] pids = [Environment.ProcessId, 0, -1, int.MaxValue];
        double[] scales = [1, 0.5, 0, double.NaN, -1];
        foreach (var m in monitors) foreach (var p in pids)
        {
            Assert.False(FullscreenProbe.AppInFront(m, p));
            foreach (var s in scales) Assert.False(FullscreenProbe.AppInFront(m, p, s));
        }
    }

    [Fact]
    public void ExplainSaysNotProbedOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows-only expectation");
        Assert.Equal("show NotProbed", FullscreenProbe.Explain(new(0, 0, 1920, 1080), Environment.ProcessId));
        Assert.Null(FullscreenProbe.MainMonitor());
    }

    [Fact]
    public void DoesNotLoadNativeLibrariesOnWindows()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows-only expectation");
        for (var i = 0; i < 100; i++) FullscreenProbe.AppInFront(new(0, 0, 1920, 1080), Environment.ProcessId);
        var loaded = Process.GetCurrentProcess().Modules.Cast<ProcessModule>().Select(m => m.ModuleName.ToLowerInvariant()).ToArray();
        Assert.DoesNotContain(loaded, n => n.Contains("x11") || n.Contains("coregraphics") || n.Contains("corefoundation"));
    }

    [Fact]
    public void IsCheapAndAllocationFree()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Never probe user windows from unit tests");
        var monitor = new Box(0, 0, 1920, 1080);
        var ownPid = Environment.ProcessId;
        Func<bool> probe = () => FullscreenProbe.AppInFront(monitor, ownPid);
        probe();   // native/static warm-up and delegate creation are outside the measurement
        var start = Stopwatch.GetTimestamp();
        var (allocated, anyHidden) = ProbeAllocations(probe, 10_000);
        var elapsed = Stopwatch.GetElapsedTime(start);
        Assert.Equal(0, allocated);
        Assert.False(anyHidden);
        Assert.True(elapsed < TimeSpan.FromMilliseconds(500), $"10k calls took {elapsed}");
    }

    [Fact]
    public void ProbeAllocationMeasurementDetectsActualAllocations()
    {
        var (allocated, _) = ProbeAllocations(static () => { GC.KeepAlive(new byte[64]); return false; }, 100);
        Assert.True(allocated > 0, "An allocating probe must not pass the zero-allocation measurement");
    }

    [Fact]
    public void ProbeAllocationMeasurementDoesNotCountReleaseLoopTiering()
    {
        var (allocated, anyHidden) = ProbeAllocations(static () => false, 10_000);
        Assert.Equal(0, allocated);
        Assert.False(anyHidden);
    }

    // .NET Release tiered/OSR loop bookkeeping can allocate on this thread BETWEEN calls (112 bytes on .NET 10).
    // Measure only the callback itself, not the containing loop, timer, assertions, reflection or delegate construction.
    private static (long Allocated, bool AnyHidden) ProbeAllocations(Func<bool> probe, int count)
    {
        long allocated = 0;
        var anyHidden = false;
        for (var i = 0; i < count; i++)
        {
            var before = GC.GetAllocatedBytesForCurrentThread();
            var hidden = probe();
            allocated += GC.GetAllocatedBytesForCurrentThread() - before;
            anyHidden |= hidden;
        }
        return (allocated, anyHidden);
    }

    [Fact]
    public void DiagnosticsPrintOneLinePerTick()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Never probe user windows from unit tests");
        var w = new StringWriter();
        FullscreenProbe.RunDiagnostics(w, new Box(0, 0, 1920, 1080), Environment.ProcessId, seconds: 3, interval: TimeSpan.Zero);
        var lines = w.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(4, lines.Length);
        Assert.Equal("fullscreen probe on unsupported platform (Windows)", lines[0]);
        if (OperatingSystem.IsWindows()) Assert.All(lines[1..], l => Assert.Contains("show NotProbed", l));
    }

    [Fact]
    public void DiagnosticsWithoutMonitorExplainWhatToPass()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Windows-only expectation");
        var w = new StringWriter();
        FullscreenProbe.RunDiagnostics(w, null, Environment.ProcessId, seconds: 1, interval: TimeSpan.Zero);
        Assert.Contains("no monitor", w.ToString());
    }

    [Fact]
    public void ConcurrentCallersAreSafe()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Never probe user windows from unit tests");
        var results = new bool[8 * 500];
        Parallel.For(0, results.Length, i => results[i] = FullscreenProbe.AppInFront(new(0, 0, 1920, 1080), Environment.ProcessId));
        if (OperatingSystem.IsWindows()) Assert.All(results, Assert.False);
    }
}

/// The native signatures compile (that is the build) and are all blittable, so they need no runtime marshalling.
public class NativeSurfaceTests
{
    private static MethodInfo[] Imports(Type t) =>
        t.GetMethods(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .Where(m => m.GetCustomAttribute<LibraryImportAttribute>() is not null).ToArray();

    [Fact]
    public void MacImportsAreTheExpectedOnes()
    {
        var names = Imports(typeof(FullscreenMac)).Select(m => m.Name).Order().ToArray();
        Assert.Equal(
            ["CFArrayGetCount", "CFArrayGetTypeID", "CFArrayGetValueAtIndex", "CFDictionaryGetTypeID", "CFDictionaryGetValue", "CFGetTypeID",
             "CFNumberGetTypeID", "CFNumberGetValue", "CFRelease", "CFStringCreateWithCString", "CFStringGetCString", "CFStringGetTypeID",
             "CGDisplayBounds", "CGMainDisplayID", "CGRectMakeWithDictionaryRepresentation", "CGWindowListCopyWindowInfo"],
            names);
        Assert.All(Imports(typeof(FullscreenMac)), m => Assert.StartsWith("/System/Library/Frameworks/", m.GetCustomAttribute<LibraryImportAttribute>()!.LibraryName));
    }

    [Fact]
    public void X11ImportsAreTheExpectedOnes()
    {
        var names = Imports(typeof(FullscreenX11)).Select(m => m.Name).Order().ToArray();
        Assert.Equal(["XCloseDisplay", "XDefaultRootWindow", "XFree", "XGetGeometry", "XGetWindowProperty", "XInternAtom", "XOpenDisplay", "XSetErrorHandler", "XTranslateCoordinates"], names);
        Assert.All(Imports(typeof(FullscreenX11)), m => Assert.Equal("libX11.so.6", m.GetCustomAttribute<LibraryImportAttribute>()!.LibraryName));
    }

    [Fact]
    public void AllSignaturesAreBlittable()
    {
        static bool Blittable(Type t) =>
            t == typeof(void) || t.IsPointer || t == typeof(nint) || t == typeof(nuint) || t == typeof(int) || t == typeof(uint)
            || t == typeof(byte) || t == typeof(FullscreenMac.CGRect);
        foreach (var m in Imports(typeof(FullscreenMac)).Concat(Imports(typeof(FullscreenX11))))
        {
            Assert.True(Blittable(m.ReturnType), $"{m.Name} returns {m.ReturnType}");
            Assert.All(m.GetParameters(), p => Assert.True(Blittable(p.ParameterType), $"{m.Name}({p.Name}: {p.ParameterType})"));
        }
    }
}