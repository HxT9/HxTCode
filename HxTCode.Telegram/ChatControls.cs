using HxTCode.Agent;
using HxTCode.Connections;
using HxTCode.Mcp;
using HxTCode.Tools;

namespace HxTCode.Telegram;

// What the CLI's commands do, from a chat: plan mode, the permission mode, jobs, MCP, memory, the
// user's own commands, thinking and /settings. Lists come with a button for each thing; a press
// on one shows it (and what can be done with it). Settings change in place: the menu's message
// becomes the choices, then the menu again.
public sealed partial class TelegramBot
{
    // The settings /settings shows, in this order.
    private static readonly string[] SettingKeys = ["endpoint", "model", "thinking", "mode", "sandbox", "kind", "network", "compact", "steps", "search"];

    // "Native (Windows: ...)" is "Native".
    private static string Short(string name) => name.Split(" (")[0];

    private static string Describe(IConnection connection) =>
        connection is IOpenAiConnection open
            ? $"{connection.DisplayType} · {open.Url}{(open.Model.Length > 0 ? " · " + open.Model : "")}"
            : connection.DisplayType;

    private static string Plural(int count, string word, string? words = null) => $"{count} {(count == 1 ? word : words ?? word + "s")}";

    // A button per name; the one in use has a tick.
    private static List<Button> Choices(IReadOnlyList<string> names, int current, string data) =>
        [.. names.Select((name, i) => new Button(Shorten((i == current ? "✓ " : "") + name, 60), data + i))];

    private static string McpState(McpServer server) => server.Status switch {
        McpStatus.Connected => "connected · " + Plural(server.Tools.Count, "tool"),
        McpStatus.Failed => "failed: " + Shorten((server.Error ?? "").Split('\n')[0], 60),
        McpStatus.Disabled => "disabled",
        _ => "connecting…",
    };

    private sealed partial class ChatLink
    {
        // What the last lists showed, for their buttons (by place; the attachment in the button says
        // it's still the same session).
        private IReadOnlyList<McpServer> mcpShown = [];
        private IReadOnlyList<Memory> memoriesShown = [];
        private IReadOnlyList<string> modelsShown = [];
        private ThinkingMenu? thinkingShown;

        // The session behind the attached one, when the server runs it (a CLI's isn't reachable).
        private AgentSession? Local() => session != null && bot.host is ILocalSessions host ? host.Local(session) : null;

        private async Task<AgentSession?> LocalOr(string command)
        {
            if (Local() is { } local)
                return local;
            await Say($"This session runs in a CLI: use /{command} there.");
            return null;
        }

        private CustomCommand? Own(string where, string typed) =>
            CustomCommands.Find(CustomCommands.Load(where, bot.commandsFolder), typed);

        // The user's own commands, for /help.
        private string OwnHelp()
        {
            IReadOnlyList<CustomCommand> own = CustomCommands.Load(session != null ? folder : bot.folder(), bot.commandsFolder);
            return own.Count == 0 ? "" : "\n\nYour commands:\n" + string.Join('\n', own.Select(c => $"/{c.Name}: {c.Shown}"));
        }

        // A press on one of these buttons: true when it was one.
        private async Task<bool> Control(string data, int? pressed)
        {
            string[] parts = data.Split(':', 3);
            if (parts[0] is "s" or "sv") {
                if (parts[0] == "s")
                    await OpenSetting(parts.Length > 1 ? parts[1] : "menu", pressed);
                else if (parts.Length == 3 && int.TryParse(parts[2], out int choice))
                    await SetSetting(parts[1], choice, pressed);
                return true;
            }
            if (parts[0] is not ("pm" or "j" or "jx" or "c" or "cr" or "cd" or "ce" or "y" or "yd"))
                return false;
            // The session's own: only while it's still the one attached.
            if (parts.Length != 3 || !int.TryParse(parts[1], out int at) || at != attachment || !int.TryParse(parts[2], out int index)
                || Local() is not { } local)
                return true;
            switch (parts[0]) {
            case "pm" when index >= 0 && index < PermissionModes.Names.Length:
                local.Permissions.Mode = (PermissionMode)index;
                await Show(pressed, $"Permission mode: {PermissionModes.Names[index]}");
                break;
            case "j" or "jx":
                await ShowJob(local, index, parts[0] == "jx");
                break;
            case "c" or "cr" or "cd" or "ce" when index >= 0 && index < mcpShown.Count:
                await ShowMcpServer(local, index, parts[0]);
                break;
            case "y" or "yd" when index >= -1 && index < memoriesShown.Count:
                await ShowMemory(local, index, parts[0] == "yd");
                break;
            }
            return true;
        }

