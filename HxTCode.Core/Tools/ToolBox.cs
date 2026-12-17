using System.Text.Json;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Mcp;

namespace HxTCode.Tools;

public interface ITool
{
    ToolSpec Spec { get; }

    // A few words for the screen: "Read src/App.cs".
    string Title(JsonObject arguments);

    ToolResult Run(JsonObject arguments, CancellationToken cancel);
}

// A tool that only looks: plan mode keeps it.
public interface IReadOnlyTool : ITool;

// A tool that takes a while and talks to the model itself (a subagent). Several run at once.
public interface IAsyncTool : ITool
{
    Task<ToolResult> RunAsync(JsonObject arguments, ToolRun run, CancellationToken cancel);
}

// What a long tool gets from the chat that runs it: the model's connection, where to say how it's going,
// and who hears of the files it changes (for checkpoints).
public sealed record ToolRun(IConnection Connection, Action<string> Progress, Action<string, byte[]?>? Changed = null);

// What the user says to a tool looking outside the workspace (Always: that folder) or changing a
// file (Always: every change) or running an MCP tool (Always: that tool). Always lasts until the app closes.
public enum Approval { Deny, Once, Always }

// The tools the model may use, and the one place that runs them. A tool that fails answers with
// the error as text, so the model can read it and try again.
public sealed class ToolBox(IEnumerable<ITool> tools, Workspace? workspace = null, WebAccess? web = null)
{
    // Asks before looking twice at the same call, then gives up.
    private const int MaxAsks = 3;

    // Locked: MCP servers add their tools while a chat may be reading them.
    private readonly Dictionary<string, ITool> byName = tools.ToDictionary(t => t.Spec.Name);

    // The tools offered now: in plan mode only those that look, and exit_plan_mode only then.
    public IReadOnlyList<ToolSpec> Specs
    {
        get {
            if (parent != null)
                return parent.Specs.Where(spec => only!.Contains(spec.Name)).ToList();
            // The same whatever the mode or the sandbox: a change would miss the model's cache.
            lock (byName)
                return byName.Values.Where(Offered).Select(t => t.Spec).ToList();
        }
    }

    // A subagent's toolbox: it runs its tools (those in `only`) through `parent`, so what the user said yes
    // to, the mode and plan mode hold for both, and the questions say which subagent asks.
    private ToolBox? parent;
    private HashSet<string>? only;
    private string? agent;
    private Action<string, byte[]?>? agentChanged;

    // The subagent asking while a question runs (null: the main conversation).
    private static readonly AsyncLocal<string?> asking = new();
    public static string? Asking => asking.Value;

    // One question at a time, even when subagents ask together.
    private readonly SemaphoreSlim turn = new(1, 1);

    // Some of these tools for the subagent `agent`; `changed` hears of the files it changes.
    public ToolBox Subset(IEnumerable<string> names, string agent, Action<string, byte[]?>? changed = null) =>
        new([], workspace, web) { parent = this, only = names.ToHashSet(), agent = agent, agentChanged = changed };

    // Runs alongside the other calls of the same answer, instead of after them.
    public bool RunsAlongside(ToolCall call) => Find(call.Name) is IAsyncTool;

    // More tools (an MCP server's, once it's connected); a name already there keeps its tool.
    public void Add(IEnumerable<ITool> more)
    {
        lock (byName)
            foreach (ITool tool in more)
                byName.TryAdd(tool.Spec.Name, tool);
    }

    // The tools that `which` picks leave (a server's that was disabled or reloaded).
    public void Remove(Func<ITool, bool> which)
    {
        lock (byName)
            foreach (string name in byName.Where(pair => which(pair.Value)).Select(pair => pair.Key).ToList())
                byName.Remove(name);
    }

    private ITool? Find(string name)
    {
        if (parent != null)
            return only!.Contains(name) ? parent.Find(name) : null;
        lock (byName)
            return byName.GetValueOrDefault(name);
    }

    // The mode (Shift+Tab) that may allow requests without asking the user.
    public PermissionPolicy Policy { get; } = new();

