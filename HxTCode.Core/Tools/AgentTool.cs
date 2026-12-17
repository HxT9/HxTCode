using System.Diagnostics;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tools;

// Hands a task to a subagent: a conversation of its own with the same model, its own system prompt
// and some of the tools, that goes until it answers. It runs in the background: the tool says it
// started, and its answer comes later as news (Ended), like a background command's. What it read
// on the way stays out of the main conversation. Subagents can't start subagents.
public sealed class AgentTool(ToolBox tools, string root) : IAsyncTool
{
    public const string Explore = "explore";
    public const string General = "general";

    // What each kind of subagent may use.
    public static readonly string[] LookingTools = ["read_file", "glob", "grep", "web_fetch", "web_search"];
    public static readonly string[] CodingTools = [.. LookingTools, "edit_file", "write_file", "delete_file", "run_command"];

    public ToolSpec Spec { get; } = new("agent",
        "Start a subagent in the background: it works on a task with its own tools, and its final answer comes " +
        "to you later as a message \"[agent N done] ...\". Use it for broad searches across many files, or for " +
        "independent pieces of work; several run at the same time. Meanwhile go on with other work, or end your " +
        "answer to wait for it. It knows only the prompt you give it, so say everything it needs and what to report back.",
        ToolBox.Schema(["description", "prompt"],
            ("description", "string", "A short label for the task, 3 to 6 words."),
            ("prompt", "string", "The whole task for the subagent, with every detail it needs."),
            ("type", "string", $"\"{Explore}\": only reads and searches files (for finding and understanding code). " +
                $"\"{General}\" (default): can also change files, with the user's OK.")));

    public string Title(JsonObject arguments) =>
        $"{Capital(Kind(arguments))} agent: {ToolBox.Text(arguments, "description") ?? "?"}";

    public ToolResult Run(JsonObject arguments, CancellationToken cancel) =>
        throw new ToolException("The agent tool runs only through RunAsync.");

    public Task<ToolResult> RunAsync(JsonObject arguments, ToolRun run, CancellationToken cancel)
    {
        string task = ToolBox.Required(arguments, "prompt");
        string kind = Kind(arguments);
        if (kind is not (Explore or General))
            throw new ToolException($"\"type\" must be \"{Explore}\" or \"{General}\".");
        string label = ToolBox.Text(arguments, "description") is { Length: > 0 } description ? description : Short(task);

        ToolBox box = tools.Subset(kind == Explore ? LookingTools : CodingTools, label, run.Changed);
        var child = new ChatSession(box, SystemPrompt(kind, root));
        // Its own stop: the main answer stopping doesn't stop it; the user stops just this one.
        var own = new CancellationTokenSource();
        AgentRun shown = Runs.Start(Title(arguments), task, own);
        var talk = new Conversation(child, run.Connection, shown);
        talk.Take(task);
        shown.Talk = text => {
            if (!talk.Take(text))
                return;
            var again = new CancellationTokenSource();
            shown.Resume(again);
            _ = Task.Run(() => WorkAsync(talk, text, again), CancellationToken.None);
        };
        _ = Task.Run(() => WorkAsync(talk, task, own), CancellationToken.None);
        return Task.FromResult(new ToolResult($"Started agent {shown.Id} ({shown.Title}) in the background. Its answer comes to you as a " +
            $"message \"[agent {shown.Id} done] ...\" when it's done; meanwhile go on with other work, or end your answer " +
            "to wait for it. Don't start it again.", "started in the background", true));
    }

    // One subagent's conversation. It works on one prompt at a time: what the user writes meanwhile
    // waits for its next step; once it's idle, a message starts it again.
    private sealed class Conversation(ChatSession child, IConnection connection, AgentRun shown)
    {
        public ChatSession Child { get; } = child;
        public IConnection Connection { get; } = connection;
        public AgentRun Shown { get; } = shown;
        // The user wrote to it: its next news says so.
        public bool Talked { get; private set; }
        private readonly Lock gate = new();
        private bool working;
        private bool first = true;

        // True: it starts working on `prompt`; false: it works already, `prompt` joins its next step.
        public bool Take(string prompt)
        {
            lock (gate) {
                if (!first)
                    Talked = true;
                first = false;
                if (working) {
                    Child.Queue(prompt);
                    return false;
                }
                working = true;
                return true;
            }
        }

        // What the user wrote that it never got; null: it's idle, and `end` ran (no message slips
        // in between). Stopped, what was waiting goes.
        public string? Next(bool stopped, Action end)
        {
            lock (gate) {
                IReadOnlyList<string> waiting = Child.TakeQueued();
                if (!stopped && waiting.Count > 0)
                    return string.Join("\n\n", waiting);
                working = false;
                end();
                Talked = false;
                return null;
            }
        }
    }