        // The message pressed, now this (a new one when there's none).
        private async Task Show(int? pressed, string now, IReadOnlyList<Button>? buttons = null)
        {
            if (pressed is not { } id) {
                await Say(now, buttons);
                return;
            }
            try {
                await bot.telegram.EditAsync(chat, id, Shorten(now, MaxText), buttons);
            }
            catch (Exception e) {
                bot.log($"Telegram: {e.Message}");
            }
        }

        // /plan: on or off; the session says which (PlanModeChanged).
        private async Task TogglePlan()
        {
            if (await LocalOr("plan") is { } local)
                local.PlanMode = !local.PlanMode;
        }

        private async Task OpenModes()
        {
            if (await LocalOr("mode") is not { } local)
                return;
            int now = (int)local.Permissions.Mode;
            await Say($"Permission mode: {PermissionModes.Names[now]}", Choices(PermissionModes.Names, now, $"pm:{attachment}:"));
        }

        // The background commands, newest first.
        private async Task OpenJobs()
        {
            if (await LocalOr("jobs") is not { } local)
                return;
            List<Job> all = [.. local.Jobs.All.Reverse().Take(20)];
            if (all.Count == 0) {
                await Say("No commands in the background.");
                return;
            }
            await Say("Commands in the background (● running):", [.. all.Select(job => new Button(
                Shorten($"{(job.Running ? "●" : "○")} {job.Id} {job.Command.ReplaceLineEndings(" ")} · {job.State}", 60),
                $"j:{attachment}:{job.Id}"))]);
        }

        // A job: what it printed last; it can be stopped while it runs.
        private async Task ShowJob(AgentSession local, int id, bool stop)
        {
            if (local.Jobs.All.FirstOrDefault(j => j.Id == id) is not { } job) {
                await Say("That job is gone: /jobs lists those there are.");
                return;
            }
            if (stop && job.Running) {
                job.Stop();
                await job.Done.WaitAsync(TimeSpan.FromSeconds(5)).ContinueWith(_ => { });
            }
            string tail = string.Join('\n', job.Tail(30));
            string text = $"Job {job.Id} · {job.State}\n$ {job.Command}\n\n{(tail.Length > 0 ? tail : "(nothing printed yet)")}";
            List<Button> buttons = [new Button("🔄 Again", $"j:{attachment}:{job.Id}")];
            if (job.Running)
                buttons.Add(new Button("⏹ Stop it", $"jx:{attachment}:{job.Id}"));
            await Say(Shorten(text, MaxText), buttons);
        }

        // /mcp: the servers and how they are; "/mcp reload" reads the config files again.
        private async Task OpenMcp(string argument)
        {
            if (await LocalOr("mcp") is not { } local)
                return;
            if (argument.Equals("reload", StringComparison.OrdinalIgnoreCase)) {
                local.ReloadMcp();
                await Say("🔌 Reading the MCP config again.");
                return;
            }
            mcpShown = [.. local.Mcp.Servers];
            if (mcpShown.Count == 0) {
                await Say($"No MCP servers. Add them to {local.UserMcpPath} or .mcp.json in the project, then /mcp reload.");
                return;
            }
            await Say("MCP servers:", [.. mcpShown.Select((server, i) => new Button(Shorten($"{server.Name} · {McpState(server)}", 60),
                $"c:{attachment}:{i}"))]);
        }

