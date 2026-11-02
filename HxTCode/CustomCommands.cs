using System.Text.RegularExpressions;

namespace HxTCode;

// A slash command of the user's own: a markdown file whose text goes to the model as the message.
// `Project` when it comes from the project's .hxtcode/commands, else from the user's commands folder.
public sealed partial record CustomCommand(string Name, string Description, string Body, bool Project)
{
    // The message for "/name arguments": $ARGUMENTS is all of them, $1, $2... one each (missing ones
    // are empty). A body that uses none of them gets the arguments on a line of their own at the end.
    public string Expand(string arguments)
    {
        arguments = arguments.Trim();
        IReadOnlyList<string> each = CustomCommands.SplitArguments(arguments);
        bool used = false;
        string text = Placeholder().Replace(Body, m => {
            used = true;
            if (m.Groups[1].Value == "ARGUMENTS")
                return arguments;
            int index = int.Parse(m.Groups[1].Value) - 1;
            return index >= 0 && index < each.Count ? each[index] : "";
        });
        return used || arguments.Length == 0 ? text : text.TrimEnd() + "\n\n" + arguments;
    }

    // What the "/" list shows next to the name.
    public string Shown => (Description.Length > 0 ? Description + " " : "") + (Project ? "(project)" : "(user)");

    // Its text has $ARGUMENTS or $1, $2...
    public bool TakesArguments => Placeholder().IsMatch(Body);

    [GeneratedRegex(@"\$(ARGUMENTS|\d+)")]
    private static partial Regex Placeholder();
}

public static class CustomCommands
{
    // The project's commands, then the user's ones it doesn't have. Names of built-in commands,
    // and names with spaces, don't count.
    public static IReadOnlyList<CustomCommand> Load(string projectRoot, string userFolder)
    {
        var found = new List<CustomCommand>();
        var names = new HashSet<string>(Commands.All.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var (folder, project) in new[] { (Path.Combine(projectRoot, ".hxtcode", "commands"), true), (userFolder, false) })
            foreach (string file in Files(folder))
                if (names.Add(Path.GetFileNameWithoutExtension(file)) && Read(file, project) is { } command)
                    found.Add(command);
        return found.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static IEnumerable<string> Files(string folder)
    {
        try {
            return Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*.md").Where(f => !Path.GetFileNameWithoutExtension(f).Any(char.IsWhiteSpace)).Order(StringComparer.OrdinalIgnoreCase)
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return [];
        }
    }

    // Null when the file can't be read.
    public static CustomCommand? Read(string file, bool project)
    {
        string text;
        try {
            text = File.ReadAllText(file);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
            return null;
        }
        var (description, body) = Frontmatter(text);
        return new CustomCommand(Path.GetFileNameWithoutExtension(file), description, body, project);
    }

    // The "description:" of a "---" block at the top, and the text after the block.
    public static (string Description, string Body) Frontmatter(string text)
    {
        string[] lines = text.ReplaceLineEndings("\n").Split('\n');
        if (lines.Length == 0 || lines[0].Trim() != "---")
            return ("", text.Trim());
        int end = Array.FindIndex(lines, 1, line => line.Trim() == "---");
        if (end < 0)
            return ("", text.Trim());
        string description = "";
        foreach (string line in lines[1..end]) {
            int colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals("description", StringComparison.OrdinalIgnoreCase))
                description = line[(colon + 1)..].Trim().Trim('"', '\'');
        }
        return (description, string.Join('\n', lines[(end + 1)..]).Trim());
    }

    // "/name the arguments" as the name and the rest; null when the text isn't a slash command.
    public static (string Name, string Arguments)? Parse(string text)
    {
        string trimmed = text.Trim();
        if (!trimmed.StartsWith('/') || trimmed.Length == 1)
            return null;
        int space = trimmed.IndexOfAny([' ', '\t', '\n']);
        return space < 0 ? (trimmed[1..], "") : (trimmed[1..space], trimmed[(space + 1)..].Trim());
    }

    // The custom command `text` calls, if any.
    public static CustomCommand? Find(IReadOnlyList<CustomCommand> commands, string text) =>
        Parse(text) is { } call ? commands.FirstOrDefault(c => c.Name.Equals(call.Name, StringComparison.OrdinalIgnoreCase)) : null;

    // The "/" list: the built-in commands, then the custom ones.
    // The "/" list: name, arguments ("[args]" for an own command that puts them in its text), description.
    public static IReadOnlyList<(string Name, string Arguments, string Description)> Suggestions(IReadOnlyList<CustomCommand> commands) =>
        Commands.All.Select(c => (c.Name, c.Arguments, c.Description))
            .Concat(commands.Select(c => (c.Name, c.TakesArguments ? "[args]" : "", c.Shown))).ToList();

    // For the system prompt: how to make a command when the user asks for one.
    public static string ForModel(string userFolder) =>
        "The user can save prompts as slash commands. When they ask you to make one, write a markdown file: " +
        $"{Path.Combine(".hxtcode", "commands", "<name>.md")} in the project for this project only, or " +
        $"{Path.Combine(userFolder, "<name>.md")} for every project (ask which if they don't say). " +
        "It starts with a front matter line \"description: what it does\" between --- lines, then the prompt. " +
        "In the prompt, $ARGUMENTS is what the user types after /name, and $1, $2... are its single words. " +
        "The name is the file name: lowercase, no spaces, and not a built-in command. The user then runs it as /name.";

    // Words split by spaces; "double quotes" keep spaces in one.
    public static IReadOnlyList<string> SplitArguments(string arguments)
    {
        var words = new List<string>();
        foreach (Match m in Regex.Matches(arguments, "\"([^\"]*)\"|(\\S+)"))
            words.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        return words;
    }
}