    private async Task WorkAsync(Conversation talk, string prompt, CancellationTokenSource own)
    {
        AgentRun shown = talk.Shown;
        AgentRun.Current.Value = shown;
        var progress = new AgentProgress(shown.Report, doing: prompt == shown.Task ? "Working" : "Answering you");
        talk.Child.UsageChanged += usage => progress.Tokens(usage.Context);
        progress.Report();
        void End(AgentState state, string news)
        {
            // Its time up to the end.
            if (state != AgentState.Failed)
                progress.Report();
            // The news first: once it ended, it was told.
            if (!shown.Quiet)
                Ended?.Invoke(shown, news);
            shown.End(state);
        }
        string Head(string how) => $"[agent {shown.Id} {how}] {shown.Title}" + (talk.Talked ? " (after the user wrote to it)" : "");
        try {
            for (string? next = prompt; next != null;) {
                // Its first task shows as such; what the user writes shows as theirs.
                if (talk.Talked || next != shown.Task)
                    shown.Add(ChatChunk.Steered(next));
                await foreach (ChatChunk chunk in talk.Child.SendAsync(talk.Connection, next, own.Token)) {
                    shown.Add(chunk);
                    if (chunk.Kind == ChunkKind.ToolCall)
                        progress.Tool(chunk.Text);
                }
                next = talk.Next(false, () => End(AgentState.Done, $"{Head("done")}\n{Result(talk.Child.Messages, progress.Stats()).Text}"));
            }
        }
        catch (OperationCanceledException) when (own.IsCancellationRequested) {
            talk.Next(true, () => End(AgentState.Stopped,
                $"{Head("stopped")}\nThe user stopped it before it was done. Don't start it again unless they ask."));
        }
        catch (Exception e) {
            string error = e is ConnectionException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            shown.Report("failed: " + error);
            talk.Next(true, () => End(AgentState.Failed, $"{Head("failed")}\n{error}"));
        }
    }

    // A subagent for a workflow: listed with the others, but its answer goes back to the workflow (no
    // news), and nobody writes to it. Stopped (by `cancel` or on the screen), it throws.
    public async Task<string> AskAsync(string kind, string label, string task, ToolRun run, CancellationToken cancel)
    {
        if (kind is not (Explore or General))
            throw new ToolException($"type must be \"{Explore}\" or \"{General}\".");
        ToolBox box = tools.Subset(kind == Explore ? LookingTools : CodingTools, label, run.Changed);
        var child = new ChatSession(box, SystemPrompt(kind, root));
        using var own = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        AgentRun shown = Runs.Start($"{Capital(kind)} agent: {label}", task, own);
        AgentRun.Current.Value = shown;
        var progress = new AgentProgress(shown.Report);
        child.UsageChanged += usage => progress.Tokens(usage.Context);
        progress.Report();
        try {
            await foreach (ChatChunk chunk in child.SendAsync(run.Connection, task, own.Token)) {
                shown.Add(chunk);
                if (chunk.Kind == ChunkKind.ToolCall)
                    progress.Tool(chunk.Text);
            }
        }
        catch (OperationCanceledException) when (own.IsCancellationRequested) {
            shown.End(AgentState.Stopped);
            throw new OperationCanceledException($"agent \"{label}\" was stopped");
        }
        catch (Exception e) {
            shown.Report("failed: " + e.Message);
            shown.End(AgentState.Failed);
            throw;
        }
        progress.Report();
        shown.End(AgentState.Done);
        return Answer(child.Messages);
    }

    // The subagents, for the screen (to show their chat and stop one).
    public AgentRuns Runs { get; } = new();

    // A subagent ended (any thread): the news for the main conversation, "[agent 2 done] ...".
    public event Action<AgentRun, string>? Ended;

    // Something else listed in Runs (a workflow) ended: its news goes like a subagent's.
    internal void Finish(AgentRun run, AgentState state, string news)
    {
        if (!run.Quiet)
            Ended?.Invoke(run, news);
        run.End(state);
    }

    // The subagent's last answer, with a line of stats under it.
    public static ToolResult Result(IReadOnlyList<ChatMessage> messages, string stats) =>
        new($"{Answer(messages)}\n\n({stats})", stats, true);

    private static string Answer(IReadOnlyList<ChatMessage> messages) =>
        messages.LastOrDefault(m => m.Role == ChatRole.Assistant)?.Content.Trim() is { Length: > 0 } answer
            ? answer
            : "(the subagent gave no answer)";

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
public sealed class AgentProgress(Action<string> report, TimeProvider? time = null, string doing = "Working")
{
    private readonly TimeProvider time = time ?? TimeProvider.System;
    private readonly long start = (time ?? TimeProvider.System).GetTimestamp();
    private readonly Lock gate = new();
    private string doing = doing;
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
