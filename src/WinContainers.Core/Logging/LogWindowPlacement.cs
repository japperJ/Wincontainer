namespace WinContainers.Core.Logging;

/// <summary>An axis-aligned screen rectangle in physical pixels.</summary>
public readonly record struct ScreenRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;

    public int Bottom => Y + Height;

    public long Area => (long)Math.Max(Width, 0) * Math.Max(Height, 0);

    /// <summary>Area shared with <paramref name="other"/>, zero when they do not overlap.</summary>
    public long IntersectionArea(ScreenRect other)
    {
        var left = Math.Max(X, other.X);
        var top = Math.Max(Y, other.Y);
        var right = Math.Min(Right, other.Right);
        var bottom = Math.Min(Bottom, other.Bottom);

        return right <= left || bottom <= top ? 0 : (long)(right - left) * (bottom - top);
    }

    /// <summary>Squared distance between the two rectangle centers.</summary>
    public long CenterDistanceSquared(ScreenRect other)
    {
        var dx = (long)(X + Width / 2) - (other.X + other.Width / 2);
        var dy = (long)(Y + Height / 2) - (other.Y + other.Height / 2);
        return dx * dx + dy * dy;
    }
}

/// <summary>
/// Places a remembered Log Window geometry on the displays that exist now: it keeps a visible
/// window where it was, moves an unreachable one onto the nearest display, and shrinks one that
/// no longer fits. Pure and UI-free so it can be unit tested.
/// </summary>
public static class LogWindowPlacement
{
    /// <summary>
    /// Returns <paramref name="requested"/> clamped to the available displays. With no displays
    /// (unknown screen information) the request is returned unchanged rather than discarded.
    /// </summary>
    public static LogWindowGeometry EnsureVisible(
        LogWindowGeometry requested,
        IReadOnlyList<ScreenRect> displays)
    {
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(displays);

        if (displays.Count == 0)
        {
            return Copy(requested);
        }

        var width = requested.HasValidSize ? requested.Width : LogWindowGeometry.DefaultWidth;
        var height = requested.HasValidSize ? requested.Height : LogWindowGeometry.DefaultHeight;
        var probe = new ScreenRect(requested.X, requested.Y, width, height);
        var display = ChooseDisplay(probe, displays);

        width = Math.Clamp(width, 1, display.Width);
        height = Math.Clamp(height, 1, display.Height);

        return new LogWindowGeometry
        {
            X = Math.Clamp(requested.X, display.X, display.Right - width),
            Y = Math.Clamp(requested.Y, display.Y, display.Bottom - height),
            Width = width,
            Height = height,
            IsMaximized = requested.IsMaximized,
        };
    }

    private static ScreenRect ChooseDisplay(ScreenRect probe, IReadOnlyList<ScreenRect> displays)
    {
        var best = displays[0];
        var bestOverlap = best.IntersectionArea(probe);
        var bestDistance = best.CenterDistanceSquared(probe);

        foreach (var display in displays)
        {
            var overlap = display.IntersectionArea(probe);
            if (overlap > bestOverlap)
            {
                best = display;
                bestOverlap = overlap;
                bestDistance = display.CenterDistanceSquared(probe);
                continue;
            }

            if (overlap == bestOverlap && overlap == 0)
            {
                var distance = display.CenterDistanceSquared(probe);
                if (distance < bestDistance)
                {
                    best = display;
                    bestDistance = distance;
                }
            }
        }

        return best;
    }

    private static LogWindowGeometry Copy(LogWindowGeometry source) => new()
    {
        X = source.X,
        Y = source.Y,
        Width = source.Width,
        Height = source.Height,
        IsMaximized = source.IsMaximized,
    };
}