    // Plan mode: the model looks around and shows a plan before it may change anything.
    // Changed fires on the thread that switched it (the plan's yes ends it from a tool run).
    public bool PlanMode {
        get => planMode;
        set {
            if (planMode == value)
                return;
            planMode = value;
            PlanModeChanged?.Invoke();
        }
    }
    private volatile bool planMode;
    public event Action? PlanModeChanged;

    // Asks the user about the model's plan: Once starts it, Always starts it and allows every
    // change in the project, Deny keeps planning. Without it, plan mode can't end from the model.
    public Func<string, CancellationToken, Task<Approval>>? ApprovePlan { get; set; }

    // Asks the user whether a tool may look into a folder outside the workspace (the folder, then what
    // wants it: the tool's title or the command). Without it, it may not.
    public Func<string, string, CancellationToken, Task<Approval>>? Ask { get; set; }

    // Asks the user whether a change to a file may be made. Without it, none may.
    public Func<Change, CancellationToken, Task<Approval>>? Confirm { get; set; }
    // The user said yes to every change in the project, and to those in these folders outside it.
    private volatile bool changesAllowed;
    private readonly List<string> changeFolders = [];

    // Asks the user whether a command may run. Without it, none may.
    public Func<CommandAsk, CancellationToken, Task<Approval>>? ConfirmCommand { get; set; }
    // A running command's output as it comes, by tool call id (on a thread pool thread).
    public Action<string, string>? Output { get; set; }
    // A command the model waits for begins to run (allowed, boxed if it is), by its call's id.
    public Action<string>? CommandStarted { get; set; }
    // The command prefixes the user said not to ask about again.
    public CommandRules Commands { get; } = new();
    // Makes the box a command runs in, when commands are boxed (Policy.Settings says when).
    public Func<SandboxRules, ISandbox?> MakeSandbox { get; set; } = Sandboxes.Create;
    // Asks the user whether an MCP tool may run with these arguments. Without it, none may.
    public Func<McpTool, JsonObject, CancellationToken, Task<Approval>>? ConfirmMcp { get; set; }
    // The MCP tools the user said yes to until the app closes.
    private readonly HashSet<string> mcpAllowed = [];
    // Asks the user whether a web tool may fetch from a domain, or search. Without it, none may.
    public Func<WebAsk, CancellationToken, Task<Approval>>? AskWeb { get; set; }

    // Looking only: read files, find them by name, search inside them.
    public static ToolBox ReadOnly(Workspace workspace) =>
        new([new ReadFileTool(workspace), new GlobTool(workspace), new GrepTool(workspace)], workspace);

    // Looking, changing files and running commands (in `folder`, the project's by default) with the user's OK;
    // with `jobs`, in the background too, and with `monitors` watching their output. With `search` (the
    // provider to use, asked each time so a change in /settings counts), the web tools too. With memories,
    // also remember and forget; their folder (and only it) can then be read without asking.
    public static ToolBox Coding(Workspace workspace, Func<string>? folder = null, Jobs? jobs = null, Monitors? monitors = null,
        Func<ISearchProvider>? search = null, MemoryStore? memories = null)
    {
        folder ??= () => workspace.Root;
        var tools = new List<ITool> {
            new ReadFileTool(workspace), new GlobTool(workspace), new GrepTool(workspace),
            new EditFileTool(workspace), new WriteFileTool(workspace), new DeleteFileTool(workspace),
            new CommandTool(folder, jobs), new ExitPlanModeTool(),
        };
        if (jobs != null)
            tools.AddRange([new CommandOutputTool(jobs), new StopCommandTool(jobs)]);
        if (jobs != null && monitors != null)
            tools.AddRange([new MonitorTool(folder, jobs, monitors), new StopMonitorTool(monitors)]);
        if (memories != null) {
            tools.AddRange([new RememberTool(memories), new ForgetTool(memories)]);
            workspace.Allow(memories.Folder);
        }
        if (search == null)
            return new ToolBox(tools, workspace);
        var web = new WebAccess();
        tools.AddRange([new WebFetchTool(web), new WebSearchTool(web, search)]);
        return new ToolBox(tools, workspace, web);
    }

