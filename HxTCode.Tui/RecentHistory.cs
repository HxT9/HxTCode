using HxTCode.Connections;

namespace HxTCode;

// A long chat opens on its last messages only: drawing thousands of them took seconds and hundreds
// of MB. The earlier ones load from a row on top ("Load 50 · 100 · All").
// Only the screen: Telegram keeps its own messages, it draws nothing back, so it has no such row.
public static class RecentHistory
{
    public const int Shown = 50;

    // Where to start drawing to show the last `count` messages. Never on a tool result: its card
    // needs the call before it, so the start moves back to that.
    public static int Start(IReadOnlyList<SessionEntry> entries, int count) =>
        Fit(entries, Math.Max(0, entries.Count - count));

    // The start once `count` more earlier messages are loaded.
    public static int More(IReadOnlyList<SessionEntry> entries, int start, int count) =>
        Fit(entries, count >= start ? 0 : start - count);

    private static int Fit(IReadOnlyList<SessionEntry> entries, int start)
    {
        while (start > 0 && start < entries.Count && entries[start].Message.Role == ChatRole.Tool)
            --start;
        return start;
    }
}
