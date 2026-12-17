using System.Text.Json;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Ui;

// How tool cards read in the chat: reads and searches in a row share one card, a change shows its
// diff, a command the model waits for how long it has run.
internal static class ToolCards
{
    // Tools that only look: in a row, they share one card.
    public static bool Groups(string tool) => tool is "read_file" or "glob" or "grep";

    // "Searched for 1 pattern, read 2 files".
    public static string GroupTitle(IReadOnlyList<string> tools)
    {
        int searched = tools.Count(t => t is "glob" or "grep"), read = tools.Count(t => t == "read_file");
        string[] parts = [
            .. searched > 0 ? new[] { "searched for " + ReadFileTool.Plural(searched, "pattern") } : [],
            .. read > 0 ? new[] { "read " + ReadFileTool.Plural(read, "file") } : [],
        ];
        string title = string.Join(", ", parts);
        return title.Length == 0 ? title : char.ToUpperInvariant(title[0]) + title[1..];
    }

    // What a group's calls looked at, after its title: " (App.cs, src/Ui.cs)", each call's title
    // without its verb. Empty for none.
    public static string Targets(IEnumerable<string> titles)
    {
        var targets = titles.Select(t => t.IndexOf(' ') is var space and >= 0 ? t[(space + 1)..] : t).ToList();
        return targets.Count == 0 ? "" : $" ({string.Join(", ", targets)})";
    }

    // Tools whose card opens on their diff once they're done.
    public static bool ShowsDiff(string tool) => tool is "edit_file" or "write_file";

    // Rows a change's box takes before it scrolls: a new file less, it's mostly all new.
    public static int DiffRows(string tool) => tool == "write_file" ? 10 : 20;

    // A change's result ("Changed path:" then the diff) as lines and their kind ('+', '-', ' ', '@',
    // '…'), at most `rows` of them and then how many more there are. Each line starts with its number
    // (a removed one its old number); a part's "@@ line N" header becomes a "⋯" between the parts.
    public static IReadOnlyList<(string Line, char Kind)> Diff(string result, int rows)
    {
        string[] lines = result.TrimEnd('\n').Split('\n').Skip(1).Select(l => l.TrimEnd('\r')).ToArray();
        var numbered = new List<(int? Number, string Line, char Kind)>();
        // The new text's line; how many more lines the new text has than the old one so far.
        int line = 1, grown = 0;
        foreach (string text in lines.Take(rows)) {
            char kind = Kind(text);
            int? number = null;
            switch (kind) {
            case '@':
                if (int.TryParse(text.AsSpan(text.LastIndexOf(' ') + 1), out int start))
                    line = start;
                break;
            case '-':
                number = line - grown;
                --grown;
                break;
            case '+':
                number = line++;
                ++grown;
                break;
            case ' ':
                number = line++;
                break;
            }
            numbered.Add((number, text, kind));
        }
        int width = numbered.Max(n => n.Number)?.ToString().Length ?? 1;
        var shown = numbered.Select(n => (n.Kind switch {
            '@' => new string(' ', width) + " ⋯",
            '…' => n.Line,
            _ => $"{n.Number?.ToString().PadLeft(width)} {n.Line}",
        }, n.Kind)).ToList();
        if (lines.Length > rows)
            shown.Add(($"… +{ReadFileTool.Plural(lines.Length - rows, "line")}", '…'));
        return shown;
    }

    private static char Kind(string line) =>
        line.StartsWith("@@") ? '@' : line.StartsWith('…') ? '…' : line.Length > 0 && line[0] is '+' or '-' ? line[0] : ' ';

    // A command's title while it runs: "… Run x · 4s · timeout 2m · 3 lines"; `took` null: not started yet.
    public static string Running(string title, TimeSpan? took, TimeSpan timeout, int lines) =>
        $"{title} · {(took is { } time ? $"{(int)time.TotalSeconds}s" : "waiting")} · timeout {Span(timeout)}" +
        (lines > 0 ? " · " + ReadFileTool.Plural(lines, "line") : "");

    private static string Span(TimeSpan span) => span.TotalSeconds < 60 ? $"{(int)span.TotalSeconds}s"
        : span.Seconds == 0 ? $"{(int)span.TotalMinutes}m" : $"{(int)span.TotalMinutes}m {span.Seconds}s";

    // What a call asks, for its card while it runs: "name: value" a line each (newlines as ⏎, long values
    // cut to `width`), at most `rows` lines and then how many more. Arguments that aren't an object show as they are.
    public static IReadOnlyList<string> Request(string arguments, int rows = 8, int width = 160)
    {
        static string Cut(string text, int width) =>
            (text = text.ReplaceLineEndings(" ⏎ ")).Length > width ? text[..(width - 1)] + "…" : text;
        JsonNode? parsed = null;
        try {
            parsed = arguments.Trim().Length > 0 ? JsonNode.Parse(arguments) : null;
        }
        catch (JsonException) {
            return [Cut(arguments.Trim(), width)];
        }
        if (parsed is not JsonObject fields)
            return parsed == null ? [] : [Cut(parsed.ToJsonString(), width)];
        var lines = fields.Take(rows).Select(field => Cut(field.Key + ": " + (field.Value is JsonValue value &&
            value.TryGetValue(out string? text) ? text : field.Value?.ToJsonString() ?? "null"), width)).ToList();
        if (fields.Count > rows)
            lines.Add($"… +{fields.Count - rows} more");
        return lines;
    }

    // A JSON text as it streams in, with its escapes undone (\n a new line, \" a quote...), so what the
    // model writes for a tool reads like it will be. An escape split between two pieces waits for the next.
    public sealed class Unescaper
    {
        private bool escaped;

        public string Feed(string piece)
        {
            var text = new System.Text.StringBuilder(piece.Length);
            foreach (char c in piece) {
                if (escaped) {
                    escaped = false;
                    text.Append(c switch { 'n' => "\n", 't' => "\t", 'r' => "", '"' => "\"", '\\' => "\\", '/' => "/", _ => "\\" + c });
                }
                else if (c == '\\')
                    escaped = true;
                else
                    text.Append(c);
            }
            return text.ToString();
        }
    }

    // The timeout run_command gives the command, as it works it out.
    public static TimeSpan Timeout(ToolCall call)
    {
        int seconds = (int)CommandTool.DefaultTimeout.TotalSeconds;
        try {
            if (JsonNode.Parse(call.Arguments) is JsonObject arguments && ToolBox.Number(arguments, "timeout") is { } given)
                seconds = given;
        }
        catch (JsonException) { }
        return TimeSpan.FromSeconds(Math.Clamp(seconds, 1, (int)CommandTool.MaxTimeout.TotalSeconds));
    }
}
