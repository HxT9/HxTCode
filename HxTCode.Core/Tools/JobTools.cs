using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tools;

// What a background command said so far, and whether it still runs.
public sealed class CommandOutputTool(Jobs jobs) : IReadOnlyTool
{
    public ToolSpec Spec { get; } = new("command_output",
        "Read the output of a command started with run_command background: whether it still runs (or its exit " +
        "code), then its output. Long output keeps its start and end.",
        ToolBox.Schema(["id"],
            ("id", "integer", "The job id run_command gave."),
            ("new_only", "boolean", "Only what came since you last read it. Default false: all of it.")));

    public string Title(JsonObject arguments) => $"Output of job {ToolBox.Number(arguments, "id")?.ToString() ?? "?"}";

    public ToolResult Run(JsonObject arguments, CancellationToken cancel)
    {
        Job job = Find(jobs, arguments);
        bool newOnly = ToolBox.Flag(arguments, "new_only");
        var (text, lost) = job.Read(newOnly);
        var kept = new Shell.HeadTail(Shell.MaxOutput);
        kept.Append(text);
        string output = kept.ToString().TrimEnd('\n');
        string head = $"Job {job.Id} ({job.Command}) is {job.State}.";
        if (lost > 0)
            head += $" The first {lost} characters{(newOnly ? " since you last read it" : "")} are no longer kept" +
                (job.LogPath != null ? $" (the whole output is in {job.LogPath})." : ".");
        string body = output.Length > 0 ? $"\n```\n{output}\n```" : newOnly ? "\n(no new output)" : "\n(no output yet)";
        int lines = output.Length == 0 ? 0 : output.Split('\n').Length;
        return new ToolResult(head + body, $"{(job.Running ? "running" : job.State)} · {ReadFileTool.Plural(lines, "line")}", true);
    }

    internal static Job Find(Jobs jobs, JsonObject arguments)
    {
        int id = ToolBox.Number(arguments, "id") ?? throw new ToolException("\"id\" is required.");
        return jobs.Get(id) ?? throw new ToolException($"There is no job {id}." +
            (jobs.All.Count > 0 ? $" Jobs: {string.Join(", ", jobs.All.Select(j => j.Id))}." : " No command was started in the background."));
    }
}

// Stops a background command, and everything it started.
public sealed class StopCommandTool(Jobs jobs) : ITool
{
    public ToolSpec Spec { get; } = new("stop_command",
        "Stop a command started with run_command background, and everything it started.",
        ToolBox.Schema(["id"], ("id", "integer", "The job id run_command gave.")));

    public string Title(JsonObject arguments) => $"Stop job {ToolBox.Number(arguments, "id")?.ToString() ?? "?"}";

    public ToolResult Run(JsonObject arguments, CancellationToken cancel)
    {
        Job job = CommandOutputTool.Find(jobs, arguments);
        if (!job.Running)
            return new ToolResult($"Job {job.Id} already {job.State}.", job.State, true);
        job.StoppedByModel = true;
        job.Stop();
        job.Done.Wait(TimeSpan.FromSeconds(5), cancel);
        return job.Running ? new ToolResult($"Asked job {job.Id} to stop; it is still running.", "still running", false)
            : new ToolResult($"Stopped job {job.Id}.", "stopped", true);
    }
}
