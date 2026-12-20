namespace WinContainers.Core.Logging;

/// <summary>
/// Per-view tailing state for a log surface: an explicit pause plus an auto-scroll pin that
/// follows the end until the user scrolls away from it. Views feed user scrolls in and use
/// <see cref="ShouldAutoScroll"/> to decide whether to snap to the newest line. UI-free so the
/// decision is unit tested.
/// </summary>
public sealed class LogTailState
{
    /// <summary>Distance from the end, in pixels, that still counts as "at the bottom".</summary>
    public const double BottomThreshold = 24;

    /// <summary>True when the user paused tailing explicitly.</summary>
    public bool IsPaused { get; private set; }

    /// <summary>True when the view is pinned to the newest line.</summary>
    public bool IsPinnedToBottom { get; private set; } = true;

    /// <summary>True when new lines should scroll into view.</summary>
    public bool ShouldAutoScroll => !IsPaused && IsPinnedToBottom;

    /// <summary>True when the scroll offset is within the threshold of the end.</summary>
    public static bool IsAtBottom(
        double verticalOffset,
        double scrollableHeight,
        double threshold = BottomThreshold) =>
        scrollableHeight - verticalOffset <= threshold;

    /// <summary>Holds the view until <see cref="Resume"/>.</summary>
    public void Pause()
    {
        IsPaused = true;
        IsPinnedToBottom = false;
    }

    /// <summary>Releases an explicit pause and snaps back to the newest line.</summary>
    public void Resume()
    {
        IsPaused = false;
        IsPinnedToBottom = true;
    }

    /// <summary>
    /// Records a user-initiated scroll. Returns true when the view should snap to the end,
    /// which happens only while not explicitly paused and only once the user is back at the
    /// bottom.
    /// </summary>
    public bool OnUserScrolled(bool atBottom)
    {
        if (IsPaused)
        {
            return false;
        }

        IsPinnedToBottom = atBottom;
        return IsPinnedToBottom;
    }
}
