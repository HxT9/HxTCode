namespace HxTCode;

// How a turn stopped waiting on the model: the answer is done, it failed, a question waits for the
// user, or a "!" command finished.
public enum TurnEnd { Answered, Failed, Asking, CommandDone }

// A turn that took long enough to tell the user about. Alert: ring and notify too (the window isn't
// focused, or nobody knows); without it, the note on screen is enough.
public sealed record LongTurn(TimeSpan Took, bool Alert);

// Times turns and decides when one is worth a notification: longer than the threshold, and the
// alert only while the terminal isn't focused (when the terminal tells; if it never did, always).
public sealed class LongTurns(Func<DateTime> now)
{
    public const int DefaultSeconds = 10;

    private DateTime? started;
    private bool? focused;

    public LongTurns() : this(() => DateTime.UtcNow) { }

    public bool? Focused => focused;

    public void Start() => started = now();

    public void Focus(bool focused) => this.focused = focused;

    // The turn is over (a question counts: the user answers, then a new one starts). Null when it
    // was short, notifications are off, or no turn was running.
    public LongTurn? End(NotifyMode mode, TimeSpan threshold)
    {
        if (started is not { } start)
            return null;
        started = null;
        TimeSpan took = now() - start;
        if (mode == NotifyMode.Off || took < threshold)
            return null;
        return new LongTurn(took, focused != true);
    }

    // "Answer done in 42s", for the toast and the notification.
    public static string Text(TurnEnd end, TimeSpan took)
    {
        string what = end switch {
            TurnEnd.Answered => "Answer done",
            TurnEnd.Failed => "Answer failed",
            TurnEnd.Asking => "A question waits for you",
            _ => "Command done",
        };
        int seconds = (int)Math.Round(took.TotalSeconds);
        string time = seconds < 60 ? $"{seconds}s" : $"{seconds / 60}m {seconds % 60}s";
        return end == TurnEnd.Asking ? $"{what} (after {time})" : $"{what} in {time}";
    }
}
