using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tools;

// Runs a workflow in the background: a JavaScript script that hands work to subagents (several at
// once, one after another, results passed on) and returns what they found. It's listed with the
// subagents, and so are its agents; its result comes later as news, like a subagent's answer.
public sealed class WorkflowTool(AgentTool agents, string root) : IAsyncTool
{
    // A workflow's agents working at the same time; the others wait.
    public const int MaxAtOnce = 4;
    // Its result in the news, at most.
    public const int MaxResult = 20_000;

    public static string Folder(string root) => Path.Combine(root, ".hxtcode", "workflows");

    public ToolSpec Spec { get; } = new("workflow",
        "Run a workflow in the background: a JavaScript script that starts subagents and combines their answers. " +
        "Its result comes to you later as a message \"[agent N done] Workflow: ...\". Use it for work in many " +
        "independent pieces (review each file, check each idea) or in stages. The script runs in an async function: " +
        "use await and return the result (a string, or anything JSON). It has:\n" +
        "- agent(prompt, {label, type, phase}): a subagent; a promise of its final answer (text). type \"explore\" only " +
        "looks, \"general\" (default) can also change files. It knows only the prompt.\n" +
        "- parallel([() => agent(...), ...]): runs them at the same time; a promise of all their answers.\n" +
        "- pipeline(items, stage1, stage2...): each item goes through the stages, items at the same time.\n" +
        "- phase(title): what it's doing now, for the screen. log(text): a line for the user.\n" +
        "- args: what you passed as args (parsed if it's JSON).\n" +
        $"At most {MaxAtOnce} agents work at once. A failed agent rejects its promise (catch it to go on). " +
        "It may start with export const meta = { name: 'review', description: '...' }. " +
        $"To keep one for later, write it to {Path.Combine(".hxtcode", "workflows", "<name>.js")}; then run it by name.",
        ToolBox.Schema([],
            ("script", "string", "The workflow's JavaScript. Leave it out to run a saved one by name."),
            ("name", "string", "A saved workflow to run (.hxtcode/workflows/<name>.js), or the name of this script."),
            ("args", "string", "Input for the script, as args.")));

    public string Title(JsonObject arguments) => $"Workflow: {Label(arguments)}";

    public ToolResult Run(JsonObject arguments, CancellationToken cancel) =>
        throw new ToolException("The workflow tool runs only through RunAsync.");

    public Task<ToolResult> RunAsync(JsonObject arguments, ToolRun run, CancellationToken cancel)
    {
        string source = Source(arguments);
        string title = $"Workflow: {Label(arguments)}";
        var own = new CancellationTokenSource();
        AgentRun shown = agents.Runs.Start(title, source, own);
        _ = Task.Run(() => WorkAsync(shown, source, ToolBox.Text(arguments, "args"), run, own), CancellationToken.None);
        return Task.FromResult(new ToolResult($"Started workflow {shown.Id} ({title}) in the background. Its result comes to you as a " +
            $"message \"[agent {shown.Id} done] ...\" when it's done; meanwhile go on with other work, or end your answer " +
            "to wait for it. Don't start it again.", "started in the background", true));
    }

    private async Task WorkAsync(AgentRun shown, string source, string? args, ToolRun run, CancellationTokenSource own)
    {
        long start = Environment.TickCount64;
        using var slots = new SemaphoreSlim(MaxAtOnce);
        int started = 0, done = 0;
        string doing = "Starting";
        void Report() => shown.Report($"{doing} · {done}/{ReadFileTool.Plural(started, "agent")} · {(Environment.TickCount64 - start) / 1000}s");
        async Task<string> Agent(WorkflowScript.Ask ask, CancellationToken cancel)
        {
            Interlocked.Increment(ref started);
            Report();
            await slots.WaitAsync(cancel);
            try {
                return await agents.AskAsync(ask.Kind, ask.Label, ask.Prompt, run, cancel);
            }
            finally {
                slots.Release();
                Interlocked.Increment(ref done);
                Report();
            }
        }
        string Stats() => $"{ReadFileTool.Plural(started, "agent")} · {(Environment.TickCount64 - start) / 1000}s";
        Report();
        try {
            string result = await WorkflowScript.RunAsync(source, args, Agent,
                title => { doing = title; Report(); }, text => shown.Add(ChatChunk.Answer(text + "\n\n")), own.Token);
            if (result.Length > MaxResult)
                result = result[..MaxResult] + $"\n… (cut: {result.Length} characters in all)";
            shown.Add(ChatChunk.Answer(result));
            agents.Finish(shown, AgentState.Done, $"[agent {shown.Id} done] {shown.Title}\n{result}\n\n({Stats()})");
        }
        catch (OperationCanceledException) when (own.IsCancellationRequested) {
            agents.Finish(shown, AgentState.Stopped,
                $"[agent {shown.Id} stopped] {shown.Title}\nThe user stopped it before it was done. Don't start it again unless they ask.");
        }
        catch (Exception e) {
            string error = e is WorkflowScript.ScriptException ? e.Message : $"{e.GetType().Name}: {e.Message}";
            shown.Report("failed: " + error);
            agents.Finish(shown, AgentState.Failed, $"[agent {shown.Id} failed] {shown.Title}\n{error}");
        }
    }

    // The script given, or the saved one by its name.
    private string Source(JsonObject arguments)
    {
        if (ToolBox.Text(arguments, "script") is { Length: > 0 } script)
            return script;
        string name = ToolBox.Text(arguments, "name")?.Trim() ?? "";
        if (name.Length == 0)
            throw new ToolException("Give the script, or the name of a saved workflow.");
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains(".."))
            throw new ToolException($"\"{name}\" isn't a workflow name.");
        string file = Path.Combine(Folder(root), name.EndsWith(".js") ? name : name + ".js");
        if (!File.Exists(file)) {
            string[] saved = Directory.Exists(Folder(root)) ? [.. Directory.GetFiles(Folder(root), "*.js").Select(Path.GetFileNameWithoutExtension).Order()!] : [];
            throw new ToolException($"No workflow \"{name}\". " + (saved.Length > 0 ? "Saved: " + string.Join(", ", saved) : "None is saved."));
        }
        return File.ReadAllText(file);
    }

    private static string Label(JsonObject arguments) =>
        ToolBox.Text(arguments, "name") is { Length: > 0 } name ? name
        : WorkflowScript.Name(ToolBox.Text(arguments, "script") ?? "") ?? "script";
}
