using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using HxTCode.Connections;

namespace HxTCode.Tools;

// A command the model wants to run, worked out but not started: the user is asked about it first.
public sealed record CommandPlan(string Command, string Folder, TimeSpan Timeout, bool Background = false);

// What the user is asked: the command, where it runs (and whether in the background), and the prefixes "don't ask again" would allow
// (none when some part of it can't be allowed that way).
public sealed record CommandAsk(string Command, string Folder, IReadOnlyList<string> Prefixes, bool Background = false);

// Runs a shell command for the model, the same way "!" runs one for the user, in the folder "!"
// commands run in. Each one is approved by the user, unless they allowed its prefix. With `jobs`, it
// can also start one in the background.
public sealed class CommandTool(Func<string> folder, Jobs? jobs = null) : ITool
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(2);
    public static readonly TimeSpan MaxTimeout = TimeSpan.FromMinutes(10);

    public ToolSpec Spec { get; } = new("run_command",
        $"Run a shell command ({ShellProgram.Default.Name}{(OperatingSystem.IsWindows() ? " on Windows" : "")}) in the project folder, e.g. a build or the tests. " +
        "stdout and stderr come back together with the exit code; long output keeps its start and end. " +
        "The command can't read input: don't run anything that waits for it. The user approves each command." +
        (jobs != null ? " For something that keeps running (a server, an app, a watcher) set background: it returns at once " +
            "with a job id; read its output with command_output, stop it with stop_command." : ""),
        jobs != null
            ? ToolBox.Schema(["command"],
                ("command", "string", "The command line to run."),
                ("timeout", "integer", $"Seconds before it is stopped. Default {(int)DefaultTimeout.TotalSeconds}, at most {(int)MaxTimeout.TotalSeconds}. Not for background."),
                ("background", "boolean", "Run it in the background and return at once with a job id. Default false."))
            : ToolBox.Schema(["command"],
                ("command", "string", "The command line to run."),
                ("timeout", "integer", $"Seconds before it is stopped. Default {(int)DefaultTimeout.TotalSeconds}, at most {(int)MaxTimeout.TotalSeconds}.")));

    public string Title(JsonObject arguments) =>
        (ToolBox.Flag(arguments, "background") ? "Start " : "Run ") + Shorten(ToolBox.Text(arguments, "command") ?? "?");

    public ToolResult Run(JsonObject arguments, CancellationToken cancel) =>
        throw new ToolException("run_command needs the user's OK.");

    public CommandPlan Plan(JsonObject arguments)
    {
        string command = ToolBox.Required(arguments, "command").Trim();
        int seconds = ToolBox.Number(arguments, "timeout") ?? (int)DefaultTimeout.TotalSeconds;
        var timeout = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, (int)MaxTimeout.TotalSeconds));
        bool background = ToolBox.Flag(arguments, "background");
        if (background && jobs == null)
            throw new ToolException("Commands can't run in the background here.");
        return new CommandPlan(command, folder(), timeout, background);
    }

    // Starts it in the background: the model gets the job id at once.
    public ToolResult Start(CommandPlan plan)
    {
        Job job = jobs!.Start(plan.Command, plan.Folder, started => started.ForModel = true);
        return new ToolResult($"Started job {job.Id} in the background. Read its output with command_output (id {job.Id}); " +
            "stop it with stop_command.", $"job {job.Id}", true);
    }

    // Runs it; `output` gets the output as it comes. Running out of time stops it, and what it said
    // so far comes back. Stopping the answer stops it too (and throws). With jobs, Ctrl+B can move it
    // to the background: then the model hears the job's id and what it said so far.
    public async Task<ToolResult> RunAsync(CommandPlan plan, Action<string>? output, CancellationToken cancel)
    {
        var text = new Shell.HeadTail(Shell.MaxOutput);
        using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timer.CancelAfter(plan.Timeout);
        void Said(string piece)
        {
            lock (text)
                text.Append(piece);
            output?.Invoke(piece);
        }
        int? exitCode = null;
        Job? moved = null;
        try {
            ShellRun run;
            if (jobs == null)
                run = await Shell.RunAsync(plan.Command, plan.Folder, Said, timer.Token);
            else {
                ForegroundRun here = jobs.RunHere(plan.Command, plan.Folder, Said);
                using (timer.Token.Register(here.Stop))
                    await Task.WhenAny(here.Done, here.Moved);
                if (here.Moved.IsCompleted) {
                    moved = here.Moved.Result;
                    moved.ForModel = true;
                }
                run = moved == null ? await here.Done : null!;
            }
            if (moved == null)
                exitCode = run.ExitCode;
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) { }

        string said;
        lock (text)
            said = text.ToString().TrimEnd('\n');
        if (moved != null)
            return new ToolResult($"The user moved it to the background: it goes on as job {moved.Id}. " +
                $"Read its output with command_output (id {moved.Id}); stop it with stop_command. What it said so far:" +
                (said.Length > 0 ? $"\n```\n{said}\n```" : "\n(no output)"), $"moved to job {moved.Id}", true);
        int lines = said.Length == 0 ? 0 : said.Split('\n').Length;
        string head = exitCode is { } code ? $"Exit code {code}." : $"Stopped: it was still running after {(int)plan.Timeout.TotalSeconds} s.";
        string body = said.Length > 0 ? $"\n```\n{said}\n```" : "\n(no output)";
        string summary = (exitCode is { } c ? $"exit {c}" : "timed out") + " · " + ReadFileTool.Plural(lines, "line");
        return new ToolResult(head + body, summary, exitCode == 0);
    }

    private static string Shorten(string command)
    {
        string line = command.Trim().ReplaceLineEndings(" ⏎ ");
        return line.Length <= 60 ? line : line[..59] + "…";
    }
}

