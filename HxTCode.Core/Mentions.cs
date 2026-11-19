using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode;

// "@path" in a prompt: the file (or folder listing) goes to the model with the message.
public sealed record Mention(int Start, string Path);

// What a prompt's mentions added for the model, one short line per attached path for the screen,
// and the pictures that go along.
public sealed record Attached(string ForModel, IReadOnlyList<(string Path, string Summary)> Paths, IReadOnlyList<ChatImage> Images);

public static partial class Mentions
{
    // At most this many paths are attached, and this much text in all.
    public const int MaxPaths = 10;
    public const int MaxChars = 120_000;
    // Rows offered by the "@" picker.
    public const int MaxCandidates = 50;
    // Files listed for the picker; a bigger project shows only the first ones.
    public const int MaxFiles = 20_000;

    // Punctuation that ends a sentence rather than a path: "look at @src/App.cs, then...".
    private static readonly char[] Trailing = [',', ';', ':', '!', '?', ')', ']', '}', '"', '\'', '.'];

    // Every "@word" that starts the text or follows a space or an opening bracket or quote: so
    // a@b.com is no mention. @"a path with spaces" is read up to its closing quote.
    public static IReadOnlyList<Mention> Parse(string text)
    {
        var found = new List<Mention>();
        for (int i = 0; i < text.Length; ++i) {
            if (text[i] != '@' || (i > 0 && !char.IsWhiteSpace(text[i - 1]) && "([{\"'".IndexOf(text[i - 1]) < 0))
                continue;
            if (i + 1 < text.Length && text[i + 1] == '"' && text.IndexOf('"', i + 2) is int close and > 0
                && text.IndexOf('\n', i + 2, close - i - 2) < 0) {
                if (close > i + 2)
                    found.Add(new Mention(i, text[(i + 2)..close]));
                i = close;
                continue;
            }
            int end = i + 1;
            while (end < text.Length && !char.IsWhiteSpace(text[end]))
                ++end;
            string path = text[(i + 1)..end];
            // "@." and "@.." are folders; other trailing dots end the sentence.
            if (path.Trim('.').Length > 0)
                path = path.TrimEnd(Trailing);
            if (path.Length > 0)
                found.Add(new Mention(i, path));
            i = end - 1;
        }
        return found;
    }

    // The mention for `path`: quoted when it holds a space.
    public static string Quote(string path) => path.Any(char.IsWhiteSpace) ? $"@\"{path}\"" : "@" + path;

    // The paths for the "@" picker that fit `query`, best first: the name starts with it, then the path
    // does, then holds it, then holds its letters in order.
    public static IReadOnlyList<string> Candidates(IEnumerable<string> paths, string query, int max = MaxCandidates)
    {
        var ranked = new List<(int Rank, string Path)>();
        foreach (string path in paths)
            if (Rank(path, query) is int rank and >= 0)
                ranked.Add((rank, path));
        return ranked.OrderBy(r => r.Rank).ThenBy(r => r.Path.Length).ThenBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
            .Take(max).Select(r => r.Path).ToList();
    }

    private static int Rank(string path, string query)
    {
        const StringComparison Case = StringComparison.OrdinalIgnoreCase;
        if (query.Length == 0)
            return 0;
        string name = System.IO.Path.GetFileName(path.TrimEnd('/'));
        if (name.StartsWith(query, Case))
            return 0;
        if (path.StartsWith(query, Case))
            return 1;
        if (path.Contains(query, Case))
            return 2;
        int at = 0;
        foreach (char c in path)
            if (at < query.Length && char.ToLowerInvariant(c) == char.ToLowerInvariant(query[at]))
                ++at;
        return at == query.Length ? 3 : -1;
    }

