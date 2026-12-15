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

    public static string Message(string summary) => Header + "\n\n" + summary.Trim();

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
        string ask =
            "Stop the work here and write a summary of this conversation so far, so that it can go on with only your " +
            "summary and no other memory of it. Do not call any tools. Write a dense summary in markdown with these sections: " +
            "Goals, Decisions, Files (each file looked at or changed, and how), Current state, Next steps. " +
            "Keep exact names, paths, commands, errors and small bits of code that matter. " +
            "Write only the summary: no greeting, no questions.";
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
