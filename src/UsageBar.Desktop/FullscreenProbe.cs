using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using UsageBar.Core;

namespace UsageBar.Desktop;

/// "Is a fullscreen app in front on the bar's monitor?" for macOS and Linux (X11). The macOS/Linux twin of the Windows bar's
/// FullscreenAppInFront. BarWindow.UpdateFullscreen captures the monitor on the UI thread; FullscreenMonitor calls this on
/// its single background worker. Do not call the native probe synchronously from the housekeeping timer.
///
/// Units: pass the monitor exactly as Avalonia's Screen.Bounds gives it.
///  - Linux/X11: Avalonia's X11 screens are in X root-window pixels, the same space as X window geometry. No conversion.
///  - macOS: Avalonia.Native 12.2.0 reports Screen.Bounds in POINTS with the origin at the top-left of the primary display and
///    Screen.Scaling = 1 (native/Avalonia.Native/src/OSX/Screens.mm). That is exactly the space of CGWindow bounds (Quartz
///    global display coordinates), so no conversion either. If a future Avalonia reports backing pixels instead, call the
///    overload with macPointsPerUnit = 1 / Screen.Scaling (that value is 1 today, so passing it is always safe).
///
/// Fail-safe: returns false (= keep the bar shown) on Windows, without a display, when a native library is missing, and on any
/// error. Never throws. No managed allocations on the hot path; one CFArray (macOS) or up to five X round-trips (Linux) per call.
public static class FullscreenProbe
{
    /// Handles arguments AFTER --fullscreen-probe, before any app/single-instance setup. 0 = diagnostic completed,
    /// 2 = invalid arguments. Opt-in only; never prints window metadata, identifiers, names or environment values.
    public static int RunDiagnostics(string[] args, TextWriter output, TextWriter error)
    {
        Box? monitor = null;
        var seconds = 10;
        var at = 0;
        if (args.Length > 0 && args[0] != "--seconds")
        {
            if (!FullscreenRules.TryParseMonitor(args[0], out var box)) return BadArguments(error);
            monitor = box; at++;
        }
        if (at < args.Length)
        {
            if (args.Length - at != 2 || args[at] != "--seconds"
                || !int.TryParse(args[at + 1], NumberStyles.None, CultureInfo.InvariantCulture, out seconds)
                || seconds is < 1 or > 60) return BadArguments(error);
        }
        RunDiagnostics(output, monitor, Environment.ProcessId, seconds);
        return 0;
    }

    private static int BadArguments(TextWriter error)
    {
        error.WriteLine("Usage: UsageBar --fullscreen-probe [x,y,width,height] [--seconds 1..60]");
        return 2;
    }

    private static readonly Lock Gate = new();
    private static volatile bool s_disabled;   // a native library or entry point is missing: stop trying for the life of the process

    /// True when another app's fullscreen window is in front and covers the bar's monitor. See the class comment for units.
    internal static bool AppInFront(Box monitor, int ownPid) => AppInFront(monitor, ownPid, 1.0);

    /// As above; on macOS the monitor is first multiplied by macPointsPerUnit (use 1 / Screen.Scaling). Ignored on Linux.
    internal static bool AppInFront(Box monitor, int ownPid, double macPointsPerUnit)
    {
        var seen = default(FullscreenObservation);
        return Observe(monitor, ownPid, macPointsPerUnit, ref seen);
    }

    /// One privacy-safe line: decision and categorical reason only. Never emits native identifiers or window metadata.
    internal static string Explain(Box monitor, int ownPid, double macPointsPerUnit = 1.0)
    {
        var seen = default(FullscreenObservation);
        var hide = Observe(monitor, ownPid, macPointsPerUnit, ref seen);
        return FullscreenRules.Describe(hide, seen);
    }