// Which commands run without asking. A command is split where another one starts (&&, ||, &, |, ;,
// a new line); it runs unasked only when every part's prefix was allowed. A part's prefix is its
// program (lowercase, no .exe; with its folder when it was given one), plus the subcommand for tools
// that have them (git status, dotnet build, npm test). Parts that write to files (>), run something hidden ($(...), `...`), set
// variables (X=1 cmd) or run other commands (cmd, start, for, sudo...) have no prefix: they are
// always asked about. Allowed prefixes are kept in memory only.
public sealed class CommandRules
{
    private static readonly HashSet<string> Subcommands = new(StringComparer.OrdinalIgnoreCase) {
        "git", "dotnet", "npm", "npx", "pnpm", "yarn", "bun", "cargo", "go", "uv", "pip", "poetry", "conda",
        "docker", "kubectl", "gh", "winget", "choco", "scoop", "rustup", "mvn", "gradle", "make", "cmake", "msbuild",
    };

    private static readonly HashSet<string> Runners = new(StringComparer.OrdinalIgnoreCase) {
        "cmd", "powershell", "pwsh", "sh", "bash", "zsh", "wsl", "start", "call", "for", "if", "env", "sudo", "runas",
        "xargs", "nohup", "time", "exec", "eval", "source", "nice", "watch", "timeout", "forfiles",
    };

    private readonly HashSet<string> allowed = new(StringComparer.OrdinalIgnoreCase);

    public bool Allows(string command) => Missing(command) is { Count: 0 };

    // The prefixes still to allow for `command` to run unasked; null when it never can.
    public IReadOnlyList<string>? Missing(string command)
    {
        if (Prefixes(command) is not { } prefixes)
            return null;
        lock (allowed)
            return prefixes.Where(p => !allowed.Contains(p)).ToList();
    }

    public void Allow(IEnumerable<string> prefixes)
    {
        lock (allowed)
            allowed.UnionWith(prefixes);
    }

    // Each part's prefix, once; null when a part has none.
    public static IReadOnlyList<string>? Prefixes(string command)
    {
        var prefixes = new List<string>();
        foreach (string part in Parts(command)) {
            if (Prefix(part) is not { } prefix)
                return null;
            if (!prefixes.Contains(prefix, StringComparer.OrdinalIgnoreCase))
                prefixes.Add(prefix);
        }
        return prefixes.Count > 0 ? prefixes : null;
    }

    // Split wherever another command could start. Quotes and escapes are not looked at: a split too
    // many only means one more part to allow.
    public static IReadOnlyList<string> Parts(string command) =>
        Regex.Split(command, @"[&|;\r\n]+").Select(p => p.Trim()).Where(p => p.Length > 0).ToList();

    public static string? Prefix(string part)
    {
        if (part.IndexOfAny(['>', '`', '<']) >= 0 || part.Contains("$("))
            return null;
        string line = part.TrimStart('@', '(').TrimEnd(')').Trim();
        // A quoted program may have spaces in its path: "C:\Program Files\x\tool.exe" a b.
        string? quoted = null;
        if (line.StartsWith('"')) {
            int end = line.IndexOf('"', 1);
            if (end < 0)
                return null;
            quoted = line[1..end];
            line = "x" + line[(end + 1)..];
        }
        string[] words = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0)
            return null;
        string program = Program(quoted ?? words[0]);
        string name = program[(program.LastIndexOfAny(['/', '\\']) + 1)..];
        if (!Regex.IsMatch(name, @"^[a-z0-9][a-z0-9_.+-]*$") || program.Contains('=') || Runners.Contains(name))
            return null;
        if (Subcommands.Contains(program) && words.Length > 1 && Regex.IsMatch(words[1], @"^[a-zA-Z][a-zA-Z0-9:_-]*$"))
            return program + " " + words[1].ToLowerInvariant();
        return program;
    }

    // Lowercase, without .exe and the like. A program given with its folder keeps it, so a git.exe
    // somewhere else isn't the git that was allowed.
    private static string Program(string word)
    {
        string program = word.Trim('\'').ToLowerInvariant();
        foreach (string extension in new[] { ".exe", ".cmd", ".bat", ".com" })
            if (program.EndsWith(extension))
                return program[..^extension.Length];
        return program;
    }
}
