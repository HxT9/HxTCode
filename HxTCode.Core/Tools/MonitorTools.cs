using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HxTCode.Connections;

namespace HxTCode.Tools;

// What to watch: a job that runs, or a command to start first (it is asked about), and the filter.
public sealed record MonitorPlan(Job? Job, CommandPlan? Command, string? Filter);

// Watches a background job's output and sends the matching lines to the model as they come.
public sealed class MonitorTool(Func<string> folder, Jobs jobs, Monitors monitors) : ITool
{
    public ToolSpec Spec { get; } = new("monitor",
        "Watch the output of a background job (job_id), or of a command it starts in the background (command). " +
        "Every output line that matches filter (a regex; all lines without one) comes to you as a message while you " +
        "work or wait, so you can react, e.g. to errors of a dev server or a test watcher. Lines that come together " +
        "come in one message. It ends when its job ends, or with stop_monitor.",
        ToolBox.Schema([],
            ("job_id", "integer", "The job to watch (from run_command background)."),
            ("command", "string", "A command to start in the background and watch, instead of job_id."),
            ("filter", "string", "A regex: only lines that match it come to you. Default: every line.")));

    public string Title(JsonObject arguments)
    {
        string what = ToolBox.Text(arguments, "command") is { Length: > 0 } command ? command
            : $"job {ToolBox.Number(arguments, "job_id")?.ToString() ?? "?"}";
        return "Monitor " + what + (ToolBox.Text(arguments, "filter") is { Length: > 0 } filter ? $" /{filter}/" : "");
    }

    public ToolResult Run(JsonObject arguments, CancellationToken cancel) =>
        throw new ToolException("monitor goes through the toolbox.");

    public MonitorPlan Plan(JsonObject arguments)
    {
        string? filter = ToolBox.Text(arguments, "filter");
        if (!string.IsNullOrEmpty(filter)) {
            try {
                _ = new Regex(filter);
            }
            catch (ArgumentException e) {
                throw new ToolException($"filter is not a valid regex: {e.Message}");
            }
        }
        string? command = ToolBox.Text(arguments, "command")?.Trim();
        int? id = ToolBox.Number(arguments, "job_id");
        if (!string.IsNullOrEmpty(command) && id != null)
            throw new ToolException("Give job_id or command, not both.");
        if (!string.IsNullOrEmpty(command))
            return new MonitorPlan(null, new CommandPlan(command, folder(), CommandTool.DefaultTimeout, Background: true), filter);
        if (id == null)
            throw new ToolException("Give job_id (a job from run_command background) or command.");
        Job job = jobs.Get(id.Value) ?? throw new ToolException($"There is no job {id}.");
        if (!job.Running)
            throw new ToolException($"Job {job.Id} already {job.State}. Read its output with command_output.");
        return new MonitorPlan(job, null, filter);
    }

    public ToolResult Start(MonitorPlan plan)
    {
        // A new job is watched from its first line.
        OutputMonitor? monitor = null;
        Job job = plan.Job ?? jobs.Start(plan.Command!.Command, plan.Command.Folder, started => {
            started.ForModel = true;
            monitor = monitors.Watch(started, plan.Filter);
        }, plan.Command.Box);
        monitor ??= monitors.Watch(job, plan.Filter);
        string started = plan.Job == null ? $"Started job {job.Id} in the background. " : "";
        return new ToolResult(started + $"Monitor {monitor.Id} watches job {job.Id}" +
            (monitor.Filter != null ? $" for lines matching /{monitor.Filter}/" : "") +
            ". They come to you as messages; you don't need to wait or poll. It ends with the job, or with stop_monitor." +
            (plan.Job == null ? CommandTool.RunsIn(plan.Command!.Box) : ""),
            $"monitor {monitor.Id} on job {job.Id}", true);
    }
}

// Stops a monitor; its job runs on.
public sealed class StopMonitorTool(Monitors monitors) : ITool
{
    public ToolSpec Spec { get; } = new("stop_monitor",
        "Stop a monitor: no more messages from it. Its job keeps running (stop_command stops that).",
        ToolBox.Schema(["id"], ("id", "integer", "The monitor id.")));

    public string Title(JsonObject arguments) => $"Stop monitor {ToolBox.Number(arguments, "id")?.ToString() ?? "?"}";

    public ToolResult Run(JsonObject arguments, CancellationToken cancel)
    {
        int id = ToolBox.Number(arguments, "id") ?? throw new ToolException("\"id\" is required.");
        OutputMonitor monitor = monitors.Get(id) ?? throw new ToolException($"There is no monitor {id}.");
        if (!monitor.Active)
            return new ToolResult($"Monitor {id} already ended.", "already ended", true);
        monitor.Stop();
        return new ToolResult($"Stopped monitor {id}.", "stopped", true);
    }
}