    /// The main display from the window system itself (macOS: CGDisplayBounds of the main display, in points; X11: the root
    /// window, which spans all monitors). Only for the diagnostic CLI, which has no Avalonia screens. Null when unknown.
    internal static Box? MainMonitor()
    {
        if (OperatingSystem.IsWindows() || s_disabled) return null;
        try
        {
            lock (Gate)
            {
                if (OperatingSystem.IsMacOS()) return FullscreenMac.MainDisplay();
                if (OperatingSystem.IsLinux()) return FullscreenX11.RootBox();
            }
        }
        catch (Exception) { }
        return null;
    }

    /// Prints only a categorical backend and decision/reason; no names, titles, native IDs, geometry or environment values.
    internal static void RunDiagnostics(TextWriter output, Box? monitor, int ownPid, int seconds = 10, TimeSpan? interval = null)
    {
        var m = monitor ?? MainMonitor();
        output.WriteLine("fullscreen probe on " + (OperatingSystem.IsMacOS() ? "macOS" : OperatingSystem.IsLinux() ? "X11 (native Wayland unsupported)" : "unsupported platform (Windows)"));
        if (m is not { } box) { output.WriteLine("no monitor: pass one as x,y,width,height (macOS: points; X11: pixels)"); return; }
        for (var i = 0; i < Math.Max(1, seconds); i++)
        {
            if (i > 0) Thread.Sleep(interval ?? TimeSpan.FromSeconds(1));
            output.WriteLine($"{DateTime.Now:HH:mm:ss} {Explain(box, ownPid)}");
        }
    }

    private static bool Observe(Box monitor, int ownPid, double macPointsPerUnit, ref FullscreenObservation seen)
    {
        seen.Monitor = monitor; seen.Pid = -1; seen.Layer = int.MinValue;
        if (OperatingSystem.IsWindows() || !(OperatingSystem.IsMacOS() || OperatingSystem.IsLinux())) { seen.Verdict = FullscreenVerdict.NotProbed; return false; }
        if (s_disabled) { seen.Verdict = FullscreenVerdict.Unavailable; return false; }
        try
        {
            if (OperatingSystem.IsMacOS()) seen.Monitor = FullscreenRules.ToMacPoints(monitor, macPointsPerUnit);
            if (!FullscreenRules.Plausible(seen.Monitor)) { seen.Verdict = FullscreenVerdict.BadMonitor; return false; }
            lock (Gate)
                return OperatingSystem.IsMacOS()
                    ? FullscreenMac.Probe(seen.Monitor, ownPid, ref seen)
                    : FullscreenX11.Probe(seen.Monitor, ownPid, ref seen);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException or MarshalDirectiveException)
        {
            s_disabled = true;
            seen.Verdict = FullscreenVerdict.Unavailable; seen.Error = e.GetType().Name;
            return false;
        }
        catch (Exception e)
        {
            seen.Verdict = FullscreenVerdict.Error; seen.Error = e.GetType().Name;
            return false;
        }
    }
}

internal enum FullscreenVerdict { NotProbed, BadMonitor, NoDisplay, Unavailable, NoFrontWindow, OwnWindow, NotFullscreenState, NoGeometry, DoesNotCover, Fullscreen, Error }

/// What one probe saw. macOS owner names are used only to identify system windows, never retained here.
internal struct FullscreenObservation
{
    public FullscreenVerdict Verdict;
    public Box Monitor;      // in the window system's units (macOS points / X11 pixels)
    public bool HasWindow;
    public Box Window;
    public int Pid;          // -1 when unknown
    public int Layer;        // macOS window layer; int.MinValue when not applicable
    public ulong WindowId;   // X11 window id
    public string? Error;
}

/// One entry of the macOS on-screen window list, already read out of its CFDictionary.
internal readonly record struct MacWindow(int Layer, int Pid, bool SystemOwner, double Alpha, Box Bounds);

/// The pure part: which window counts, geometry, units, X property parsing. No native calls; unit-tested on any OS.
internal static class FullscreenRules
{
    /// Edges may fall this many units short of the monitor (rounding of fractional points, odd WM borders). A maximized window
    /// stops at the menu bar (24+ pt) or a panel (24+ px), far beyond this, so it still does not count.
    internal const int Tolerance = 2;
    internal const int MaxEdge = 1 << 20;

