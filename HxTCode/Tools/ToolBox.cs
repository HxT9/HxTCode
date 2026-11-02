using System.Text.Json;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tools;

public interface ITool
{
    ToolSpec Spec { get; }

    // A few words for the screen: "Read src/App.cs".
    string Title(JsonObject arguments);

    ToolResult Run(JsonObject arguments, CancellationToken cancel);
}

// What the user says to a tool looking outside the workspace (Always: that folder) or changing a
// file (Always: every change). Always lasts until the app closes.
public enum Approval { Deny, Once, Always }

// The tools the model may use, and the one place that runs them. A tool that fails answers with
// the error as text, so the model can read it and try again.
public sealed class ToolBox(IEnumerable<ITool> tools, Workspace? workspace = null)
{
    // Asks before looking twice at the same call, then gives up.
    private const int MaxAsks = 3;

    private readonly Dictionary<string, ITool> byName = tools.ToDictionary(t => t.Spec.Name);

    public IReadOnlyList<ToolSpec> Specs => byName.Values.Select(t => t.Spec).ToList();

    // Asks the user whether a tool may look into a folder outside the workspace. Without it, it may not.
    public Func<string, CancellationToken, Task<Approval>>? Ask { get; set; }

    // Asks the user whether a change to a file may be made. Without it, none may.
    public Func<Change, CancellationToken, Task<Approval>>? Confirm { get; set; }
    // The user said yes to every change in the project, and to those in these folders outside it.
    private volatile bool changesAllowed;
    private readonly List<string> changeFolders = [];

    // Asks the user whether a command may run. Without it, none may.
    public Func<CommandAsk, CancellationToken, Task<Approval>>? ConfirmCommand { get; set; }
    // A running command's output as it comes, by tool call id (on a thread pool thread).
    public Action<string, string>? Output { get; set; }
    // The command prefixes the user said not to ask about again.
    public CommandRules Commands { get; } = new();

    // Looking only: read files, find them by name, search inside them.
    public static ToolBox ReadOnly(Workspace workspace) =>
        new([new ReadFileTool(workspace), new GlobTool(workspace), new GrepTool(workspace)], workspace);

    // Looking, changing files and running commands (in `folder`, the project's by default) with the user's OK;
    // with `jobs`, in the background too, and with `monitors` watching their output.
    public static ToolBox Coding(Workspace workspace, Func<string>? folder = null, Jobs? jobs = null, Monitors? monitors = null)
    {
        folder ??= () => workspace.Root;
        var tools = new List<ITool> {
            new ReadFileTool(workspace), new GlobTool(workspace), new GrepTool(workspace),
            new EditFileTool(workspace), new WriteFileTool(workspace), new DeleteFileTool(workspace),
            new CommandTool(folder, jobs),
        };
        if (jobs != null)
            tools.AddRange([new CommandOutputTool(jobs), new StopCommandTool(jobs)]);
        if (jobs != null && monitors != null)
            tools.AddRange([new MonitorTool(folder, jobs, monitors), new StopMonitorTool(monitors)]);
        return new ToolBox(tools, workspace);
    }

    public string Title(ToolCall call)
    {
        if (!byName.TryGetValue(call.Name, out ITool? tool))
            return call.Name;
        return Arguments(call) is { } arguments ? tool.Title(arguments) : tool.Spec.Name;
    }

    public async Task<ToolResult> RunAsync(ToolCall call, CancellationToken cancel = default)
    {
        if (!byName.TryGetValue(call.Name, out ITool? tool))
            return Failed($"There is no tool named {call.Name}. Tools: {string.Join(", ", byName.Keys)}.");
        if (Arguments(call) is not { } arguments)
            return Failed($"The arguments are not a JSON object: {call.Arguments}");
        if (tool is IChangeTool changer)
            return await ChangeAsync(changer, arguments, cancel);
        if (tool is CommandTool command)
            return await CommandAsync(command, call.Id, arguments, cancel);
        if (tool is MonitorTool monitor)
            return await MonitorAsync(monitor, arguments, cancel);
        // Folders allowed for this call only.
        var once = new List<string>();
        try {
            for (int asks = 0; ; ++asks) {
                try {
                    return await Task.Run(() => tool.Run(arguments, cancel), cancel);
                }
                catch (OutsideException e) when (Ask != null && workspace != null && asks < MaxAsks) {
                    Approval answer = await Ask(e.Folder, cancel);
                    if (answer == Approval.Deny)
                        return Failed($"The user did not allow reading {e.Folder}.");
                    workspace.Allow(e.Folder);
                    if (answer == Approval.Once)
                        once.Add(e.Folder);
                }
                catch (Exception e) when (e is ToolException or IOException or UnauthorizedAccessException or ArgumentException) {
                    return Failed(e.Message);
                }
            }
        }
        finally {
            foreach (string folder in once)
                workspace!.Forget(folder);
        }
    }

