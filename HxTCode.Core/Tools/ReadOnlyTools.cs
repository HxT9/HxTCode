using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HxTCode.Connections;

namespace HxTCode.Tools;

// Reads a text file, with line numbers, a window of lines at a time.
public sealed class ReadFileTool(Workspace workspace) : IReadOnlyTool
{
    public const int DefaultLimit = 400;
    public const int MaxLineLength = 500;
    public const int MaxChars = 40_000;

    public ToolSpec Spec { get; } = new("read_file",
        "Read a text file from the workspace. Lines come numbered from 1. Long files come in parts: " +
        "use offset and limit to read more.",
        ToolBox.Schema(["path"],
            ("path", "string", "File path, relative to the workspace, or absolute (outside it the user is asked first)."),
            ("offset", "integer", "First line to read, from 1. Default 1."),
            ("limit", "integer", $"How many lines to read. Default {DefaultLimit}.")));

    public string Title(JsonObject arguments) => "Read " + workspace.Shown(ToolBox.Text(arguments, "path"));

    public ToolResult Run(JsonObject arguments, CancellationToken cancel)
    {
        string path = ToolBox.Required(arguments, "path");
        string full = workspace.Resolve(path);
        if (Directory.Exists(full))
            throw new ToolException($"{path} is a folder. Use glob to list its files.");
        if (!File.Exists(full))
            throw new ToolException($"{path} does not exist.");
        if (Images.MediaType(full) != null) {
            string size = Images.Summary(new FileInfo(full).Length);
            return new ToolResult($"{path} is an image ({size}): it can't be read as text. The user can attach it to a message with @{path}.",
                size, true);
        }
        if (!Workspace.IsText(full))
            throw new ToolException($"{path} is not a text file.");

        int offset = Math.Max(1, ToolBox.Number(arguments, "offset") ?? 1);
        int limit = Math.Max(1, ToolBox.Number(arguments, "limit") ?? DefaultLimit);
        string[] lines = File.ReadAllLines(full);
        if (lines.Length == 0)
            return new ToolResult("(empty file)", "empty", true);
        if (offset > lines.Length)
            throw new ToolException($"{path} has only {Plural(lines.Length, "line")}.");

        var text = new StringBuilder();
        int width = Math.Min(lines.Length, offset - 1 + limit).ToString().Length;
        int last = offset - 1;
        for (int i = offset - 1; i < lines.Length && i < offset - 1 + limit; ++i) {
            cancel.ThrowIfCancellationRequested();
            string line = lines[i].Length > MaxLineLength ? lines[i][..MaxLineLength] + " [...]" : lines[i];
            if (text.Length + line.Length > MaxChars && i > offset - 1)
                break;
            text.Append((i + 1).ToString().PadLeft(width)).Append("  ").Append(line).Append('\n');
            last = i + 1;
        }
        if (last < lines.Length)
            text.Append($"({lines.Length - last} more lines: read on with offset {last + 1})\n");

        string summary = offset == 1 && last == lines.Length ? Plural(lines.Length, "line")
            : $"lines {offset}-{last} of {lines.Length}";
        return new ToolResult(text.ToString(), summary, true);
    }

    internal static string Plural(int count, string word, string? words = null) =>
        $"{count} {(count == 1 ? word : words ?? word + "s")}";
}

// Finds files by name pattern.
public sealed class GlobTool(Workspace workspace) : IReadOnlyTool
{
    public const int MaxFiles = 200;

    public ToolSpec Spec { get; } = new("glob",
        "Find files by name. \"*\" matches within one folder, \"**\" across folders, \"{a,b}\" either. " +
        "A pattern without \"/\" matches file names at any depth: \"*.cs\" finds every C# file. " +
        "Build output and hidden folders are skipped.",
        ToolBox.Schema(["pattern"],
            ("pattern", "string", "Glob pattern, e.g. \"**/*.cs\" or \"src/**/Test*.py\"."),
            ("path", "string", "Folder to search in, relative to the workspace or absolute. Default: the whole workspace.")));

    public string Title(JsonObject arguments) => "Glob " + (ToolBox.Text(arguments, "pattern") ?? "?") + In(workspace, arguments);

    internal static string In(Workspace workspace, JsonObject arguments) =>
        ToolBox.Text(arguments, "path") is { Length: > 0 } path && path != "." ? " in " + workspace.Shown(path) : "";