    internal static bool Plausible(Box b) =>
        b.Right > b.Left && b.Bottom > b.Top && (long)b.Right - b.Left <= MaxEdge && (long)b.Bottom - b.Top <= MaxEdge;

    /// Sibling of Fullscreen.Covers (Core) with a tolerance and without the Windows shell-class check: the window covers the
    /// whole monitor, menu bar / panels included. With tolerance 0 it agrees with Fullscreen.Covers for plausible boxes.
    internal static bool Covers(Box window, Box monitor, int tolerance = Tolerance) =>
        tolerance >= 0 && Plausible(window) && Plausible(monitor)
        && (long)window.Left <= (long)monitor.Left + tolerance && (long)window.Top <= (long)monitor.Top + tolerance
        && (long)window.Right >= (long)monitor.Right - tolerance && (long)window.Bottom >= (long)monitor.Bottom - tolerance;

    /// The monitor box in macOS points. 1 = already points (Avalonia 12.2.0). An invalid factor gives an empty box (never hide).
    internal static Box ToMacPoints(Box monitor, double pointsPerUnit)
    {
        if (pointsPerUnit == 1.0) return monitor;
        if (!double.IsFinite(pointsPerUnit) || pointsPerUnit <= 0) return default;
        return new(Round(monitor.Left * pointsPerUnit), Round(monitor.Top * pointsPerUnit), Round(monitor.Right * pointsPerUnit), Round(monitor.Bottom * pointsPerUnit));
    }

