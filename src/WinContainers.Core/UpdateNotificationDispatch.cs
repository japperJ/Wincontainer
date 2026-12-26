namespace WinContainers.Core;

/// <summary>
/// Pure delivery policy for UI-thread notifications. Runs inline when the caller already
/// owns UI-thread access or no dispatcher queue exists, enqueues otherwise, and reports a
/// dropped notification when the queue rejects work during shutdown.
/// </summary>
public static class UpdateNotificationDispatch
{
    public static bool Deliver(
        bool hasThreadAccess,
        Func<Action, bool>? enqueue,
        Action action,
        Action? onDropped = null)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (hasThreadAccess || enqueue is null)
        {
            action();
            return true;
        }

        if (enqueue(action))
        {
            return true;
        }

        onDropped?.Invoke();
        return false;
    }
}