    // Looking and changing files with the user's OK, and handing work to subagents (and workflows).
    public static ToolBox WithAgents(Workspace workspace)
    {
        ToolBox box = Coding(workspace);
        var agents = new AgentTool(box, workspace.Root);
        box.Add([agents, new WorkflowTool(agents, workspace.Root)]);
        return box;
    }

    // The tool that starts subagents, when there is one.
    public AgentTool? Agents => Find("agent") as AgentTool;

    private bool Offered(ITool tool) => planMode ? tool is IReadOnlyTool or ExitPlanModeTool : tool is not ExitPlanModeTool;

    public string Title(ToolCall call)
    {
        if (Find(call.Name) is not { } tool)
            return call.Name;
        return Arguments(call) is { } arguments ? tool.Title(arguments) : tool.Spec.Name;
    }

    // `changed` hears of each file a change was made to, with the file's bytes from before (null: there
    // was none), so it can be put back later. `run` is for long tools (subagents): without it they can't run.
    public async Task<ToolResult> RunAsync(ToolCall call, CancellationToken cancel = default, Action<string, byte[]?>? changed = null,
        ToolRun? run = null)
    {
        if (Find(call.Name) is not { } tool)
            return Failed($"There is no tool named {call.Name}. Tools: {string.Join(", ", Specs.Select(s => s.Name))}.");
        if (parent != null) {
            asking.Value = agent;
            return await parent.RunAsync(call, cancel, agentChanged ?? changed, run);
        }
        if (Arguments(call) is not { } arguments)
            return Failed($"The arguments are not a JSON object: {call.Arguments}");
        if (!Offered(tool))
            return Failed(planMode
                ? $"Plan mode is on: {call.Name} can't be used until the user approves your plan. Only look around now, then show the plan with exit_plan_mode."
                : "Plan mode is off, so there is no plan to show: just go on with the work.");
        if (tool is ExitPlanModeTool)
            return await ExitPlanAsync(arguments, cancel);
        if (tool is IChangeTool changer)
            return await ChangeAsync(changer, arguments, cancel, changed);
        if (tool is CommandTool command)
            return await CommandAsync(command, call.Id, arguments, cancel);
        if (tool is MonitorTool monitor)
            return await MonitorAsync(monitor, arguments, cancel);
        if (tool is McpTool mcp)
            return await McpAsync(mcp, arguments, cancel);
        if (tool is IAsyncTool slow) {
            if (run == null)
                return Failed($"{call.Name} can't run here.");
            try {
                return await slow.RunAsync(arguments, run, cancel);
            }
            catch (ToolException e) {
                return Failed(e.Message);
            }
        }
        // Folders and web uses allowed for this call only, and what the mode allowed on its own (for the card).
        var once = new List<string>();
        string? note = null;
        var onceWeb = new List<WebAsk>();
        try {
            for (int asks = 0; ; ++asks) {
                try {
                    return Noted(await Task.Run(() => tool.Run(arguments, cancel), cancel), note);
                }
                catch (OutsideException e) when (workspace != null && asks < MaxAsks) {
                    var request = new PermissionRequest(PermissionKind.Read, tool.Spec.Name, $"{tool.Title(arguments)}\nFolder: {e.Folder}");
                    // A call that waited on another's question (a subagent's) is settled when that one allowed the folder for good.
                    var (answer, allowedBy) = await PermitAsync(request, Ask is { } ask ? c => ask(e.Folder, tool.Title(arguments), c) : null, cancel,
                        () => ReadAllowed(e.Folder), answer => {
                            if (answer == Approval.Always) {
                                workspace.Allow(e.Folder);
                                lock (readFolders)
                                    readFolders.Add(e.Folder);
                            }
                        });
                    if (answer == null)
                        return Failed(e.Message);
                    if (answer == Approval.Deny)
                        return Failed($"The user did not allow reading {e.Folder}.");
                    note ??= allowedBy;
                    if (answer == Approval.Once) {
                        workspace.Allow(e.Folder);
                        once.Add(e.Folder);
                    }
                }
                catch (WebAskException e) when (web != null && asks < MaxAsks) {
                    // Fetching and searching only read, so the Allow modes count them as reads.
                    var request = new PermissionRequest(PermissionKind.Read, tool.Spec.Name,
                        e.Ask.Search ? $"Search the web ({e.Ask.Target}) for: {e.Ask.Detail}" : $"Fetch {e.Ask.Detail}");
                    var (answer, allowedBy) = await PermitAsync(request, AskWeb is { } askWeb ? c => askWeb(e.Ask, c) : null, cancel,
                        keep: answer => {
                            if (answer == Approval.Always)
                                web.Allow(e.Ask);
                        });
                    if (answer == null)
                        return Failed(e.Message);
                    if (answer == Approval.Deny)
                        return Failed(e.Ask.Search ? "The user did not allow searching the web."
                            : $"The user did not allow fetching from {e.Ask.Target}.");
                    note ??= allowedBy;
                    if (answer == Approval.Once) {
                        web.Allow(e.Ask);
                        onceWeb.Add(e.Ask);
                    }
                }
                catch (Exception e) when (e is ToolException or IOException or UnauthorizedAccessException or ArgumentException) {
                    return Failed(e.Message);
                }
            }
        }
        finally {
            foreach (string folder in once)
                workspace!.Forget(folder);
            foreach (WebAsk ask in onceWeb)
                web!.Forget(ask);
        }
    }

