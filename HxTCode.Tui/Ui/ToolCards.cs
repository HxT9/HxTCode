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

    // Tools whose card opens on their diff once they're done.
    public static bool ShowsDiff(string tool) => tool is "edit_file" or "write_file";

    // Diff lines a card shows at most: a new file shows only its start.
    public static int DiffRows(string tool) => tool == "write_file" ? 10 : 20;

    // A change's result ("Changed path:" then the diff) as lines and their kind ('+', '-', ' ', '@',
    // '…'), at most `rows` of them and then how many more there are.
    public static IReadOnlyList<(string Line, char Kind)> Diff(string result, int rows)
    {
        string[] lines = result.TrimEnd('\n').Split('\n').Skip(1).Select(l => l.TrimEnd('\r')).ToArray();
        var shown = lines.Take(rows).Select(line => (line, Kind(line))).ToList();
        if (lines.Length > rows)
            shown.Add(($"… +{ReadFileTool.Plural(lines.Length - rows, "line")}", '…'));
        return shown;
    }

    private static char Kind(string line) =>
        line.StartsWith("@@") ? '@' : line.StartsWith('…') ? '…' : line.Length > 0 && line[0] is '+' or '-' ? line[0] : ' ';

    // A command's title while it runs: "… Run x · 4s · timeout 2m · 3 lines"; `took` null: not started yet.
    public static string Running(string title, TimeSpan? took, TimeSpan timeout, int lines) =>
        $"… {title} · {(took is { } time ? $"{(int)time.TotalSeconds}s" : "waiting")} · timeout {Span(timeout)}" +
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