    /// A CGRect (origin + size, fractional points) as a Box, rounded outwards. Invalid input gives an empty box.
    internal static Box FromCGRect(double x, double y, double width, double height)
    {
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(width) || !double.IsFinite(height) || width < 0 || height < 0) return default;
        return new(Clamp(Math.Floor(x)), Clamp(Math.Floor(y)), Clamp(Math.Ceiling(x + width)), Clamp(Math.Ceiling(y + height)));
    }

    /// The root-relative X window rectangle from XTranslateCoordinates (origin) and XGetGeometry (size).
    internal static Box X11WindowBox(int rootX, int rootY, uint width, uint height) =>
        width == 0 || height == 0 || width > MaxEdge || height > MaxEdge
            ? default
            : new(rootX, rootY, Clamp((double)rootX + width), Clamp((double)rootY + height));

    /// macOS owners whose layer-0 windows are part of the system, not an app ("Window Server", "Dock"). UTF-8, up to a NUL.
    internal static bool IsSystemOwner(ReadOnlySpan<byte> ownerUtf8)
    {
        var end = ownerUtf8.IndexOf((byte)0);
        if (end >= 0) ownerUtf8 = ownerUtf8[..end];
        return ownerUtf8.SequenceEqual("Window Server"u8) || ownerUtf8.SequenceEqual("Dock"u8);
    }

    /// macOS: a normal-layer, non-system, non-transparent window participates in foreground ordering, including ours.
    /// A topmost floating bar is above layer 0 and is skipped; an owned normal settings window must not be looked through.
    internal static bool CountsOnMac(in MacWindow w, int ownPid) =>
        w.Layer == 0 && !w.SystemOwner && w.Alpha > 0 && Plausible(w.Bounds);

    /// macOS decision over the front-to-back on-screen list: the first window that counts decides; it hides the bar when it
    /// covers the monitor. A fullscreen window behind another app's window does not count (as on Windows: only the foreground).
    internal static bool DecideMac(ReadOnlySpan<MacWindow> frontToBack, Box monitor, int ownPid, out int index)
    {
        for (var i = 0; i < frontToBack.Length; i++)
            if (CountsOnMac(frontToBack[i], ownPid)) { index = i; return frontToBack[i].Pid != ownPid && Covers(frontToBack[i].Bounds, monitor); }
        index = -1;
        return false;
    }

    /// X11 decision for the active window: the WM says it is fullscreen (_NET_WM_STATE_FULLSCREEN), it is not ours, and it
    /// covers the bar's monitor (a fullscreen window on another monitor does not hide this bar).
    internal static bool DecideX11(bool fullscreenState, int pid, int ownPid, Box? window, Box monitor) =>
        fullscreenState && pid != ownPid && window is { } w && Covers(w, monitor);

    /// The reply of XGetWindowProperty is usable: the type asked for, format 32, at least one item.
    internal static bool PropertyShapeOk(ulong actualType, ulong expectedType, int actualFormat, ulong items) =>
        expectedType != 0 && actualType == expectedType && actualFormat == 32 && items > 0;

    /// Format-32 X property data as Xlib returns it: one C `long` per item (8 bytes on 64-bit Linux, 4 on 32-bit), native byte
    /// order, only the low 32 bits meaningful. Copies up to dest.Length items; returns how many.
    internal static int ReadFormat32(ReadOnlySpan<byte> data, int itemSize, Span<ulong> dest)
    {
        if (itemSize is not (4 or 8)) return 0;
        var n = Math.Min(data.Length / itemSize, dest.Length);
        for (var i = 0; i < n; i++)
        {
            var item = data.Slice(i * itemSize, itemSize);
            dest[i] = (itemSize == 8 ? MemoryMarshal.Read<ulong>(item) : MemoryMarshal.Read<uint>(item)) & 0xFFFF_FFFFUL;
        }
        return n;
    }

    internal static bool HasAtom(ReadOnlySpan<ulong> atoms, ulong atom) => atom != 0 && atoms.Contains(atom);

    /// "x,y,width,height" (invariant integers) as a Box, for the diagnostic CLI.
    internal static bool TryParseMonitor(string? text, out Box monitor)
    {
        monitor = default;
        var parts = (text ?? "").Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length != 4) return false;
        Span<int> v = stackalloc int[4];
        for (var i = 0; i < 4; i++)
            if (!int.TryParse(parts[i], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out v[i])) return false;
        if (v[2] <= 0 || v[3] <= 0 || v[2] > MaxEdge || v[3] > MaxEdge) return false;
        var right = (long)v[0] + v[2]; var bottom = (long)v[1] + v[3];
        if (right > int.MaxValue || bottom > int.MaxValue) return false;   // never silently clamp a CLI monitor
        monitor = new(v[0], v[1], (int)right, (int)bottom);
        return Plausible(monitor);
    }

    internal static string Describe(bool hide, in FullscreenObservation s) => (hide ? "HIDE " : "show ") + s.Verdict;


    private static int Round(double v) => Clamp(Math.Round(v, MidpointRounding.AwayFromZero));
    private static int Clamp(double v) => double.IsNaN(v) ? 0 : (int)Math.Clamp(v, int.MinValue, int.MaxValue);
}