    // Works the change out, shows it to the user, makes it if they say yes.
    private async Task<ToolResult> ChangeAsync(IChangeTool tool, JsonObject arguments, CancellationToken cancel, Action<string, byte[]?>? changed)
    {
        try {
            Change change = await Task.Run(() => tool.Plan(arguments, cancel), cancel);
            string? note = null;
            if (!Allowed(change)) {
                var request = new PermissionRequest(PermissionKind.Write, tool.Spec.Name, Details(change));
                var (answer, allowedBy) = await PermitAsync(request, Confirm is { } confirm ? c => confirm(change, c) : null, cancel,
                    () => Allowed(change), answer => {
                        if (answer == Approval.Always && change.Outside is { } folder)
                            lock (changeFolders)
                                changeFolders.Add(folder);
                        else if (answer == Approval.Always)
                            changesAllowed = true;
                    });
                note = allowedBy;
                if (answer == null)
                    return Failed("Changing files needs the user's OK, and there is nobody to ask.");
                if (answer == Approval.Deny)
                    return Failed($"The user did not allow this change to {change.Path}.");
            }
            byte[]? before = changed != null && change.Full != null ? Checkpoints.Snapshot(change.Full) : null;
            change.Apply();
            if (change.Full != null)
                changed?.Invoke(change.Full, before);
            return Noted(change.Deletes ? new ToolResult($"Deleted {change.Path}.", "deleted", true)
                : new ToolResult($"Changed {change.Path}:\n{change.Diff}", change.Summary, true), note);
        }
        catch (Exception e) when (e is ToolException or IOException or UnauthorizedAccessException or ArgumentException) {
            return Failed(e.Message);
        }
    }

