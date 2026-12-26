namespace WinContainers_App.Services;

/// <summary>Physical-pixel rectangle for a non-client passthrough region.</summary>
public readonly record struct PassthroughRect(int X, int Y, int Width, int Height);

/// <summary>Merged native passthrough regions plus ownership and change information.</summary>
public sealed record PassthroughRegionUpdate(
    IReadOnlyList<PassthroughRect> Regions,
    PassthroughRect? OwnedRect,
    bool Changed);

/// <summary>
/// Pure geometry and region reconciliation for the title-bar download indicator. DIP bounds are
/// scaled to physical pixels with rounding; region reconciliation preserves passthrough regions
/// owned by other title-bar elements, restores the indicator rect if another owner replaced the
/// native list, and only claims a rect it actually added. UI-free so the math and ownership
/// behavior are unit tested.
/// </summary>
public static class DownloadIndicatorLayout
{
    public static PassthroughRect? ComputePassthroughRect(
        bool isVisible,
        double x,
        double y,
        double width,
        double height,
        double rasterizationScale)
    {
        if (!isVisible
            || !double.IsFinite(x)
            || !double.IsFinite(y)
            || !double.IsFinite(width)
            || !double.IsFinite(height)
            || width <= 0
            || height <= 0
            || !double.IsFinite(rasterizationScale)
            || rasterizationScale <= 0)
        {
            return null;
        }

        return new PassthroughRect(
            (int)Math.Round(x * rasterizationScale),
            (int)Math.Round(y * rasterizationScale),
            (int)Math.Round(width * rasterizationScale),
            (int)Math.Round(height * rasterizationScale));
    }

    public static double? ComputeRightPaddingDip(double rightInset, double rasterizationScale)
    {
        if (!double.IsFinite(rightInset)
            || rightInset < 0
            || !double.IsFinite(rasterizationScale)
            || rasterizationScale <= 0)
        {
            return null;
        }

        return rightInset / rasterizationScale;
    }

    public static PassthroughRegionUpdate ReconcilePassthroughRegions(
        IReadOnlyList<PassthroughRect> existingRegions,
        PassthroughRect? previousOwnedRect,
        PassthroughRect? desiredRect)
    {
        ArgumentNullException.ThrowIfNull(existingRegions);

        var merged = new List<PassthroughRect>(existingRegions);
        var owned = previousOwnedRect;

        if (desiredRect is null)
        {
            if (owned is { } removed)
            {
                merged.Remove(removed);
            }

            owned = null;
        }
        else if (desiredRect == owned)
        {
            if (!merged.Contains(desiredRect.Value))
            {
                merged.Add(desiredRect.Value);
            }
        }
        else
        {
            if (owned is { } previous)
            {
                merged.Remove(previous);
            }

            if (merged.Contains(desiredRect.Value))
            {
                // An identical rect already belongs to another owner; leave it alone
                // and do not claim ownership of it.
                owned = null;
            }
            else
            {
                merged.Add(desiredRect.Value);
                owned = desiredRect;
            }
        }

        var changed = !merged.SequenceEqual(existingRegions);
        return new PassthroughRegionUpdate(merged, owned, changed);
    }
}