/// macOS: CGWindowListCopyWindowInfo, read front to back. Needs no Screen Recording permission: layer, owner pid, owner name,
/// alpha and bounds are public (only kCGWindowName is gated). Never called on other systems.
internal static unsafe partial class FullscreenMac
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";
    private const string CoreFoundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    internal const uint OnScreenOnly = 1u << 0;              // kCGWindowListOptionOnScreenOnly
    internal const uint ExcludeDesktopElements = 1u << 4;    // kCGWindowListExcludeDesktopElements
    internal const uint NullWindowId = 0;                    // kCGNullWindowID
    internal const nint SInt32Type = 3;                      // kCFNumberSInt32Type
    internal const nint DoubleType = 13;                     // kCFNumberDoubleType
    internal const uint Utf8 = 0x08000100;                   // kCFStringEncodingUTF8
    private const int MaxWindows = 4096;

    [StructLayout(LayoutKind.Sequential)]
    internal struct CGRect { public double X, Y, Width, Height; }

    private static bool s_ready;
    private static nint s_layer, s_pid, s_owner, s_alpha, s_bounds;   // CFStringRef keys, kept for the life of the process
    private static nuint s_dictType, s_numberType, s_stringType;

    internal static bool Probe(Box monitor, int ownPid, ref FullscreenObservation seen)
    {
        if (!EnsureReady()) { seen.Verdict = FullscreenVerdict.Unavailable; return false; }
        var list = CGWindowListCopyWindowInfo(OnScreenOnly | ExcludeDesktopElements, NullWindowId);
        if (list == 0 || CFGetTypeID(list) != CFArrayGetTypeID()) { if (list != 0) CFRelease(list); seen.Verdict = FullscreenVerdict.Unavailable; return false; }
        try
        {
            Span<byte> owner = stackalloc byte[128];
            var count = Math.Min((long)CFArrayGetCount(list), MaxWindows);
            for (nint i = 0; i < count; i++)
            {
                var info = CFArrayGetValueAtIndex(list, i);
                if (info == 0 || CFGetTypeID(info) != s_dictType) continue;
                var layer = ReadInt(info, s_layer, int.MinValue);
                if (layer != 0) continue;   // cheap filter first: most on-screen entries are menus, the menu bar, status items
                var name = ReadString(info, s_owner, owner);
                var w = new MacWindow(layer, ReadInt(info, s_pid, -1), FullscreenRules.IsSystemOwner(name), ReadDouble(info, s_alpha, 1.0), ReadBounds(info));
                if (!FullscreenRules.CountsOnMac(w, ownPid)) continue;
                seen.HasWindow = true; seen.Window = w.Bounds; seen.Pid = w.Pid; seen.Layer = w.Layer;
                if (w.Pid == ownPid) { seen.Verdict = FullscreenVerdict.OwnWindow; return false; }
                var hide = FullscreenRules.Covers(w.Bounds, monitor);
                seen.Verdict = hide ? FullscreenVerdict.Fullscreen : FullscreenVerdict.DoesNotCover;
                return hide;
            }
            seen.Verdict = FullscreenVerdict.NoFrontWindow;
            return false;
        }
        finally { CFRelease(list); }
    }

    internal static Box? MainDisplay()
    {
        var r = CGDisplayBounds(CGMainDisplayID());
        var box = FullscreenRules.FromCGRect(r.X, r.Y, r.Width, r.Height);
        return FullscreenRules.Plausible(box) ? box : null;
    }

    private static bool EnsureReady()
    {
        if (s_ready) return true;
        s_dictType = CFDictionaryGetTypeID(); s_numberType = CFNumberGetTypeID(); s_stringType = CFStringGetTypeID();
        s_layer = Key("kCGWindowLayer\0"u8); s_pid = Key("kCGWindowOwnerPID\0"u8); s_owner = Key("kCGWindowOwnerName\0"u8);
        s_alpha = Key("kCGWindowAlpha\0"u8); s_bounds = Key("kCGWindowBounds\0"u8);
        s_ready = s_layer != 0 && s_pid != 0 && s_owner != 0 && s_alpha != 0 && s_bounds != 0;
        return s_ready;
    }

    /// The exported CFStringRef constant when it can be found, else an equal CFString made once (dictionary lookup is by value).
    private static nint Key(ReadOnlySpan<byte> nameWithNul)
    {
        var name = nameWithNul[..^1];
        if (NativeLibrary.TryLoad(CoreGraphics, out var lib)
            && NativeLibrary.TryGetExport(lib, Encoding.ASCII.GetString(name), out var symbol) && symbol != 0 && *(nint*)symbol != 0)
            return *(nint*)symbol;
        fixed (byte* p = nameWithNul) return CFStringCreateWithCString(0, p, Utf8);
    }

    private static int ReadInt(nint dict, nint key, int fallback)
    {
        var v = CFDictionaryGetValue(dict, key);
        int result;
        return v != 0 && CFGetTypeID(v) == s_numberType && CFNumberGetValue(v, SInt32Type, &result) != 0 ? result : fallback;
    }

    private static double ReadDouble(nint dict, nint key, double fallback)
    {
        var v = CFDictionaryGetValue(dict, key);
        double result;
        return v != 0 && CFGetTypeID(v) == s_numberType && CFNumberGetValue(v, DoubleType, &result) != 0 ? result : fallback;
    }

    private static ReadOnlySpan<byte> ReadString(nint dict, nint key, Span<byte> buffer)
    {
        var v = CFDictionaryGetValue(dict, key);
        if (v == 0 || CFGetTypeID(v) != s_stringType) return default;
        fixed (byte* p = buffer)
            if (CFStringGetCString(v, p, buffer.Length, Utf8) == 0) return default;   // too long for the buffer: not a system owner
        var end = buffer.IndexOf((byte)0);
        return end < 0 ? default : buffer[..end];
    }

    private static Box ReadBounds(nint dict)
    {
        var v = CFDictionaryGetValue(dict, s_bounds);
        CGRect r;
        return v != 0 && CFGetTypeID(v) == s_dictType && CGRectMakeWithDictionaryRepresentation(v, &r) != 0
            ? FullscreenRules.FromCGRect(r.X, r.Y, r.Width, r.Height)
            : default;
    }

    // Only blittable types: no runtime marshalling, safe under NativeAOT. C `bool`/`Boolean` returns are one byte.
    [LibraryImport(CoreGraphics)] internal static partial nint CGWindowListCopyWindowInfo(uint option, uint relativeToWindow);
    [LibraryImport(CoreGraphics)] internal static partial byte CGRectMakeWithDictionaryRepresentation(nint dict, CGRect* rect);
    [LibraryImport(CoreGraphics)] internal static partial uint CGMainDisplayID();
    [LibraryImport(CoreGraphics)] internal static partial CGRect CGDisplayBounds(uint display);
    [LibraryImport(CoreFoundation)] internal static partial nint CFArrayGetCount(nint array);
    [LibraryImport(CoreFoundation)] internal static partial nint CFArrayGetValueAtIndex(nint array, nint index);
    [LibraryImport(CoreFoundation)] internal static partial nint CFDictionaryGetValue(nint dict, nint key);
    [LibraryImport(CoreFoundation)] internal static partial byte CFNumberGetValue(nint number, nint type, void* value);
    [LibraryImport(CoreFoundation)] internal static partial nint CFStringCreateWithCString(nint allocator, byte* cString, uint encoding);
    [LibraryImport(CoreFoundation)] internal static partial byte CFStringGetCString(nint str, byte* buffer, nint bufferSize, uint encoding);
    [LibraryImport(CoreFoundation)] internal static partial void CFRelease(nint cf);
    [LibraryImport(CoreFoundation)] internal static partial nuint CFGetTypeID(nint cf);
    [LibraryImport(CoreFoundation)] internal static partial nuint CFArrayGetTypeID();
    [LibraryImport(CoreFoundation)] internal static partial nuint CFDictionaryGetTypeID();
    [LibraryImport(CoreFoundation)] internal static partial nuint CFNumberGetTypeID();
    [LibraryImport(CoreFoundation)] internal static partial nuint CFStringGetTypeID();
}

