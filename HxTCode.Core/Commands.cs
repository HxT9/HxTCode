using HxTCode.Connections;

namespace HxTCode;

public enum Command { None, Help, Settings, Clear, Resume, Jobs, Compact, Mcp, Plan, Thinking, Init, Memory, HxtCacheContext, Sessions, Quit, Unknown }

public static class Commands
{
    // "/name [arguments]".
    public static readonly IReadOnlyList<(string Name, string Arguments, string Description, Command Command)> All = [
        ("help", "", "Keys, commands, and how to add your own", Command.Help),
        ("settings", "", "Endpoint and model, style, permissions... (also /config)", Command.Settings),
        ("clear", "", "Start a new conversation", Command.Clear),
        ("resume", "", "Go back to a saved conversation", Command.Resume),
        ("sessions", "", "The sessions on the HxTCode server: join one", Command.Sessions),
        ("jobs", "", "Commands running in the background", Command.Jobs),
        ("compact", "[focus]", "Summarize the conversation to free context, keeping most of the focus", Command.Compact),
        ("mcp", "[reload]", "MCP servers: tools, reconnect, disable; reload reads the config again", Command.Mcp),
        ("plan", "", "Plan mode on/off: look around and plan first, change nothing", Command.Plan),
        ("thinking", "", "How hard the model thinks: off, low, medium, high", Command.Thinking),
        ("init", "", "Have the model write HXTCODE.md for this project", Command.Init),
        ("memory", "", "Memories and instructions files", Command.Memory),
        ("hxt_cache_context", "", "HxT Model Engine: save this chat's context cache to the engine's disk, so it loads fast later",
            Command.HxtCacheContext),
        ("quit", "", "Leave (Ctrl+C)", Command.Quit),
    ];

    // The values a command's first argument takes: after "/name " the list shows them, Tab puts one in.
    public static readonly IReadOnlyDictionary<string, string[]> Choices =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase) { ["mcp"] = ["reload"] };

    // Commands only for one endpoint: the "/" list offers them only then.
    public static bool Offered(string name, IConnection connection) =>
        !name.Equals("hxt_cache_context", StringComparison.OrdinalIgnoreCase) || connection is HxtModelEngineConnection;

    // Other names for some commands (not in the list: the one they stand for says them).
    public static readonly IReadOnlyDictionary<string, Command> Aliases =
        new Dictionary<string, Command>(StringComparer.OrdinalIgnoreCase) { ["config"] = Command.Settings };

    // "/name" (spaces around it are fine); /compact and /mcp may have text after it. None when the text
    // isn't a command at all.
    public static Command Parse(string text)
    {
        string trimmed = text.Trim();
        if (!trimmed.StartsWith('/'))
            return Command.None;
        string name = Name(trimmed);
        bool more = name.Length < trimmed.Length - 1;
        Command found = Aliases.GetValueOrDefault(name, Command.Unknown);
        foreach (var entry in All)
            if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                found = entry.Command;
        return found is Command.Unknown || !more || found is Command.Compact or Command.Mcp ? found : Command.Unknown;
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
