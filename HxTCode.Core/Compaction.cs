using HxTCode.Connections;

namespace HxTCode;

// When to compact by itself: once the context is this full (in percent).
public sealed class CompactOptions
{
    public bool Auto { get; set; } = true;
    public int Percent { get; set; } = 85;
}

// The conversation so far swapped for a summary of it, so it goes on in a context that has room.
public static class Compaction
{
    // Starts the message that holds the summary.
    public const string Header = "[The conversation so far was compacted to save context. This is a summary of it.]";

    // The choices in /settings: off, then compact at one of these.
    public static readonly int[] Percents = [70, 75, 80, 85, 90, 95];

    // The summary, then the last messages word for word (see Recent).
    public static string Message(string summary, string? recent = null) =>
        Header + "\n\n" + summary.Trim() + (recent is { Length: > 0 } ? "\n\n" + recent : "") +
        "\n\n[End of the summary. Go on from here, without a recap.]";

    // How many of the last messages stay as they were, and how long each may be.
    public const int RecentCount = 5;
    public const int RecentChars = 2000;

    // The last few things the user and the model said (no tool calls or results, no older summary), as
    // they were, each cut to RecentChars; null when there are none.
    public static string? Recent(IEnumerable<ChatMessage> messages)
    {
        var said = messages
            .Where(m => m.Role == ChatRole.User && !IsSummary(m) || m.Role == ChatRole.Assistant && !string.IsNullOrWhiteSpace(m.Content))
            .TakeLast(RecentCount)
            .Select(m => $"**{(m.Role == ChatRole.User ? "User" : "Assistant")}:**\n" +
                (m.Content.Length > RecentChars ? m.Content[..RecentChars] + "… (cut)" : m.Content.Trim()))
            .ToList();
        return said.Count == 0 ? null : "## Latest messages, word for word\n\n" + string.Join("\n\n", said);
    }

    public static bool IsSummary(ChatMessage message) =>
        message.Role == ChatRole.User && message.Content.StartsWith(Header, StringComparison.Ordinal);

    // The last known context use is at the threshold or over it.
    public static bool Due(ChatUsage usage, int? contextSize, CompactOptions options) =>
        options.Auto && contextSize is > 0 && usage.Context > 0 && usage.Context * 100L >= (long)contextSize.Value * options.Percent;

    // The settings choice for the options (0 is off) and back.
    public static int Choice(CompactOptions options)
    {
        if (!options.Auto)
            return 0;
        int closest = 0;
        for (int i = 1; i < Percents.Length; ++i)
            if (Math.Abs(Percents[i] - options.Percent) < Math.Abs(Percents[closest] - options.Percent))
                closest = i;
        return closest + 1;
    }

    public static void Choose(CompactOptions options, int choice)
    {
        options.Auto = choice > 0 && choice <= Percents.Length;
        if (options.Auto)
            options.Percent = Percents[choice - 1];
    }

    public static string[] ChoiceNames() =>
        ["Off", .. Percents.Select(p => $"When the context is {p}% full")];

    // The last message of the request for the summary. The request is the conversation as the model
    // last saw it (system prompt, tools, messages) with this after it: the engine's cache has all of
    // that already, so only this is new to it. `focus` is what the user wants it to keep most.
    public static string Ask(string? focus)
    {
        // Said plainly: models trained on context compaction know the task by its name.
        string ask =
            "[Context compaction] The context is nearly full, so this conversation is being compacted: everything above " +
            "will be replaced by the summary you write now, and the work goes on from it with no other memory. " +
            "Do not call any tools. Write only the summary, in markdown, with these sections:\n" +
            "1. Goals: what the user asked for, and the rules and preferences they gave.\n" +
            "2. User messages: every message the user wrote, in order, one line each; quote instructions and " +
            "corrections word for word.\n" +
            "3. Decisions: what was chosen and why.\n" +
            "4. Files: each file looked at or changed, and how.\n" +
            "5. Errors and fixes: what failed, why, and what fixed it, so it isn't tried again.\n" +
            "6. Current work: exactly what was being done in the last steps, and the last tool result.\n" +
            "7. Still running: background jobs, subagents and the task list, with their ids and state.\n" +
            "8. Next step: only the step the user asked for, with a quote of their latest request; nothing new.\n" +
            "Keep exact names, paths, commands, errors and small bits of code that matter. Be dense: as long as it needs, " +
            "no filler, no greeting, no questions.";
        if (!string.IsNullOrWhiteSpace(focus))
            ask += " Focus most on: " + focus.Trim();
        return ask;
    }

    // The messages the model sees: from the last compaction on, with the thinking they came with.
    public static IEnumerable<ChatMessage> ForModel(IReadOnlyList<SessionEntry> entries)
    {
        int start = 0;
        for (int i = 0; i < entries.Count; ++i)
            if (entries[i].Compacted)
                start = i;
        return entries.Skip(start).Select(e => e.Message.Role == ChatRole.Assistant && !string.IsNullOrEmpty(e.Thinking)
            ? e.Message with { Reasoning = e.Thinking } : e.Message);
    }

    // Rough tokens for a text, until the server counts again.
    public static int Tokens(string text) => (text.Length + 3) / 4;
}