/// Linux/X11 (also XWayland): EWMH _NET_ACTIVE_WINDOW on the root, then _NET_WM_PID, _NET_WM_STATE and the window's
/// root-relative rectangle. Uses its own Display connection, opened once on first use and kept. Never called elsewhere.
internal static unsafe partial class FullscreenX11
{
    private const string LibX11 = "libX11.so.6";
    internal const ulong XaAtom = 4, XaCardinal = 6, XaWindow = 33;
    private const int MaxStateAtoms = 32;
    private const long RetryAfterMs = 30_000;

    /// Xlib's XErrorEvent (LP64 layout: error_code at byte 32).
    [StructLayout(LayoutKind.Sequential)]
    internal struct XErrorEvent
    {
        public int Type;
        public nint Display;
        public nuint ResourceId;
        public nuint Serial;
        public byte ErrorCode;
        public byte RequestCode;
        public byte MinorCode;
    }

    private static nint s_display;
    private static nuint s_root, s_activeWindow, s_state, s_stateFullscreen, s_wmPid;
    private static bool s_noDisplay;
    private static long s_retryAt;
    private static bool s_handlerInstalled;
    private static nint s_previousHandler;
    private static int s_errors;

    internal static bool Probe(Box monitor, int ownPid, ref FullscreenObservation seen)
    {
        if (!EnsureOpen()) { seen.Verdict = s_noDisplay ? FullscreenVerdict.NoDisplay : FullscreenVerdict.Unavailable; return false; }
        var errors = Volatile.Read(ref s_errors);
        Span<ulong> values = stackalloc ulong[MaxStateAtoms];

        if (Read(s_root, s_activeWindow, XaWindow, 1, values) < 1 || values[0] == 0 || Failed(errors))
        { seen.Verdict = FullscreenVerdict.NoFrontWindow; return false; }
        var window = (nuint)values[0];
        seen.WindowId = values[0];

        var pid = Read(window, s_wmPid, XaCardinal, 1, values) == 1 && values[0] <= int.MaxValue ? (int)values[0] : -1;
        seen.Pid = pid;
        if (pid == ownPid) { seen.Verdict = FullscreenVerdict.OwnWindow; return false; }

        var n = Read(window, s_state, XaAtom, MaxStateAtoms, values);
        var fullscreen = FullscreenRules.HasAtom(values[..n], s_stateFullscreen);
        if (!fullscreen || Failed(errors)) { seen.Verdict = FullscreenVerdict.NotFullscreenState; return false; }

        if (!TryRootRect(window, out var rect) || Failed(errors)) { seen.Verdict = FullscreenVerdict.NoGeometry; return false; }
        seen.HasWindow = true; seen.Window = rect;
        var hide = FullscreenRules.DecideX11(fullscreen, pid, ownPid, rect, monitor);
        seen.Verdict = hide ? FullscreenVerdict.Fullscreen : FullscreenVerdict.DoesNotCover;
        return hide;
    }