        // A server, after what was pressed for it: where it is, how it is, its tools.
        private async Task ShowMcpServer(AgentSession local, int index, string action)
        {
            McpServer server = mcpShown[index];
            string? note = null;
            switch (action) {
            case "cr":
                local.Mcp.Reconnect(server);
                note = "Connecting again…";
                break;
            case "cd":
                note = local.Mcp.Disable(server) is { } problem ? $"Disabled until HxTCode closes, couldn't save it: {problem}"
                    : "Disabled: its tools are gone until you enable it.";
                break;
            case "ce":
                note = local.Mcp.Enable(server) is { } failed ? $"Connecting, but couldn't save it: {failed}" : "Connecting…";
                break;
            }
            McpServerConfig config = server.Config;
            string where = config.Kind == McpKind.Http ? config.Url : string.Join(" ", [config.Command, .. config.Args]);
            var lines = new List<string> { $"🔌 {server.Name} · {McpState(server).Split(':')[0]}", where };
            if (server.Status == McpStatus.Failed && server.Error is { Length: > 0 } error)
                lines.Add(error);
            if (server.Status == McpStatus.Connected && server.Tools.Count > 0)
                lines.Add("Tools: " + string.Join(", ", server.Tools.Select(t => t.Info.Name)));
            if (note != null)
                lines.Add("\n" + note);
            List<Button> buttons = server.Status == McpStatus.Disabled ? [new Button("Enable", $"ce:{attachment}:{index}")]
                : [new Button("Reconnect", $"cr:{attachment}:{index}"), new Button("Disable", $"cd:{attachment}:{index}")];
            await Say(Shorten(string.Join('\n', lines), MaxText), buttons);
        }

        // /memory: the instructions files first, then the memories.
        private async Task OpenMemory()
        {
            if (await LocalOr("memory") is not { } local)
                return;
            memoriesShown = local.Memories.List();
            string project = Path.Combine(folder, Instructions.FileName);
            int loaded = Instructions.Find(folder, Instructions.UserFolder).Count;
            List<Button> buttons = [new Button(Shorten($"📄 {Instructions.FileName} · {(File.Exists(project) ? "this project's" : "none yet")}" +
                $" · {Plural(loaded, "file")} loaded", 60), $"y:{attachment}:-1")];
            buttons.AddRange(memoriesShown.Select((m, i) => new Button(Shorten($"[{m.Type}] {m.Name}: {m.Description}", 60), $"y:{attachment}:{i}")));
            await Say($"Memory · {Plural(memoriesShown.Count, "memory", "memories")}", buttons);
        }

        // The instructions files (index -1), or a memory, which can be deleted.
        private async Task ShowMemory(AgentSession local, int index, bool delete)
        {
            if (index < 0) {
                string project = Path.Combine(folder, Instructions.FileName);
                IReadOnlyList<InstructionFile> files = Instructions.Find(folder, Instructions.UserFolder);
                await Say($"📄 {project}\n{(File.Exists(project) ? "" : "Not there yet: /init writes one.\n")}" +
                    (files.Count == 0 ? "No instructions files are loaded." : "Loaded, in this order:\n" + string.Join('\n', files.Select(f => f.Path))));
                return;
            }
            Memory memory = memoriesShown[index];
            if (delete) {
                try {
                    local.Memories.Forget(memory.Name);
                    await Say($"🗑 Forgot \"{memory.Name}\".");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ToolException) {
                    await Say($"❌ Couldn't delete it: {e.Message}");
                }
                return;
            }
            await Say(Shorten($"🧠 [{memory.Type}] {memory.Name}\n{memory.Description}\n\n{memory.Content}", MaxText),
                [new Button("🗑 Delete", $"yd:{attachment}:{index}")]);
        }

        // /hxt_cache_context: the engine writes this chat's newest cache snapshot to its disk.
        private async Task SaveEngineCache()
        {
            if (bot.settings?.Connection is not HxtModelEngineConnection engine) {
                await Say("/hxt_cache_context needs the HxT Model Engine endpoint (/settings).");
                return;
            }
            try {
                int files = await engine.SaveCacheAsync(engine.Model, session!.SessionId);
                await Say(files > 0 ? $"💾 Context cache saved ({Plural(files, "file")})." : "💾 Context cache: nothing new to save.");
            }
            catch (ConnectionException e) {
                await Say($"❌ Couldn't save the context cache: {e.Message}");
            }
        }