    public ToolResult Run(JsonObject arguments, CancellationToken cancel)
    {
        Regex glob = Workspace.Glob(ToolBox.Required(arguments, "pattern"));
        string folder = Folder(workspace, arguments);

        var found = new List<string>();
        int total = 0;
        foreach (string file in workspace.Files(folder, cancel)) {
            // Matched from the folder searched, which may hold the workspace (a parent) or be outside it.
            string inFolder = Path.GetRelativePath(folder, Path.Combine(workspace.Root, file)).Replace('\\', '/');
            if (!glob.IsMatch(inFolder))
                continue;
            if (++total <= MaxFiles)
                found.Add(file);
        }
        if (total == 0)
            return new ToolResult("No files match.", "no files", true);
        string text = string.Join('\n', found) + '\n';
        if (total > MaxFiles)
            text += $"({total - MaxFiles} more files: narrow the pattern)\n";
        return new ToolResult(text, ReadFileTool.Plural(total, "file"), true);
    }

    internal static string Folder(Workspace workspace, JsonObject arguments)
    {
        string? path = ToolBox.Text(arguments, "path");
        string folder = workspace.Resolve(path);
        if (!Directory.Exists(folder))
            throw new ToolException($"{path} is not a folder.");
        return folder;
    }
}

// Searches inside files for a regex.
public sealed class GrepTool(Workspace workspace) : IReadOnlyTool
{
    public const int MaxMatches = 200;
    public const int MaxFileSize = 2 * 1024 * 1024;

    public ToolSpec Spec { get; } = new("grep",
        "Search file contents with a regular expression (.NET syntax). Answers \"path:line: text\" for every " +
        "matching line. Build output, hidden folders and binary files are skipped.",
        ToolBox.Schema(["pattern"],
            ("pattern", "string", "Regular expression to look for."),
            ("path", "string", "Folder or file to search, relative to the workspace or absolute. Default: the whole workspace."),
            ("glob", "string", "Only search files whose names match this glob, e.g. \"*.cs\"."),
            ("ignore_case", "boolean", "Match upper and lower case alike. Default false.")));

    public string Title(JsonObject arguments) =>
        $"Grep \"{ToolBox.Text(arguments, "pattern") ?? "?"}\"" + GlobTool.In(workspace, arguments);

    public ToolResult Run(JsonObject arguments, CancellationToken cancel)
    {
        string pattern = ToolBox.Required(arguments, "pattern");
        Regex regex;
        try {
            var options = ToolBox.Flag(arguments, "ignore_case") ? RegexOptions.IgnoreCase : RegexOptions.None;
            regex = new Regex(pattern, options, TimeSpan.FromSeconds(1));
        }
        catch (ArgumentException e) {
            throw new ToolException($"Not a valid regular expression: {e.Message}");
        }
        Regex? names = ToolBox.Text(arguments, "glob") is { Length: > 0 } glob ? Workspace.Glob(glob) : null;

        string target = workspace.Resolve(ToolBox.Text(arguments, "path"));
        IEnumerable<string> files = File.Exists(target) ? [workspace.Relative(target)] : workspace.Files(GlobTool.Folder(workspace, arguments), cancel);

        var text = new StringBuilder();
        int matches = 0;
        var hitFiles = new HashSet<string>();
        foreach (string file in files) {
            if (names != null && !names.IsMatch(file))
                continue;
            string full = Path.Combine(workspace.Root, file);
            if (new FileInfo(full).Length > MaxFileSize || !Workspace.IsText(full))
                continue;
            int number = 0;
            foreach (string line in File.ReadLines(full)) {
                cancel.ThrowIfCancellationRequested();
                ++number;
                bool hit;
                try {
                    hit = regex.IsMatch(line);
                }
                catch (RegexMatchTimeoutException) {
                    throw new ToolException("The regular expression is too slow. Make it simpler.");
                }
                if (!hit)
                    continue;
                hitFiles.Add(file);
                if (++matches <= MaxMatches) {
                    string shown = line.Trim();
                    if (shown.Length > ReadFileTool.MaxLineLength)
                        shown = shown[..ReadFileTool.MaxLineLength] + " [...]";
                    text.Append(file).Append(':').Append(number).Append(": ").Append(shown).Append('\n');
                }
            }
        }
        if (matches == 0)
            return new ToolResult("No matches.", "no matches", true);
        if (matches > MaxMatches)
            text.Append($"({matches - MaxMatches} more matches: narrow the search)\n");
        return new ToolResult(text.ToString(),
            $"{ReadFileTool.Plural(matches, "match", "matches")} in {ReadFileTool.Plural(hitFiles.Count, "file")}", true);
    }
}
