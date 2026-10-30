using System.Diagnostics;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tools;

// Hands a task to a subagent: a conversation of its own with the same model, its own system prompt
// and some of the tools, that goes until it answers. Only that answer comes back; what it read on
// the way stays out of the main conversation. Subagents can't start subagents.
public sealed class AgentTool(ToolBox tools, string root) : IAsyncTool
{
    public const string Explore = "explore";
    public const string General = "general";

    // What each kind of subagent may use.
    public static readonly string[] LookingTools = ["read_file", "glob", "grep", "web_fetch", "web_search"];
    public static readonly string[] CodingTools = [.. LookingTools, "edit_file", "write_file", "delete_file", "run_command"];

    public ToolSpec Spec { get; } = new("agent",
        "Start a subagent: it works on a task with its own tools and gives back only its final answer. " +
        "Use it for broad searches across many files, or for independent pieces of work; several agent " +
        "calls in one answer run at the same time. It knows only the prompt you give it, so say everything it needs " +
        "and what to report back.",
        ToolBox.Schema(["description", "prompt"],
            ("description", "string", "A short label for the task, 3 to 6 words."),
            ("prompt", "string", "The whole task for the subagent, with every detail it needs."),
            ("type", "string", $"\"{Explore}\": only reads and searches files (for finding and understanding code). " +
                $"\"{General}\" (default): can also change files, with the user's OK.")));

    public string Title(JsonObject arguments) =>
        $"{Capital(Kind(arguments))} agent: {ToolBox.Text(arguments, "description") ?? "?"}";

    public ToolResult Run(JsonObject arguments, CancellationToken cancel) =>
        throw new ToolException("The agent tool runs only through RunAsync.");

    public async Task<ToolResult> RunAsync(JsonObject arguments, ToolRun run, CancellationToken cancel)
    {
        string task = ToolBox.Required(arguments, "prompt");
        string kind = Kind(arguments);
        if (kind is not (Explore or General))
            throw new ToolException($"\"type\" must be \"{Explore}\" or \"{General}\".");
        string label = ToolBox.Text(arguments, "description") is { Length: > 0 } description ? description : Short(task);

        ToolBox box = tools.Subset(kind == Explore ? LookingTools : CodingTools, label, run.Changed);
        var child = new ChatSession(box, SystemPrompt(kind, root));
        var progress = new AgentProgress(run.Progress);
        child.UsageChanged += usage => progress.Tokens(usage.Context);
        progress.Report();
        try {
            await foreach (ChatChunk chunk in child.SendAsync(run.Connection, task, cancel))
                if (chunk.Kind == ChunkKind.ToolCall)
                    progress.Tool(chunk.Text);
        }
        catch (ConnectionException e) {
            return new ToolResult($"Error: the subagent failed: {e.Message}", "failed: " + e.Message, false);
        }
        return Result(child.Messages, progress.Stats());
    }

    // The subagent's last answer, with a line of stats under it.
    public static ToolResult Result(IReadOnlyList<ChatMessage> messages, string stats)
    {
        string answer = messages.LastOrDefault(m => m.Role == ChatRole.Assistant)?.Content.Trim() ?? "";
        if (answer.Length == 0)
            answer = "(the subagent gave no answer)";
        return new ToolResult($"{answer}\n\n({stats})", stats, true);
    }

    private static string Kind(JsonObject arguments) =>
        ToolBox.Text(arguments, "type")?.Trim().ToLowerInvariant() is { Length: > 0 } kind ? kind : General;

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string Short(string text)
    {
        string line = text.ReplaceLineEndings(" ").Trim();
        return line.Length <= 40 ? line : line[..39] + "…";
    }

    public static string SystemPrompt(string kind, string root) =>
        "You are a subagent of HxTCode, a coding assistant. You were given one task; do it, then answer with what " +
        "was asked for, complete and to the point: your answer is all that goes back, and the one who asked sees " +
        "nothing else of your work. Nobody can answer questions from you, so don't ask any. " +
        "The project is in " + root + ". Paths are relative to that folder; to look outside it use an absolute path " +
        "(the user is asked for you). " +
        (kind == Explore
            ? "You can only look: read_file, glob and grep (and web_fetch and web_search when you have them). " +
              "You cannot change files or run commands. Say which files and lines you found things in."
            : "You can look with read_file, glob and grep (and web_fetch and web_search when you have them), change files " +
              "with edit_file, write_file and delete_file, and run commands with run_command (not in the background); " +
              "the user approves each change and command, so just make them. Read a file before you edit it. Say what you changed.");
}

// How a subagent is getting on, as one line: "Read App.cs · 3 tools · 1.2k tokens · 12s".
// Says it only when the line changes. Its events come from the subagent's thread.
public sealed class AgentProgress(Action<string> report, TimeProvider? time = null)
{
    private readonly TimeProvider time = time ?? TimeProvider.System;
    private readonly long start = (time ?? TimeProvider.System).GetTimestamp();
    private readonly Lock gate = new();
    private string doing = "Working";
    private int tools;
    private int tokens;
    private string said = "";

    public void Tool(string title)
    {
        lock (gate) {
            doing = title;
            ++tools;
        }
        Report();
    }

    public void Tokens(int count)
    {
        lock (gate)
            tokens = count;
        Report();
    }

    public void Report()
    {
        string line;
        lock (gate) {
            line = $"{doing} · {Stats()}";
            if (line == said)
                return;
            said = line;
        }
        report(line);
    }

    // "3 tools · 1.2k tokens · 12s"
    public string Stats()
    {
        lock (gate) {
            int seconds = (int)time.GetElapsedTime(start).TotalSeconds;
            return $"{ReadFileTool.Plural(tools, "tool use")} · {UsageText.Count(tokens)} tokens · {seconds}s";
        }
    }
}