        // /thinking: the choices on their own (they go back to /settings' menu).
        private async Task OpenThinking()
        {
            if (bot.settings == null) {
                await Say("/thinking isn't available here.");
                return;
            }
            var (text, buttons) = await SettingChoices("thinking");
            await Say(text, buttons);
        }

        private async Task OpenSettings()
        {
            if (bot.settings == null) {
                await Say("/settings isn't available here.");
                return;
            }
            var (text, buttons) = Menu(null);
            await Say(text, buttons);
        }

        private (string Text, List<Button> Buttons) Menu(string? note)
        {
            Settings s = bot.settings!;
            string Label(string key) => key switch {
                "endpoint" => "Endpoint: " + Describe(s.Connection),
                "model" => "Model: " + (s.Connection is IOpenAiConnection { Model.Length: > 0 } open ? open.Model : "(none)"),
                "thinking" => "Thinking: " + (s.Connection is LocalOpenAiConnection local ? local.ThinkingPicked is { Length: > 0 } picked ? picked : "Default" : "-"),
                "mode" => "Default permission mode: " + PermissionModes.Names[(int)s.Permissions.Mode],
                "sandbox" => "Sandbox: " + SandboxModes.Names[(int)s.Permissions.Sandbox],
                "kind" => "Sandbox kind: " + Short(SandboxModes.KindNames[(int)s.Permissions.SandboxKind]),
                "network" => "Sandbox network: " + (s.Permissions.SandboxNetwork ? "on" : "off"),
                "compact" => "Auto compact: " + Compaction.ChoiceNames()[Compaction.Choice(s.Compact)],
                "steps" => "Tool steps: " + StepLimits.ChoiceNames()[StepLimits.Choice(s.ToolSteps)],
                _ => "Web search: " + Short(WebOptions.Names[(int)s.Web.Search]),
            };
            string text = "⚙️ Settings, for every session on the server (the default mode is for new sessions; /mode changes this one's).\n" +
                "API keys, URLs and the bot's own settings: the CLI's /settings." + (note != null ? "\n\n" + note : "");
            return (text, [.. SettingKeys.Select(key => new Button(Shorten(Label(key), 60), "s:" + key))]);
        }

        // The choices for a setting, the one in use ticked, and a way back to the menu.
        private async Task<(string Text, List<Button> Buttons)> SettingChoices(string key)
        {
            Settings s = bot.settings!;
            (string Title, IReadOnlyList<string> Names, int Now) choices;
            switch (key) {
            case "endpoint":
                choices = ("Endpoint", [.. s.OtherConnections.Prepend(s.Connection).Select(Describe)], 0);
                break;
            case "model":
                if (s.Connection is not IOpenAiConnection open)
                    return ("This endpoint has no models to pick.", [Back()]);
                try {
                    using var wait = new CancellationTokenSource(TimeSpan.FromSeconds(15));
                    modelsShown = [.. (await s.Connection.ListModelsAsync(wait.Token)).Take(40)];
                }
                catch (Exception e) when (e is ConnectionException or OperationCanceledException or HttpRequestException) {
                    return ($"Couldn't list the models: {e.Message}", [Back()]);
                }
                if (modelsShown.Count == 0)
                    return ("The endpoint lists no models.", [Back()]);
                choices = ("Model", modelsShown, modelsShown.ToList().IndexOf(open.Model));
                break;
            case "thinking":
                if (s.Connection is not LocalOpenAiConnection local)
                    return ("This endpoint doesn't think.", [Back()]);
                ThinkingMenu menu = await local.ThinkingMenuAsync();
                if (menu.Names.Count == 0)
                    return (menu.Why + ".", [Back()]);
                thinkingShown = menu;
                choices = ("Thinking", menu.Names, menu.Current);
                break;
            case "mode":
                choices = ("Default permission mode", PermissionModes.Names, (int)s.Permissions.Mode);
                break;
            case "sandbox":
                choices = ("Sandbox", SandboxModes.Names, (int)s.Permissions.Sandbox);
                break;
            case "kind":
                choices = ("Sandbox kind\n\n" + string.Join("\n\n", SandboxModes.KindNames), [.. SandboxModes.KindNames.Select(Short)],
                    (int)s.Permissions.SandboxKind);
                break;
            case "network":
                choices = ("Sandbox network", ["On", "Off"], s.Permissions.SandboxNetwork ? 0 : 1);
                break;
            case "compact":
                choices = ("Auto compact", Compaction.ChoiceNames(), Compaction.Choice(s.Compact));
                break;
            case "steps":
                choices = ("Tool steps a message may take", StepLimits.ChoiceNames(), StepLimits.Choice(s.ToolSteps));
                break;
            case "search":
                choices = ("Web search", [.. WebOptions.Names.Select(Short)], (int)s.Web.Search);
                break;
            default:
                return Menu(null);
            }
            return (choices.Title, [.. Choices(choices.Names, choices.Now, $"sv:{key}:"), Back()]);
        }

