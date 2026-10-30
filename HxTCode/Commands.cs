namespace HxTCode;

public enum Command { None, Settings, Clear, Resume, Jobs, Quit, Unknown }

public static class Commands
{
    public static readonly IReadOnlyList<(string Name, string Description, Command Command)> All = [
        ("settings", "Endpoint and model", Command.Settings),
        ("clear", "Start a new conversation", Command.Clear),
        ("resume", "Go back to a saved conversation", Command.Resume),
        ("jobs", "Commands running in the background", Command.Jobs),
        ("quit", "Leave (Ctrl+C)", Command.Quit),
    ];

    // "/name" (spaces around it are fine). None when the text isn't a command at all.
    public static Command Parse(string text)
    {
        string trimmed = text.Trim();
        if (!trimmed.StartsWith('/'))
            return Command.None;
        string name = trimmed[1..];
        foreach (var entry in All)
            if (string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase))
                return entry.Command;
        return Command.Unknown;
    }
}
