using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using UsageBar.Core;

// Uses the built Windows application, not a copied interaction model. Run ONLY on
// a private desktop via run.py. No Run(), feed workers, registry or account calls.
internal static class Regression
{
    const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Assembly App = Assembly.Load("UsageBar");
    static readonly List<string> Evidence = [];
    static object? Get(object o, string name) => o.GetType().GetField(name, Flags)!.GetValue(o);
    static T Get<T>(object o, string name) => (T)Get(o, name)!;
    static void Set(object o, string name, object? value) => o.GetType().GetField(name, Flags)!.SetValue(o, value);
    static object? Call(object o, string name, params object?[] args) => o.GetType().GetMethod(name, Flags)!.Invoke(o, args);
    static void Check(bool ok, string message) { Evidence.Add($"{(ok ? "PASS" : "FAIL")}: {message}"); if (!ok) throw new InvalidOperationException(message); }

    [STAThread]
    static int Main(string[] args)
    {
        var result = args[1];
        try
        {
            if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("USAGEBAR_DIR")) || Environment.GetEnvironmentVariable("USAGEBAR_PRIVATE_TEST") != "1")
                throw new InvalidOperationException("Private-desktop runner and redirected data required");
            N.SetProcessDPIAware();
            using var f = new Fixture();
            switch (args[0])
            {
                case "close": CloseReuse(f); break;
                case "capture-drag": CaptureDrag(f); break;
                case "capture-held": CaptureHeld(f); break;
                case "always-open": AlwaysOpen(f); break;
                case "dock-open": DockOpen(f); break;
                case "dock-closed": DockOpen(f, false); break;
                case "reset-open": ResetOpen(f); break;
                case "reset-closed": ResetOpen(f, false); break;
                default: throw new ArgumentException("Unknown scenario");
            }
            File.WriteAllText(result, JsonSerializer.Serialize(new { scenario = args[0], passed = true, evidence = Evidence }, new JsonSerializerOptions { WriteIndented = true }));
            return 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(result, JsonSerializer.Serialize(new { scenario = args[0], passed = false, evidence = Evidence, error = e.ToString() }, new JsonSerializerOptions { WriteIndented = true }));
            return 1;
        }
    }

    static void CloseReuse(Fixture f)
    {
        Call(f.Bar, "OpenPanel", false);
        var hwnd = Get<nint>(f.Panel, "_hwnd");
        Check(hwnd != 0 && N.IsWindowVisible(hwnd), "settings initially visible");
        N.SendMessageW(hwnd, 0x10, 0, 0); // WM_CLOSE: same native path as Alt+F4, no keyboard injection
        Check(!N.IsWindowVisible(hwnd), "WM_CLOSE hides settings");
        Call(f.Bar, "OpenPanel", false);
        Check(N.IsWindowVisible(Get<nint>(f.Panel, "_hwnd")), "settings reopens after WM_CLOSE");
        Check(Get<nint>(f.Panel, "_hwnd") == hwnd && N.IsWindow(hwnd), "reusable native settings handle preserved");
        N.SendMessageW(hwnd, 0x100, 27, 0);
        Check(!N.IsWindowVisible(hwnd), "Escape still hides settings");
    }

    static nint Point(int x, int y) => (nint)((y & 0xffff) << 16 | (x & 0xffff));

    static void CaptureDrag(Fixture f)
    {
        f.Settings.LockSide = true;
        N.SendMessageW(f.Hwnd, 0x201, 1, Point(2, 20));
        Check(Get<bool>(f.Bar, "_dragging") && N.GetCapture() == f.Hwnd, "native left-down starts captured drag");
        var other = N.CreateWindowExW(0, "STATIC", "capture receiver", 0x80000000, 0, 0, 1, 1, 0, 0, N.GetModuleHandleW(null), 0);
        try
        {
            N.SetCapture(other); // Windows dispatches WM_CAPTURECHANGED synchronously
            Check(N.GetCapture() == other, "another private window owns capture");
            Check(!Get<bool>(f.Bar, "_dragging") && !Get<bool>(f.Bar, "_pressed"), "capture loss cancels drag and pending click");
            var before = f.Settings.TopFraction;
            N.SendMessageW(f.Hwnd, 0x200, 0, Point(2, 250));
            Check(f.Settings.TopFraction == before, "later pointer move does not continue released drag");
        }
        finally { N.ReleaseCapture(); N.DestroyWindow(other); }
        // An intentional ReleaseCapture during normal button-up must not swallow a slim-mode click.
        f.Settings.SlimIdle = f.Settings.DetailsOnClick = true;
        Set(f.Bar, "_t", 0.4f); Set(f.Bar, "_target", 0.4f);
        N.SendMessageW(f.Hwnd, 0x201, 1, Point(2, 20));
        N.SendMessageW(f.Hwnd, 0x202, 0, Point(2, 20));
        Check(Get<bool>(f.Bar, "_detail") && Get<float>(f.Bar, "_target") == 1f, "normal drag-end capture release preserves slim click");
    }

    static int Pump(int ms, nuint countTimer = 0)
    {
        int count = 0;
        var until = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < until)
        {
            while (N.PeekMessageW(out var msg, 0, 0, 0, 1))
            {
                if (msg.Message == 0x113 && msg.WParam == countTimer) count++;
                N.TranslateMessage(ref msg); N.DispatchMessageW(ref msg);
            }
            Thread.Sleep(5);
        }
        return count;
    }

    static void CaptureHeld(Fixture f)
    {
        N.SendMessageW(f.Hwnd, 0x201, 1, Point(2, 20));
        N.SendMessageW(f.Hwnd, 0x200, 1, Point(-250, 20));
        Check(Get<bool>(f.Bar, "_float") && Get<bool>(f.Bar, "_held") && N.GetCapture() == f.Hwnd, "pull-off creates captured held drop");
        N.SendMessageW(f.Hwnd, 0x200, 1, Point(100, 100));
        Pump(80);
        var drop = Get<DropPhysics>(f.Bar, "_drop");
        var other = N.CreateWindowExW(0, "STATIC", "capture receiver", 0x80000000, 0, 0, 1, 1, 0, 0, N.GetModuleHandleW(null), 0);
        try
        {
            N.SetCapture(other);
            Check(N.GetCapture() == other, "another private window takes held-drop capture");
            Check(!Get<bool>(f.Bar, "_held") && !Get<bool>(f.Bar, "_pressed"), "capture loss releases held drop without a throw or click");
            Check(Get<bool>(f.Bar, "_float") && drop.Speed == 0, "cancelled drop remains reachable and at rest");
            var (x, y) = (drop.X, drop.Y);
            N.SendMessageW(f.Hwnd, 0x200, 0, Point(400, 400));
            Check(Pump(450, 8) == 0 && drop.X == x && drop.Y == y, "drop animation timer stops and later moves cannot drag it");
            Check(Pump(450, 7) == 0, "crisp-retry timer settles instead of spinning while held");
        }
        finally { N.ReleaseCapture(); N.DestroyWindow(other); }
        // The normal release path must still start its click-to-dock flight.
        N.SendMessageW(f.Hwnd, 0x201, 1, Point(10, 10));
        N.SendMessageW(f.Hwnd, 0x202, 0, Point(10, 10));
        Check(!Get<bool>(f.Bar, "_held") && drop.Speed > 0, "intentional capture release preserves click-to-dock flight");
    }

    static void AlwaysOpen(Fixture f)
    {
        f.Settings.MotionSpeed = 2;
        f.Model.SetIndex("idle", 3); Call(f.Bar, "ApplySetting", "idle");
        N.SendMessageW(f.Hwnd, 0x200, 0, Point(2, 20));
        Pump(50);
        Check(Get<float>(f.Bar, "_t") == 0.4f, "Slim + click initially opens only gauges");
        f.Model.SetIndex("idle", 0); Call(f.Bar, "ApplySetting", "idle");
        Check(f.Settings.AlwaysOpen && f.Settings.SlimIdle && f.Settings.DetailsOnClick, "Open selection retains saved slim resting look");
        Check(Get<float>(f.Bar, "_target") == 1f, "AlwaysOpen overrides slim-click peek target");
        Pump(50);
        Check(Get<float>(f.Bar, "_t") == 1f, "native spring timer fully expands details");
        N.SendMessageW(f.Hwnd, 0x200, 0, Point(2, 20));
        N.SendMessageW(f.Hwnd, 0x113, 4, 0);
        Check(Get<float>(f.Bar, "_target") == 1f, "pointer and hover ticks cannot collapse AlwaysOpen");
        f.Model.SetIndex("idle", 3); Call(f.Bar, "ApplySetting", "idle");
        Check(Get<float>(f.Bar, "_target") == 0.4f, "turning Open off restores slim-click peek");
    }

    static void PullOff(Fixture f)
    {
        f.Settings.Side = Side.Right; Call(f.Bar, "UpdateBlocked");
        Set(f.Bar, "_t", 0f); Call(f.Bar, "Render", false);
        N.SendMessageW(f.Hwnd, 0x201, 1, Point(2, 20));
        N.SendMessageW(f.Hwnd, 0x200, 1, Point(-250, 20));
        Check(Get<bool>(f.Bar, "_float") && Get<bool>(f.Bar, "_held"), "native pull-off enters floating held state");
    }

    static void DockOpen(Fixture f, bool open = true)
    {
        f.Settings.MotionSpeed = 2;
        f.Settings.AlwaysOpen = open;
        f.Settings.SlimIdle = f.Settings.DetailsOnClick = true;
        PullOff(f);
        N.SendMessageW(f.Hwnd, 0x202, 0, Point(10, 10));
        Check(!Get<bool>(f.Bar, "_held"), "native release ends held state before docking");
        // Seed only the tail of the synthetic impact, then run the real splash timer -> Dock path.
        Set(f.Bar, "_splash", 0.99f); Set(f.Bar, "_splashSide", Side.Top);
        Pump(100);
        Check(!Get<bool>(f.Bar, "_float"), "real drop timer completes splash and redocks");
        Check(Get<float>(f.Bar, "_target") == (open ? 1f : 0f), $"redocking target matches AlwaysOpen={open} without hover");
        Pump(350);
        Check(Get<float>(f.Bar, "_t") == (open ? 1f : 0f), $"redocked bar settles to {(open ? "open" : "closed")} without pointer messages");
    }

    static void ResetOpen(Fixture f, bool open = true)
    {
        f.Settings.MotionSpeed = 2;
        f.Settings.AlwaysOpen = open;
        f.Settings.SlimIdle = f.Settings.DetailsOnClick = true;
        PullOff(f);
        Call(f.Bar, "ApplySetting", "reset");
        Check(!Get<bool>(f.Bar, "_float") && !Get<bool>(f.Bar, "_held") && N.GetCapture() != f.Hwnd, "Reset leaves held floating state and releases capture");
        Check(Get<float>(f.Bar, "_target") == (open ? 1f : 0f), $"Reset target matches AlwaysOpen={open}");
        Pump(100);
        Check(Get<float>(f.Bar, "_t") == (open ? 1f : 0f), "Reset settles to configured expansion without hover");
        Check(f.Settings.Side == Side.Right && f.Settings.TopFraction == 0.5, "Reset retains normal position behavior");
    }

    sealed class Fixture : IDisposable
    {
        public readonly object Bar, Panel;
        public readonly BarSettings Settings = new BarSettings().Normalize();
        public readonly SettingsModel Model;
        readonly Delegate proc;
        public nint Hwnd;
        public Fixture()
        {
            Bar = Activator.CreateInstance(App.GetType("UsageBar.BarWindow")!, [true])!;
            var usage = (IReadOnlyList<ProviderUsage>)Call(Bar, "DemoData", "ok")!;
            Model = new SettingsModel(Settings, () => false, _ => throw new InvalidOperationException("No registry writes in tests"), () => usage);
            Set(Bar, "_settings", Settings); Set(Bar, "_usage", usage); Set(Bar, "_model", Model);
            Panel = Activator.CreateInstance(App.GetType("UsageBar.SettingsPanel")!, [Model, (Action<string>)(id => Call(Bar, "ApplySetting", id)), null, null])!;
            Set(Bar, "_panel", Panel);
            Call(Bar, "UpdateBlocked");
            proc = Get<Delegate>(Bar, "_proc");
            var wc = new N.WC { Size = (uint)Marshal.SizeOf<N.WC>(), Proc = Marshal.GetFunctionPointerForDelegate(proc), Instance = N.GetModuleHandleW(null), ClassName = "UsageBarRegressionWindow" };
            Check(N.RegisterClassExW(ref wc) != 0, "registered real production window procedure");
            Hwnd = N.CreateWindowExW(0x08080088, wc.ClassName, "Usage Bar Regression", 0x80000000, 0, 0, 1, 1, 0, 0, wc.Instance, 0);
            Set(Bar, "_hwnd", Hwnd);
            Check(Hwnd != 0, "created private layered bar HWND");
            Call(Bar, "Render", false);
        }
        public void Dispose()
        {
            Call(Panel, "Destroy"); Call(Bar, "FreeSurface");
            if (Hwnd != 0) N.DestroyWindow(Hwnd);
            GC.KeepAlive(proc);
        }
    }

    static class N
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct WC { public uint Size, Style; public nint Proc; public int ClsExtra, WndExtra; public nint Instance, Icon, Cursor, Background; public string? MenuName; public string ClassName; public nint IconSm; }
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern ushort RegisterClassExW(ref WC wc);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern nint GetModuleHandleW(string? name);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern nint CreateWindowExW(uint ex, string cls, string title, uint style, int x, int y, int w, int h, nint parent, nint menu, nint inst, nint param);
        [DllImport("user32.dll")] public static extern nint SendMessageW(nint hwnd, uint msg, nuint wp, nint lp);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(nint hwnd);
        [DllImport("user32.dll")] public static extern bool IsWindow(nint hwnd);
        [StructLayout(LayoutKind.Sequential)] public struct Pt { public int X, Y; }
        [StructLayout(LayoutKind.Sequential)] public struct Msg { public nint Hwnd; public uint Message; public nuint WParam; public nint LParam; public uint Time; public Pt Point; }
        [DllImport("user32.dll")] public static extern bool PeekMessageW(out Msg msg, nint hwnd, uint min, uint max, uint flags);
        [DllImport("user32.dll")] public static extern bool TranslateMessage(ref Msg msg);
        [DllImport("user32.dll")] public static extern nint DispatchMessageW(ref Msg msg);
        [DllImport("user32.dll")] public static extern nint GetCapture();
        [DllImport("user32.dll")] public static extern nint SetCapture(nint hwnd);
        [DllImport("user32.dll")] public static extern bool ReleaseCapture();
        [DllImport("user32.dll")] public static extern bool DestroyWindow(nint hwnd);
    }
}