    internal static Box? RootBox()
    {
        if (!EnsureOpen()) return null;
        nuint root; int x, y; uint w, h, border, depth;
        if (XGetGeometry(s_display, s_root, &root, &x, &y, &w, &h, &border, &depth) == 0) return null;
        var box = FullscreenRules.X11WindowBox(0, 0, w, h);
        return FullscreenRules.Plausible(box) ? box : null;
    }

    private static bool Failed(int errorsBefore) => Volatile.Read(ref s_errors) != errorsBefore;

    private static bool EnsureOpen()
    {
        if (s_display != 0) return true;
        if (s_noDisplay || Environment.TickCount64 < s_retryAt) return false;
        if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"))) { s_noDisplay = true; return false; }   // pure Wayland
        InstallErrorHandler();
        var display = XOpenDisplay(null);
        if (display == 0) { s_retryAt = Environment.TickCount64 + RetryAfterMs; return false; }
        s_display = display;   // set first: errors on this connection are now ours
        s_root = XDefaultRootWindow(display);
        s_activeWindow = Atom("_NET_ACTIVE_WINDOW\0"u8); s_state = Atom("_NET_WM_STATE\0"u8);
        s_stateFullscreen = Atom("_NET_WM_STATE_FULLSCREEN\0"u8); s_wmPid = Atom("_NET_WM_PID\0"u8);
        if (s_root != 0 && s_activeWindow != 0 && s_state != 0 && s_stateFullscreen != 0 && s_wmPid != 0) return true;
        s_display = 0;
        XCloseDisplay(display);
        s_retryAt = Environment.TickCount64 + RetryAfterMs;
        return false;
    }