    // Shows the plan to the user; a yes ends plan mode.
    private async Task<ToolResult> ExitPlanAsync(JsonObject arguments, CancellationToken cancel)
    {
        string plan;
        try {
            plan = Required(arguments, "plan");
        }
        catch (ToolException e) {
            return Failed(e.Message);
        }
        if (ApprovePlan == null)
            return Failed("There is nobody to show the plan to.");
        Approval answer = await ApprovePlan(plan, cancel);
        if (answer == Approval.Deny)
            return new ToolResult("The user wants to keep planning. Stop here and wait for their message: " +
                "they may say what to change. You are still in plan mode.\n\nThe plan:\n" + plan, "keep planning", true);
        if (answer == Approval.Always)
            changesAllowed = true;
        PlanMode = false;
        return new ToolResult("The user approved the plan. Plan mode is off: you can now change files. " +
            "Go ahead with the plan, step by step.\n\nThe plan:\n" + plan, answer == Approval.Always ? "approved, all changes allowed" : "approved", true);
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
        ToolResult? refused;
        string? note = null;
        if (plan.Unboxed && Boxes()) {
            (refused, note) = await ApproveUnboxedAsync(plan, tool.Spec.Name, cancel);
            if (refused != null)
                return refused;
        }
        else {
            (refused, note) = await ApproveAsync(plan, tool.Spec.Name, cancel);
            if (refused != null)
                return refused;
            (refused, plan) = await BoxAsync(plan, cancel);
            if (refused != null)
                return refused;
        }
        try {
            if (plan.Background)
                return Noted(tool.Start(plan), note);
            CommandStarted?.Invoke(id);
            return Noted(await tool.RunAsync(plan, piece => Output?.Invoke(id, piece), cancel), note);
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException) {
            return Failed(e.Message);
        }
    }

    // Asks first (unless the mode allows it, or the user said yes for good to this tool), then calls the server.
    private async Task<ToolResult> McpAsync(McpTool tool, JsonObject arguments, CancellationToken cancel)
    {
        bool allowed;
        lock (mcpAllowed)
            allowed = mcpAllowed.Contains(tool.Spec.Name);
        string? note = null;
        if (!allowed) {
            var request = new PermissionRequest(PermissionKind.Mcp, tool.Spec.Name,
                $"MCP server {tool.Server.Name}, tool {tool.Info.Name}\nArguments: {arguments.ToJsonString()}");
            (Approval? answer, note) = await PermitAsync(request, ConfirmMcp is { } confirm ? c => confirm(tool, arguments, c) : null, cancel,
                () => {
                    lock (mcpAllowed)
                        return mcpAllowed.Contains(tool.Spec.Name);
                }, answer => {
                    if (answer == Approval.Always)
                        lock (mcpAllowed)
                            mcpAllowed.Add(tool.Spec.Name);
                });
            if (answer == null)
                return Failed("MCP tools need the user's OK, and there is nobody to ask.");
            if (answer == Approval.Deny)
                return Failed($"The user did not allow {tool.Spec.Name} to run.");
        }
        try {
            return Noted(await tool.CallAsync(arguments, cancel), note);
        }
        catch (Exception e) when (e is McpException or ToolException) {
            return Failed(e.Message);
        }
    }

    // Refused is null when the command may run (allowed before, by the mode, or the user said yes);
    // else why not. Note says when the mode allowed it, for the card.
    private async Task<(ToolResult? Refused, string? Note)> ApproveAsync(CommandPlan plan, string tool, CancellationToken cancel)
    {
        if (Commands.Allows(plan.Command))
            return (null, null);
        IReadOnlyList<string> prefixes = Commands.Missing(plan.Command) ?? [];
        var request = new PermissionRequest(PermissionKind.Command, tool,
            $"{(plan.Background ? "Run in the background" : "Run")}: {plan.Command}\nFolder: {plan.Folder}");
        var ask = new CommandAsk(plan.Command, plan.Folder, prefixes, plan.Background);
        var (answer, note) = await PermitAsync(request, ConfirmCommand is { } confirm ? c => confirm(ask, c) : null, cancel,
            () => Commands.Allows(plan.Command), answer => {
                if (answer == Approval.Always)
                    Commands.Allow(prefixes);
            });
        if (answer == null)
            return (Failed("Running commands needs the user's OK, and there is nobody to ask."), null);
        if (answer == Approval.Deny)
            return (Failed("The user did not allow running this command."), null);
        return (null, note);
    }

    // Whether commands run boxed now.
    private bool Boxes() =>
        workspace != null && Policy.Settings?.Invoke() is { } options && SandboxModes.Applies(options.Sandbox, Policy.Mode);

