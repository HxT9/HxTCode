namespace HxTCode;

// A key that only counts when pressed twice in a short time (Ctrl+C to quit).
public sealed class DoubleTap(TimeSpan window, TimeProvider? time = null)
{
    private readonly TimeProvider time = time ?? TimeProvider.System;
    private long? first;

    // True on the second press inside the window; a late press starts over.
    public bool Press()
    {
        long now = time.GetTimestamp();
        if (first is { } then && time.GetElapsedTime(then, now) <= window) {
            first = null;
            return true;
        }
        first = now;
        return false;
    }
}
