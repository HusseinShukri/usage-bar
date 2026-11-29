namespace UsageBar.Core;

/// Decides when the bar stays expanded: open as soon as the pointer is on it, close only after it has been
/// away for the grace period (so a brief slip over the edge does not flicker it shut).
public sealed class HoverTracker(TimeSpan grace)
{
    private DateTimeOffset? _outsideSince;

    public bool Expanded { get; private set; }

    public bool Update(bool pointerInside, DateTimeOffset now)
    {
        if (pointerInside) { _outsideSince = null; Expanded = true; }
        else if (Expanded)
        {
            _outsideSince ??= now;
            if (now - _outsideSince >= grace) { Expanded = false; _outsideSince = null; }
        }
        return Expanded;
    }
}