    // A command to run outside the sandbox: the mode decides, like for any command (allow all runs it, the
    // judge sees it's outside). Prefixes allowed before don't count, and there's no "for good".
    private async Task<(ToolResult? Refused, string? Note)> ApproveUnboxedAsync(CommandPlan plan, string tool, CancellationToken cancel)
    {
        var request = new PermissionRequest(PermissionKind.Command, tool,
            $"{(plan.Background ? "Run in the background" : "Run")} outside the sandbox: {plan.Command}\nFolder: {plan.Folder}");
        var ask = new CommandAsk(plan.Command, plan.Folder, [], plan.Background, Unboxed: true);
        var (answer, note) = await PermitAsync(request, ConfirmCommand is { } confirm ? c => confirm(ask, c) : null, cancel);
        if (answer == null)
            return (Failed("Running a command outside the sandbox needs the user's OK, and there is nobody to ask."), null);
        if (answer == Approval.Deny)
            return (Failed("The user did not allow running this command outside the sandbox."), null);
        return (null, note);
    }

    // When commands run boxed now: the plan with its box. The folders outside the project it asked for are
    // asked about like reads and changes there (a yes for good counts for later commands too); those
    // allowed before, and those in the settings, go in the box as well.
    private async Task<(ToolResult? Refused, CommandPlan Plan)> BoxAsync(CommandPlan plan, CancellationToken cancel)
    {
        if (workspace == null || Policy.Settings?.Invoke() is not { } options || !SandboxModes.Applies(options.Sandbox, Policy.Mode))
            return (null, plan);
        string root = Workspace.RealPath(workspace.Root);
        bool InProject(string folder) => Workspace.IsUnder(Workspace.RealPath(folder), root);
        var (kind, container) = options.SandboxFor(workspace.Root);

        var read = new List<string>();
        // A box that lets everything be read (Windows' own) needs no asking.
        foreach (string folder in Sandboxes.HidesReads(kind) ? plan.Read ?? [] : []) {
            if (Readable(folder))
                continue;
            var request = new PermissionRequest(PermissionKind.Read, "run_command", $"Let this command read {folder}:\n{plan.Command}");
            var (answer, _) = await PermitAsync(request, Ask is { } ask ? c => ask(folder, "Run " + plan.Command.Split('\n')[0].TrimEnd('\r'), c) : null,
                cancel, () => Readable(folder),
                answer => {
                    if (answer == Approval.Always)
                        workspace.Allow(folder);
                });
            if (answer == null)
                return (Failed("Reading outside the project needs the user's OK, and there is nobody to ask."), plan);
            if (answer == Approval.Deny)
                return (Failed($"The user did not allow the command to read {folder}."), plan);
            read.Add(folder);
        }

        var write = new List<string>();
        foreach (string folder in plan.Write ?? []) {
            if (InProject(folder))
                continue;
            var change = new Change(folder, $"A command may change files in this folder:\n{plan.Command}", () => { },
                Workspace.RealPath(folder));
            if (Allowed(change))
                continue;
            var request = new PermissionRequest(PermissionKind.Write, "run_command", Details(change));
            var (answer, _) = await PermitAsync(request, Confirm is { } confirm ? c => confirm(change, c) : null, cancel,
                () => Allowed(change), answer => {
                    if (answer == Approval.Always)
                        lock (changeFolders)
                            changeFolders.Add(change.Outside!);
                });
            if (answer == null)
                return (Failed("Changing files outside the project needs the user's OK, and there is nobody to ask."), plan);
            if (answer == Approval.Deny)
                return (Failed($"The user did not allow the command to change files in {folder}."), plan);
            write.Add(folder);
        }

        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        List<string> changing;
        lock (changeFolders)
            changing = changeFolders.ToList();
        var rules = new SandboxRules(workspace.Root, workspace.AllowedFolders.Concat(read).Distinct().ToList(),
            changing.Concat(write).Distinct().ToList(), options.SandboxNetwork,
            options.SandboxRead.Select(f => Sandboxes.Expand(f, home)).ToList(),
            options.SandboxWrite.Select(f => Sandboxes.Expand(f, home)).ToList(),
            kind == SandboxKind.Container ? container : null, kind == SandboxKind.Wsl ? new WslBox(options.SandboxDistro) : null);
        try {
            return (null, plan with { Box = MakeSandbox(rules) });
        }
        catch (ToolException e) {
            return (Failed(e.Message), plan);
        }
    }