    // Works the change out, shows it to the user, makes it if they say yes.
    private async Task<ToolResult> ChangeAsync(IChangeTool tool, JsonObject arguments, CancellationToken cancel)
    {
        try {
            Change change = await Task.Run(() => tool.Plan(arguments, cancel), cancel);
            if (!Allowed(change)) {
                if (Confirm == null)
                    return Failed("Changing files needs the user's OK, and there is nobody to ask.");
                Approval answer = await Confirm(change, cancel);
                if (answer == Approval.Deny)
                    return Failed($"The user did not allow this change to {change.Path}.");
                if (answer == Approval.Always && change.Outside is { } folder)
                    lock (changeFolders)
                        changeFolders.Add(folder);
                else if (answer == Approval.Always)
                    changesAllowed = true;
            }
            change.Apply();
            return change.Deletes ? new ToolResult($"Deleted {change.Path}.", "deleted", true)
                : new ToolResult($"Changed {change.Path}:\n{change.Diff}", change.Summary, true);
        }
        catch (Exception e) when (e is ToolException or IOException or UnauthorizedAccessException or ArgumentException) {
            return Failed(e.Message);
        }
    }

    // Asks about the command, unless its prefixes were allowed, then runs it.
    private async Task<ToolResult> CommandAsync(CommandTool tool, string id, JsonObject arguments, CancellationToken cancel)
    {
        CommandPlan plan;
        try {
            plan = tool.Plan(arguments);
        }
        catch (ToolException e) {
            return Failed(e.Message);
        }
        if (await ApproveAsync(plan, cancel) is { } refused)
            return refused;
        try {
            if (plan.Background)
                return tool.Start(plan);
            return await tool.RunAsync(plan, piece => Output?.Invoke(id, piece), cancel);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) {
            return Failed(e.Message);
        }
    }

    // Null when the command may run (allowed before, or the user said yes); else why not.
    private async Task<ToolResult?> ApproveAsync(CommandPlan plan, CancellationToken cancel)
    {
        if (Commands.Allows(plan.Command))
            return null;
        if (ConfirmCommand == null)
            return Failed("Running commands needs the user's OK, and there is nobody to ask.");
        IReadOnlyList<string> prefixes = Commands.Missing(plan.Command) ?? [];
        Approval answer = await ConfirmCommand(new CommandAsk(plan.Command, plan.Folder, prefixes, plan.Background), cancel);
        if (answer == Approval.Deny)
            return Failed("The user did not allow running this command.");
        if (answer == Approval.Always)
            Commands.Allow(prefixes);
        return null;
    }

    // Watches a job, or a command it starts first (asked about like any command).
    private async Task<ToolResult> MonitorAsync(MonitorTool tool, JsonObject arguments, CancellationToken cancel)
    {
        try {
            MonitorPlan plan = tool.Plan(arguments);
            if (plan.Command is { } command && await ApproveAsync(command, cancel) is { } refused)
                return refused;
            return tool.Start(plan);
        }
        catch (ToolException e) {
            return Failed(e.Message);
        }
    }

    private bool Allowed(Change change)
    {
        if (change.Outside is not { } folder)
            return changesAllowed;
        lock (changeFolders)
            return changeFolders.Any(allowed => Workspace.IsUnder(folder, allowed));
    }

    private static ToolResult Failed(string message) => new("Error: " + message, message, false);

    private static JsonObject? Arguments(ToolCall call)
    {
        try {
            return JsonNode.Parse(call.Arguments) as JsonObject;
        }
        catch (JsonException) {
            return null;
        }
    }

    // Small helpers for reading arguments.
    internal static string? Text(JsonObject arguments, string name) =>
        arguments[name] is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    internal static string Required(JsonObject arguments, string name) =>
        Text(arguments, name) is { Length: > 0 } text ? text : throw new ToolException($"\"{name}\" is required.");

    internal static int? Number(JsonObject arguments, string name)
    {
        if (arguments[name] is not JsonValue value)
            return null;
        if (value.TryGetValue(out int number))
            return number;
        if (value.TryGetValue(out double real))
            return (int)real;
        // Small models often quote numbers.
        return value.TryGetValue(out string? text) && int.TryParse(text, out number) ? number : null;
    }

    internal static bool Flag(JsonObject arguments, string name) =>
        arguments[name] is JsonValue value && (value.TryGetValue(out bool flag) ? flag
            : value.TryGetValue(out string? text) && bool.TryParse(text, out flag) && flag);

    internal static JsonObject Schema(string[] required, params (string Name, string Type, string Description)[] properties)
    {
        var props = new JsonObject();
        foreach (var (name, type, description) in properties)
            props[name] = new JsonObject { ["type"] = type, ["description"] = description };
        return new JsonObject {
            ["type"] = "object",
            ["properties"] = props,
            ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
        };
    }
}
