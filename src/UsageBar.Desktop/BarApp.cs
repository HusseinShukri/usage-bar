using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace UsageBar.Desktop;

internal sealed class BarApp : Application
{
    internal static bool Demo, PlainWindow;

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    internal static void RequestReopen(ActivationKind kind, string dataDir)
    {
        if (kind == ActivationKind.Reopen) ShowRequest.Post(dataDir);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var bar = new BarWindow(Demo, PlainWindow, desktop);
            bar.Start();
            // Finder can reopen a running bundle without starting a second process. Use the same recovery path.
            if (TryGetFeature(typeof(IActivatableLifetime)) is IActivatableLifetime activation)
                activation.Activated += (_, e) => RequestReopen(e.Kind, AppPaths.Dir);
        }
        base.OnFrameworkInitializationCompleted();
    }
}