    // The folders outside the project the user allowed reading for good (not those allowed once: those
    // count for their own call only).
    private readonly List<string> readFolders = [];

    private bool ReadAllowed(string folder)
    {
        lock (readFolders)
            return readFolders.Any(allowed => Workspace.IsUnder(folder, allowed));
    }

    // Inside the project or a folder allowed for reading.
    private bool Readable(string folder)
    {
        try {
            workspace!.Resolve(folder);
            return true;
        }
        catch (OutsideException) {
            return false;
        }
    }

    // Watches a job, or a command it starts first (asked about like any command).
    private async Task<ToolResult> MonitorAsync(MonitorTool tool, JsonObject arguments, CancellationToken cancel)
    {
        try {
            MonitorPlan plan = tool.Plan(arguments);
            string? note = null;
            if (plan.Command is { } command) {
                (ToolResult? refused, note) = await ApproveAsync(command, tool.Spec.Name, cancel);
                if (refused != null)
                    return refused;
                (refused, command) = await BoxAsync(command, cancel);
                if (refused != null)
                    return refused;
                plan = plan with { Command = command };
            }
            return Noted(tool.Start(plan), note);
        }
        catch (ToolException e) {
            return Failed(e.Message);
        }
    }

    // The one gate for anything that needs the user's OK (reads outside, changes; commands and MCP
    // tools go through here too): the mode may allow it on its own (the note says how, for the tool
    // card), else `ask` asks the user. A null answer: there is nobody to ask. Questions go one at a
    // time (subagents ask too): once it's this one's turn, `settled` true means an answer before it
    // allowed it already; `keep` saves a yes before the next question may look.
    public async Task<(Approval? Answer, string? Note)> PermitAsync(PermissionRequest request,
        Func<CancellationToken, Task<Approval>>? ask, CancellationToken cancel, Func<bool>? settled = null,
        Action<Approval>? keep = null)
    {
        if (await Policy.AutoAllowAsync(request, cancel) is { } note)
            return (Approval.Once, note);
        if (ask == null)
            return (null, null);
        // A subagent waiting here shows as blocked in the list.
        AgentRun? waiting = AgentRun.Current.Value;
        waiting?.Block(true);
        try {
            await turn.WaitAsync(cancel);
            try {
                if (settled?.Invoke() == true)
                    return (Approval.Once, null);
                Approval answer = await ask(cancel);
                if (answer != Approval.Deny)
                    keep?.Invoke(answer);
                return (answer, null);
            }
            finally {
                turn.Release();
            }
        }
        finally {
            waiting?.Block(false);
        }
    }

    // The card's summary says when the mode allowed the call without asking.
    private static ToolResult Noted(ToolResult result, string? note) =>
        note == null ? result : result with { Summary = $"{note} · {result.Summary}" };

    private static string Details(Change change) =>
        $"{(change.Deletes ? "Delete" : "Change")} {change.Path}" +
        (change.Outside is { } folder ? $" (outside the project, in {folder})" : "") + $"\n{change.Diff}";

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
        // An array is a list of strings.
        foreach (var (name, type, description) in properties)
            props[name] = type == "array"
                ? new JsonObject { ["type"] = type, ["items"] = new JsonObject { ["type"] = "string" }, ["description"] = description }
                : new JsonObject { ["type"] = type, ["description"] = description };
        return new JsonObject {
            ["type"] = "object",
            ["properties"] = props,
            ["required"] = new JsonArray(required.Select(r => (JsonNode)r).ToArray()),
        };
    }
}