        private static Button Back() => new("« Settings", "s:menu");

        private async Task OpenSetting(string key, int? pressed)
        {
            if (bot.settings == null)
                return;
            var (text, buttons) = key == "menu" ? Menu(null) : await SettingChoices(key);
            await Show(pressed, text, buttons);
        }

        // Puts choice `index` in setting `key`, saves, and shows the menu again.
        private async Task SetSetting(string key, int index, int? pressed)
        {
            if (bot.settings is not { } s)
                return;
            bool Fits(int count) => index >= 0 && index < count;
            string? changed = null;
            switch (key) {
            case "endpoint" when Fits(s.OtherConnections.Count + 1):
                if (index > 0) {
                    IConnection picked = s.OtherConnections[index - 1];
                    s.OtherConnections = [.. s.OtherConnections.Where(c => c != picked).Append(s.Connection)];
                    s.Connection = picked;
                }
                changed = "Endpoint: " + Describe(s.Connection);
                break;
            case "model" when Fits(modelsShown.Count) && s.Connection is IOpenAiConnection open:
                open.Model = modelsShown[index];
                changed = "Model: " + open.Model;
                break;
            case "thinking" when thinkingShown is { } menu && Fits(menu.Names.Count) && s.Connection is LocalOpenAiConnection local:
                local.PickThinking(menu, index);
                changed = "Thinking: " + Short(menu.Names[index]);
                break;
            case "mode" when Fits(PermissionModes.Names.Length):
                s.Permissions.Mode = (PermissionMode)index;
                changed = "Default permission mode: " + PermissionModes.Names[index];
                break;
            case "sandbox" when Fits(SandboxModes.Names.Length):
                s.Permissions.Sandbox = (SandboxMode)index;
                changed = "Sandbox: " + SandboxModes.Names[index];
                break;
            case "kind" when Fits(SandboxModes.KindNames.Length):
                s.Permissions.SandboxKind = (SandboxKind)index;
                changed = "Sandbox kind: " + Short(SandboxModes.KindNames[index]);
                break;
            case "network" when Fits(2):
                s.Permissions.SandboxNetwork = index == 0;
                changed = "Sandbox network: " + (index == 0 ? "on" : "off");
                break;
            case "compact" when Fits(Compaction.ChoiceNames().Length):
                Compaction.Choose(s.Compact, index);
                changed = "Auto compact: " + Compaction.ChoiceNames()[index];
                break;
            case "steps" when Fits(StepLimits.Choices.Length):
                s.ToolSteps = StepLimits.Choices[index];
                changed = "Tool steps: " + StepLimits.ChoiceNames()[index];
                break;
            case "search" when Fits(WebOptions.Names.Length):
                s.Web.Search = (SearchProvider)index;
                changed = "Web search: " + Short(WebOptions.Names[index]);
                break;
            }
            if (changed == null)
                return;
            // The attached session copied these when it started.
            if (Local() is { } session) {
                session.AutoCompact = s.Compact;
                session.ToolSteps = s.ToolSteps;
            }
            string note = "✔ " + changed;
            try {
                s.Save(bot.settingsPath);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                note += $"\n❌ Changed until the server stops, couldn't save it: {e.Message}";
            }
            var (text, buttons) = Menu(note);
            await Show(pressed, text, buttons);
            // Some commands are for one endpoint only.
            if (key == "endpoint")
                await bot.ShowCommandsAsync();
        }
    }
}