    private static nuint Atom(ReadOnlySpan<byte> nameWithNul)
    {
        fixed (byte* p = nameWithNul) return XInternAtom(s_display, p, 0);
    }

    /// Reads a format-32 property into dest; returns the item count (0 when absent, of another type, or on any error).
    private static int Read(nuint window, nuint property, ulong type, int maxItems, Span<ulong> dest)
    {
        nuint actualType, items, bytesAfter; int actualFormat; byte* data = null;
        var rc = XGetWindowProperty(s_display, window, property, 0, maxItems, 0, (nuint)type, &actualType, &actualFormat, &items, &bytesAfter, &data);
        try
        {
            if (rc != 0 || data == null || !FullscreenRules.PropertyShapeOk(actualType, type, actualFormat, items)) return 0;
            var n = (int)Math.Min((ulong)items, (ulong)Math.Min(maxItems, dest.Length));
            return FullscreenRules.ReadFormat32(new ReadOnlySpan<byte>(data, n * IntPtr.Size), IntPtr.Size, dest[..n]);
        }
        finally { if (data != null) XFree(data); }
    }

    private static bool TryRootRect(nuint window, out Box rect)
    {
        rect = default;
        nuint root, child; int x, y, rootX, rootY; uint w, h, border, depth;
        if (XGetGeometry(s_display, window, &root, &x, &y, &w, &h, &border, &depth) == 0 || root == 0) return false;
        if (XTranslateCoordinates(s_display, window, root, 0, 0, &rootX, &rootY, &child) == 0) return false;
        rect = FullscreenRules.X11WindowBox(rootX, rootY, w, h);
        return FullscreenRules.Plausible(rect);
    }

    /// XSetErrorHandler is process-wide and Avalonia's X11 backend installs its own (it records and swallows). So chain: errors
    /// on our connection (a window that vanished between calls: BadWindow) are counted and swallowed; all others go to the
    /// handler that was there before, unchanged. Installed once.
    private static void InstallErrorHandler()
    {
        if (s_handlerInstalled) return;
        delegate* unmanaged[Cdecl]<nint, XErrorEvent*, int> mine = &OnXError;
        var previous = XSetErrorHandler((nint)mine);
        s_previousHandler = previous == (nint)mine ? 0 : previous;
        s_handlerInstalled = true;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static int OnXError(nint display, XErrorEvent* error)
    {
        if (display != 0 && display == s_display)
        {
            Interlocked.Increment(ref s_errors);
            return 0;
        }
        var previous = s_previousHandler;
        return previous == 0 ? 0 : ((delegate* unmanaged[Cdecl]<nint, XErrorEvent*, int>)previous)(display, error);
    }

    // Only blittable types. Window/Atom/XID = unsigned long (nuint); C long = nint (LP64).
    [LibraryImport(LibX11)] internal static partial nint XOpenDisplay(byte* name);
    [LibraryImport(LibX11)] internal static partial int XCloseDisplay(nint display);
    [LibraryImport(LibX11)] internal static partial nuint XDefaultRootWindow(nint display);
    [LibraryImport(LibX11)] internal static partial nuint XInternAtom(nint display, byte* name, int onlyIfExists);
    [LibraryImport(LibX11)]
    internal static partial int XGetWindowProperty(nint display, nuint window, nuint property, nint longOffset, nint longLength, int delete,
        nuint reqType, nuint* actualType, int* actualFormat, nuint* items, nuint* bytesAfter, byte** prop);
    [LibraryImport(LibX11)]
    internal static partial int XGetGeometry(nint display, nuint drawable, nuint* root, int* x, int* y, uint* width, uint* height, uint* border, uint* depth);
    [LibraryImport(LibX11)]
    internal static partial int XTranslateCoordinates(nint display, nuint source, nuint destination, int sourceX, int sourceY, int* destX, int* destY, nuint* child);
    [LibraryImport(LibX11)] internal static partial int XFree(void* data);
    [LibraryImport(LibX11)] internal static partial nint XSetErrorHandler(nint handler);
}