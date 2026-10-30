namespace HxTCode;

public enum Command { None, Settings, Clear, Resume, Jobs, Compact, Mcp, Plan, Init, Memory, Quit, Unknown }

public static class Commands
{
    public static readonly IReadOnlyList<(string Name, string Description, Command Command)> All = [
        ("settings", "Endpoint and model", Command.Settings),
        ("clear", "Start a new conversation", Command.Clear),
        ("resume", "Go back to a saved conversation", Command.Resume),
        ("jobs", "Commands running in the background", Command.Jobs),
        ("compact", "Summarize the conversation to free context (/compact focus...)", Command.Compact),
        ("mcp", "MCP servers: tools, reconnect, disable (/mcp reload: read the config again)", Command.Mcp),
        ("plan", "Plan mode on/off: look around and plan first, change nothing", Command.Plan),
        ("init", "Have the model write HXTCODE.md for this project", Command.Init),
        ("memory", "Memories and instructions files", Command.Memory),
        ("quit", "Leave (Ctrl+C)", Command.Quit),
    ];

    // "/name" (spaces around it are fine); /compact and /mcp may have text after it. None when the text
    // isn't a command at all.
    public static Command Parse(string text)
    {
        string trimmed = text.Trim();
        if (!trimmed.StartsWith('/'))
            return Command.None;
        string name = Name(trimmed);
        bool more = name.Length < trimmed.Length - 1;
        foreach (var entry in All)
            if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase) && (!more || entry.Command is Command.Compact or Command.Mcp))
                return entry.Command;
        return Command.Unknown;
    }

    // What comes after the command's name ("" when nothing).
    public static string Argument(string text)
    {
        string trimmed = text.Trim();
        return trimmed.StartsWith('/') ? trimmed[(1 + Name(trimmed).Length)..].Trim() : "";
    }

    // The word after the '/'.
    private static string Name(string trimmed)
    {
        int end = trimmed.IndexOfAny([' ', '\t', '\r', '\n']);
        return end < 0 ? trimmed[1..] : trimmed[1..end];
    }

    // What can't run while an answer does: "!command", /clear, /resume and /compact. Messages get queued, and
    // /settings and /quit are fine.
    public static bool NeedsIdle(string text) =>
        Shell.Command(text) != null || Parse(text) is Command.Clear or Command.Resume or Command.Compact;
}