    // The project's files and the folders holding them ("src/"), for the picker.
    public static IReadOnlyList<string> Listing(Workspace workspace, int max = MaxFiles)
    {
        var paths = new List<string>();
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string file in workspace.Files(workspace.Root).Take(max)) {
            for (int slash = file.IndexOf('/'); slash >= 0; slash = file.IndexOf('/', slash + 1))
                if (folders.Add(file[..(slash + 1)]))
                    paths.Add(file[..(slash + 1)]);
            paths.Add(file);
        }
        return paths;
    }

    // Where pictures pasted into the prompt are saved: ~/.HxTCode/images.
    public static string PastedFolder => System.IO.Path.Combine(SessionStore.DefaultRoot, "images");

    private static bool IsPasted(string file, string folder) =>
        string.Equals(System.IO.Path.GetDirectoryName(file), System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(folder)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    // `prompt` with what its mentions point at added below it: a file as read_file reads it (capped,
    // numbered lines), a folder as the files in it. A path that doesn't exist stays plain text; one
    // outside the project is read only if the user allows it, like the tools' reads.
    public static async Task<Attached> AttachAsync(string prompt, ToolBox tools, Workspace workspace, CancellationToken cancel = default,
        string? pasted = null)
    {
        var text = new StringBuilder(prompt);
        var paths = new List<(string, string)>();
        var images = new List<ChatImage>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int chars = 0;
        foreach (Mention mention in Parse(prompt)) {
            string full;
            try {
                full = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(System.IO.Path.Combine(workspace.Root, mention.Path)));
            }
            catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) {
                continue;
            }
            bool file = File.Exists(full);
            if (!file && !Directory.Exists(full) || !seen.Add(full))
                continue;
            if (paths.Count >= MaxPaths) {
                paths.Add((mention.Path, $"not attached: more than {MaxPaths} paths"));
                continue;
            }
            var arguments = file ? new JsonObject { ["path"] = full }
                : new JsonObject { ["pattern"] = "*", ["path"] = full };
            // A picture the user pasted: theirs, so no need to ask.
            ToolResult result = file && Images.MediaType(full) != null && IsPasted(full, pasted ?? PastedFolder)
                ? new ToolResult("", Images.Summary(new FileInfo(full).Length), true)
                : await tools.RunAsync(new ToolCall("mention", file ? "read_file" : "glob", arguments.ToJsonString()), cancel);
            if (!result.Ok) {
                paths.Add((mention.Path, "not attached: " + result.Summary));
                continue;
            }
            if (chars + result.Text.Length > MaxChars) {
                paths.Add((mention.Path, "not attached: too much text already"));
                continue;
            }
            string shown = workspace.Relative(full) + (file ? "" : "/");
            // A picture goes as itself; read_file only checked it may be read.
            if (file && Images.MediaType(full) is { } type) {
                if (new FileInfo(full).Length > Images.MaxBytes) {
                    paths.Add((shown, $"not attached: bigger than {Images.MaxBytes / (1024 * 1024)} MB"));
                    continue;
                }
                images.Add(new ChatImage(full, type));
                text.Append($"\n\n<image path=\"{shown}\" summary=\"{result.Summary}\">\n(attached as a picture)\n</image>");
                paths.Add((shown, result.Summary));
                continue;
            }
            chars += result.Text.Length;
            string kind = file ? "file" : "folder";
            text.Append($"\n\n<{kind} path=\"{shown}\" summary=\"{result.Summary}\">\n").Append(result.Text.TrimEnd('\n')).Append($"\n</{kind}>");
            paths.Add((shown, result.Summary));
        }
        return new Attached(text.ToString(), paths, images);
    }

    // The attached paths and their summaries, read back from a message sent with them.
    public static IReadOnlyList<(string Path, string Summary)> Summaries(string forModel) =>
        AttachmentHeader().Matches(forModel).Select(m => (m.Groups[2].Value, m.Groups[3].Value)).ToList();

    [GeneratedRegex("^<(file|folder|image) path=\"([^\"]*)\" summary=\"([^\"]*)\">$", RegexOptions.Multiline)]
    private static partial Regex AttachmentHeader();
}
