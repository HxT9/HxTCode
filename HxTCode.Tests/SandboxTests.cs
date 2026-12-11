using System.Diagnostics;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

// A box that only notes it was used: the command runs as it would without it.
internal sealed class FakeBox : ISandbox
{
    public int Wrapped;

    public Process Start(ProcessStartInfo start, IReadOnlyList<string> files, Action<Process> ready, Action<string?> line, out Task output)
    {
        Interlocked.Increment(ref Wrapped);
        output = Task.CompletedTask;
        return Shell.Start(start, ready, line);
    }
}

// The bwrap command line, and when commands are boxed.
public sealed class BubblewrapTests
{
    private static readonly SandboxRules Rules = new("/p", ["/r"], ["/w"], Network: true);

    private static IReadOnlyList<string> Args(SandboxRules rules) =>
        new Bubblewrap(rules).Arguments("/bin/sh", ["-c", "x"], "/p/sub", ["/tmp/where"], "/home/u");

    // Where `part` starts in `args`, or -1.
    private static int Find(IReadOnlyList<string> args, params string[] part)
    {
        for (int i = 0; i + part.Length <= args.Count; ++i)
            if (args.Skip(i).Take(part.Length).SequenceEqual(part))
                return i;
        return -1;
    }

    [Fact]
    public void TheProjectAndTheAllowedFoldersGoOnTopOfAnEmptyHome()
    {
        var args = Args(Rules);

        int home = Find(args, "--tmpfs", "/home/u");
        Assert.True(home >= 0);
        Assert.True(Find(args, "--bind-try", "/p", "/p") > home);
        Assert.True(Find(args, "--ro-bind-try", "/r", "/r") > home);
        Assert.True(Find(args, "--bind-try", "/w", "/w") > home);
        Assert.True(Find(args, "--ro-bind-try", "/usr", "/usr") >= 0);
        // The shell still writes where it ended up.
        Assert.True(Find(args, "--bind", "/tmp/where", "/tmp/where") > Find(args, "--tmpfs", "/tmp"));
        Assert.Equal(["--chdir", "/p/sub", "--", "/bin/sh", "-c", "x"], args.TakeLast(6));
    }

    [Fact]
    public void TheNetworkIsCutOnlyWhenNotAllowed()
    {
        Assert.DoesNotContain("--unshare-net", Args(Rules));
        Assert.Contains("--unshare-net", Args(Rules with { Network = false }));
    }

    [Fact]
    public void WrapRunsTheShellThroughBwrap()
    {
        var start = new ProcessStartInfo { FileName = "/bin/sh", WorkingDirectory = "/p" };
        start.ArgumentList.Add("-c");
        start.ArgumentList.Add("x");

        new Bubblewrap(Rules, "/usr/bin/bwrap").Wrap(start, []);

        Assert.Equal("/usr/bin/bwrap", start.FileName);
        Assert.Equal(["--chdir", "/p", "--", "/bin/sh", "-c", "x"], start.ArgumentList.TakeLast(6));
    }

    [Fact]
    public void BwrapIsFoundOnThePathOrWhereTheVariableSays()
    {
        string? Env(string name) => name == "PATH" ? "/a:/b" : null;
        Assert.Equal(Path.Combine("/b", "bwrap"), Bubblewrap.Find(Env, p => p == Path.Combine("/b", "bwrap")));
        Assert.Null(Bubblewrap.Find(Env, _ => false));
        Assert.Equal("/x/bwrap", Bubblewrap.Find(n => n == "HXTCODE_BWRAP" ? "/x/bwrap" : null, _ => true));
    }

    [Theory]
    [InlineData(SandboxMode.Off, PermissionMode.AllowAll, false)]
    [InlineData(SandboxMode.Auto, PermissionMode.Normal, false)]
    [InlineData(SandboxMode.Auto, PermissionMode.AllowReadWrite, false)]
    [InlineData(SandboxMode.Auto, PermissionMode.AllowAll, true)]
    [InlineData(SandboxMode.Auto, PermissionMode.Auto, true)]
    [InlineData(SandboxMode.Always, PermissionMode.Normal, true)]
    public void WhenCommandsAreBoxed(SandboxMode sandbox, PermissionMode mode, bool boxed) =>
        Assert.Equal(boxed, SandboxModes.Applies(sandbox, mode));

    [Fact]
    public void TildeIsTheHomeFolder() =>
        Assert.Equal(Path.GetFullPath(Path.Combine("h", ".nuget")), Sandboxes.Expand("~/.nuget", "h"));

    // The real thing, where there is bwrap: home is empty, and only the project can be changed.
    [Fact]
    public async Task OnLinuxOnlyTheProjectIsReachable()
    {
        if (!OperatingSystem.IsLinux() || Bubblewrap.Find(Environment.GetEnvironmentVariable, File.Exists) is not { } bwrap)
            return;
        using var temp = new TempWorkspace();
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var box = new Bubblewrap(new SandboxRules(temp.Root, [], [], Network: true), bwrap);

        ShellRun run = await Shell.RunAsync($"echo hi > inside.txt && ls -A \"{home}\" | wc -l && touch /etc/hxt-test; echo $?",
            temp.Root, sandbox: box);

        Assert.True(File.Exists(Path.Combine(temp.Root, "inside.txt")), run.Output);
        Assert.Equal(["0", "1"], run.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(l => l is "0" or "1"));
    }
}

// run_command with the sandbox on: the box, and the folders outside the project it asks for.
public sealed class SandboxToolTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly TempWorkspace other = new();
    private readonly Jobs jobs = new();
    private readonly ToolBox tools;
    private readonly PermissionOptions options = new();
    private readonly List<SandboxRules> made = [];
    private readonly FakeBox box = new();
    private readonly List<string> asked = [];
    private readonly List<Change> confirmed = [];
    private Approval answer = Approval.Once;

    public SandboxToolTests()
    {
        tools = ToolBox.Coding(temp.Workspace, jobs: jobs);
        tools.ConfirmCommand = (_, _) => Task.FromResult(Approval.Once);
        tools.Ask = (folder, _, _) => {
            asked.Add(folder);
            return Task.FromResult(answer);
        };
        tools.Confirm = (change, _) => {
            confirmed.Add(change);
            return Task.FromResult(answer);
        };
        tools.Policy.Settings = () => options;
        tools.MakeSandbox = rules => {
            made.Add(rules);
            return box;
        };
    }

    public void Dispose()
    {
        jobs.StopAll(TimeSpan.FromSeconds(3));
        temp.Dispose();
        other.Dispose();
    }

    private Task<ToolResult> Run(string command, string[]? read = null, string[]? write = null, bool background = false,
        bool outside = false)
    {
        var arguments = new JsonObject { ["command"] = command };
        if (outside)
            arguments["outside_sandbox"] = true;
        if (read != null)
            arguments["outside_read"] = new JsonArray(read.Select(r => (JsonNode)r).ToArray());
        if (write != null)
            arguments["outside_write"] = new JsonArray(write.Select(w => (JsonNode)w).ToArray());
        if (background)
            arguments["background"] = true;
        return tools.RunAsync(new ToolCall("c1", "run_command", arguments.ToJsonString()));
    }

    [Fact]
    public async Task InNormalModeTheAutoSettingLeavesItOut()
    {
        ToolResult result = await Run("echo hi");

        Assert.True(result.Ok);
        Assert.Empty(made);
        Assert.Equal(0, box.Wrapped);
    }

    [Fact]
    public async Task InAllowAllItRunsInTheBox()
    {
        tools.Policy.Mode = PermissionMode.AllowAll;

        ToolResult result = await Run("echo hi");

        Assert.True(result.Ok);
        SandboxRules rules = Assert.Single(made);
        Assert.Equal(temp.Root, rules.Project);
        Assert.True(rules.Network);
        Assert.Equal(1, box.Wrapped);
    }

    [Fact]
    public async Task AlwaysBoxesItInNormalModeToo()
    {
        options.Sandbox = SandboxMode.Always;
        options.SandboxNetwork = false;

        await Run("echo hi");

        Assert.False(Assert.Single(made).Network);
    }

    [Fact]
    public async Task OffNeverBoxesIt()
    {
        options.Sandbox = SandboxMode.Off;
        tools.Policy.Mode = PermissionMode.AllowAll;

        await Run("echo hi");

        Assert.Empty(made);
    }

    [Fact]
    public async Task AFolderToReadIsAskedAboutAndLetInOnce()
    {
        options.Sandbox = SandboxMode.Always;
        options.SandboxKind = SandboxKind.Container;

        await Run("echo hi", read: [other.Root]);
        await Run("echo hi");

        Assert.Equal([other.Root], asked);
        Assert.Contains(other.Root, made[0].Read);
        Assert.DoesNotContain(other.Root, made[1].Read);
    }

    [Fact]
    public async Task AFolderToReadAllowedForGoodStaysIn()
    {
        options.Sandbox = SandboxMode.Always;
        options.SandboxKind = SandboxKind.Container;
        answer = Approval.Always;

        await Run("echo hi", read: [other.Root]);
        await Run("echo hi", read: [other.Root]);

        Assert.Single(asked);
        Assert.Contains(made[1].Read, f => f.EndsWith(Path.GetFileName(other.Root), StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task NoToAFolderStopsTheCommand()
    {
        options.Sandbox = SandboxMode.Always;
        options.SandboxKind = SandboxKind.Container;
        answer = Approval.Deny;

        ToolResult result = await Run("echo hi", read: [other.Root]);

        Assert.False(result.Ok);
        Assert.Contains("did not allow", result.Text);
        Assert.Empty(made);
    }

    [Fact]
    public async Task WindowsOwnBoxDoesNotAskAboutReads()
    {
        if (!OperatingSystem.IsWindows())
            return;
        options.Sandbox = SandboxMode.Always;

        ToolResult result = await Run("echo hi", read: [other.Root]);

        Assert.True(result.Ok);
        Assert.Empty(asked);
        Assert.Null(Assert.Single(made).Container);
    }

    [Fact]
    public async Task AContainerProjectGetsItsImage()
    {
        options.Sandbox = SandboxMode.Always;
        options.SandboxProjects[temp.Root] = new ProjectSandbox { Kind = SandboxKind.Container, Image = "mine" };

        await Run("echo hi");

        Assert.Equal("mine", Assert.Single(made).Container?.Image);
    }

    // The tool descriptions stay the same whatever the mode, so the model's cache isn't missed;
    // the result says where a command ran.
    [Fact]
    public async Task TheToolsDontChangeWithTheModeAndTheResultSaysWhereItRan()
    {
        string Described() => string.Join("\n", tools.Specs.Select(s => s.Description));
        string before = Described();
        tools.Policy.Mode = PermissionMode.AllowAll;
        Assert.Equal(before, Described());
        Assert.Contains("The result says where it ran.", before);

        ToolResult result = await Run("echo hi");
        Assert.StartsWith("It ran in ", result.Text);
        Assert.Contains("in the sandbox", result.Text);

        ToolResult started = await Run("echo hi", background: true);
        Assert.Contains("It runs in ", started.Text);
    }

    // Outside the sandbox, like Claude Code: allow all runs it without asking.
    [Fact]
    public async Task OutsideTheSandboxAllowAllDoesntAsk()
    {
        tools.ConfirmCommand = (_, _) => throw new InvalidOperationException("asked");
        tools.Policy.Mode = PermissionMode.AllowAll;

        ToolResult result = await Run("echo hi", outside: true);

        Assert.True(result.Ok);
        Assert.Empty(made);
        Assert.Equal(0, box.Wrapped);
    }

    // In auto mode the judge decides, and it's told the command runs outside the sandbox.
    [Fact]
    public async Task OutsideTheSandboxTheJudgeDecides()
    {
        var judge = new FakeJudge(new JudgeVerdict(true, "fine"));
        tools.Policy.Judge = judge;
        tools.Policy.Mode = PermissionMode.Auto;
        tools.ConfirmCommand = (_, _) => throw new InvalidOperationException("asked");

        ToolResult result = await Run("echo hi", outside: true);

        Assert.True(result.Ok);
        Assert.Contains("outside the sandbox", Assert.Single(judge.Asked).Details);
        Assert.Equal(0, box.Wrapped);
    }

    // The judge says no: the user is asked, with Yes/No only (no "for good"), even if its prefix was allowed.
    [Fact]
    public async Task OutsideTheSandboxTheJudgesNoAsksTheUser()
    {
        tools.Policy.Judge = new FakeJudge(new JudgeVerdict(false, "risky"));
        tools.Policy.Mode = PermissionMode.Auto;
        tools.Commands.Allow(["echo"]);
        var asks = new List<CommandAsk>();
        tools.ConfirmCommand = (ask, _) => {
            asks.Add(ask);
            return Task.FromResult(Approval.Once);
        };

        ToolResult result = await Run("echo hi", outside: true);

        Assert.True(result.Ok);
        CommandAsk asked = Assert.Single(asks);
        Assert.True(asked.Unboxed);
        Assert.Empty(asked.Prefixes);
        Assert.Equal(0, box.Wrapped);
    }

    // The card's clock starts when the command does: after the user said yes, not when the model asked.
    [Fact]
    public async Task StartedIsToldOnlyOnceTheCommandRuns()
    {
        var started = new List<string>();
        tools.CommandStarted = id => started.Add(id);
        tools.ConfirmCommand = (_, _) => Task.FromResult(Approval.Deny);

        await Run("echo hi");
        Assert.Empty(started);

        tools.ConfirmCommand = (_, _) => Task.FromResult(Approval.Once);
        await Run("echo hi");
        Assert.Equal(["c1"], started);
    }

    [Fact]
    public async Task OutsideTheSandboxANoStopsIt()
    {
        tools.ConfirmCommand = (_, _) => Task.FromResult(Approval.Deny);
        tools.Policy.Judge = new FakeJudge(new JudgeVerdict(false, "risky"));
        tools.Policy.Mode = PermissionMode.Auto;

        ToolResult result = await Run("echo hi", outside: true);

        Assert.False(result.Ok);
        Assert.Contains("outside the sandbox", result.Text);
        Assert.Empty(made);
    }

    // No sandbox right now: the flag changes nothing, the mode allows it as usual.
    [Fact]
    public async Task WithoutASandboxOutsideIsLikeAnyCommand()
    {
        options.Sandbox = SandboxMode.Off;
        tools.Policy.Mode = PermissionMode.AllowAll;
        tools.ConfirmCommand = (_, _) => throw new InvalidOperationException("asked");

        ToolResult result = await Run("echo hi", outside: true);

        Assert.True(result.Ok);
    }

    [Fact]
    public void AContainerSaysItsImageAndWhereTheProjectIs()
    {
        var rules = new SandboxRules(temp.Root, [], [], Network: true);
        string ran = new ContainerSandbox(rules, new ContainerBox("podman", "mine"), "podman").Where;
        Assert.StartsWith("bash, in a Linux container (mine)", ran);
        Assert.Contains(ContainerSandbox.InBox(temp.Root), ran);
    }

    [Fact]
    public async Task AFolderToChangeIsAskedAboutAsAChange()
    {
        options.Sandbox = SandboxMode.Always;

        await Run("echo hi", write: [other.Root]);

        Change change = Assert.Single(confirmed);
        Assert.NotNull(change.Outside);
        Assert.Contains("echo hi", change.Diff);
        Assert.Contains(other.Root, Assert.Single(made).Write);
    }

    [Fact]
    public async Task FoldersInTheProjectAreNotAsked()
    {
        options.Sandbox = SandboxMode.Always;

        await Run("echo hi", read: [temp.Root], write: [Path.Combine(temp.Root, "sub")]);

        Assert.Empty(asked);
        Assert.Empty(confirmed);
    }

    [Fact]
    public async Task ABoxedCommandThatFailsSaysHowToLetFoldersIn()
    {
        options.Sandbox = SandboxMode.Always;

        ToolResult failed = await Run("exit 3");
        options.Sandbox = SandboxMode.Off;
        ToolResult plain = await Run("exit 3");

        Assert.Contains("outside_read", failed.Text);
        Assert.DoesNotContain("outside_read", plain.Text);
    }

    [Fact]
    public async Task ABackgroundCommandRunsInTheBoxToo()
    {
        options.Sandbox = SandboxMode.Always;

        await Run("echo hi", background: true);
        await Task.WhenAll(jobs.All.Select(j => j.Done));

        Assert.Equal(1, box.Wrapped);
    }

    [Fact]
    public async Task WithoutABoxToMakeTheCommandDoesNotRun()
    {
        options.Sandbox = SandboxMode.Always;
        tools.MakeSandbox = _ => throw new ToolException("no bwrap");

        ToolResult result = await Run("echo hi");

        Assert.False(result.Ok);
        Assert.Contains("no bwrap", result.Text);
    }
}


// The real Windows box: a write-restricted copy of the user's login. Its grants go with the test folders.
public sealed class WriteLockTests : IDisposable
{
    private readonly TempWorkspace project = new TempWorkspace().With("inside.txt", "inside\n");
    private readonly TempWorkspace outside = new TempWorkspace().With("secret.txt", "secret\n");
    private readonly TempWorkspace state = new();
    private string Ledger => Path.Combine(state.Root, "sandbox-grants.txt");

    public void Dispose()
    {
        project.Dispose();
        outside.Dispose();
        state.Dispose();
    }

    private Task<ShellRun> Run(string command, IReadOnlyList<string>? write = null) =>
        Shell.RunAsync(command, project.Root, sandbox: OperatingSystem.IsWindows()
            ? new WriteLockSandbox(new SandboxRules(project.Root, [], write ?? [], Network: true), Ledger) : null);

    [Fact]
    public async Task TheProjectCanBeChangedButNothingOutside()
    {
        if (!OperatingSystem.IsWindows())
            return;
        string made = Path.Combine(outside.Root, "new.txt");

        ShellRun run = await Run($"type inside.txt && echo made> made.txt && echo x> \"{made}\"");

        Assert.Contains("inside", run.Output);
        Assert.True(File.Exists(Path.Combine(project.Root, "made.txt")));
        Assert.False(File.Exists(made));
    }

    [Fact]
    public async Task OutsideCanStillBeRead()
    {
        if (!OperatingSystem.IsWindows())
            return;

        ShellRun run = await Run($"type \"{Path.Combine(outside.Root, "secret.txt")}\"");

        Assert.Contains("secret", run.Output);
    }

    [Fact]
    public async Task AFolderLetInCanBeChangedForThatCommandOnly()
    {
        if (!OperatingSystem.IsWindows())
            return;
        string first = Path.Combine(outside.Root, "first.txt"), second = Path.Combine(outside.Root, "second.txt");

        await Run($"echo x> \"{first}\"", write: [outside.Root]);
        await Task.Delay(500);
        await Run($"echo x> \"{second}\"");

        Assert.True(File.Exists(first));
        Assert.False(File.Exists(second));
        Assert.False(File.Exists(Ledger) && File.ReadAllText(Ledger).Contains(outside.Root, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GitDotnetAndNulWork()
    {
        if (!OperatingSystem.IsWindows())
            return;

        ShellRun run = await Run("git init -q . && git status --short && dotnet --version && echo x>nul && echo nul-ok");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("?? inside.txt", run.Output);
        Assert.Contains("nul-ok", run.Output);
    }

    [Fact]
    public async Task ItRunsInCmdWithItsOwnTempAndSaysWhereItEnded()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Directory.CreateDirectory(Path.Combine(project.Root, "sub"));

        ShellRun run = await Run("echo x> \"%TEMP%\\t.txt\" && echo %TEMP% && cd sub");

        Assert.Equal(0, run.ExitCode);
        Assert.Contains(state.Root, run.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(Path.Combine(project.Root, "sub"), run.EndedIn, ignoreCase: true);
    }

    [Fact]
    public void EachProjectHasItsOwnBoxSid()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Assert.Equal(WriteLockSandbox.BoxSid("C:\\a"), WriteLockSandbox.BoxSid("c:\\A"));
        Assert.NotEqual(WriteLockSandbox.BoxSid("C:\\a"), WriteLockSandbox.BoxSid("C:\\b"));
    }
}

// The container box's command line and paths.
public sealed class ContainerArgumentsTests
{
    private static readonly string Project = OperatingSystem.IsWindows() ? "G:\\Home\\p" : "/home/u/p";
    private static readonly string Other = OperatingSystem.IsWindows() ? "D:\\data" : "/data";

    [Fact]
    public void PathsMapToTheContainerAndBack()
    {
        if (OperatingSystem.IsWindows()) {
            Assert.Equal("/g/Home/p", ContainerSandbox.InBox("G:\\Home\\p\\"));
            Assert.Equal("G:\\Home\\p", ContainerSandbox.FromBox("/g/Home/p"));
            Assert.Null(ContainerSandbox.FromBox("/root"));
        }
        else
            Assert.Equal("/home/u/p", ContainerSandbox.InBox("/home/u/p"));
    }

    [Fact]
    public void TheProjectIsMountedToChangeAndOtherFoldersAsAsked()
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        var rules = new SandboxRules(root, [root], [], Network: false);
        var box = new ContainerSandbox(rules, new ContainerBox("podman", "img:1"), "podman");

        var args = box.Arguments("n1", root, ["-c", "x"], ["/w"]);

        Assert.Equal(["run", "--rm", "--name", "n1"], args.Take(4));
        Assert.Contains("none", args);
        string inBox = ContainerSandbox.InBox(root);
        Assert.Contains($"{root}:{inBox}:rw", args);
        // Mounted once, to change: the project wins.
        Assert.DoesNotContain($"{root}:{inBox}:ro", args);
        Assert.Contains("/w:/tmp/hxt-file0:rw", args);
        Assert.Contains("HXT_WHERE=/tmp/hxt-file0", args);
        Assert.Equal(["img:1", "bash", "-c", "x"], args.TakeLast(4));
    }

    [Fact]
    public void WithTheNetworkThereIsNoNetworkFlag()
    {
        string root = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        var box = new ContainerSandbox(new SandboxRules(root, [], [], Network: true), new ContainerBox("podman", "i"), "podman");
        Assert.DoesNotContain("--network", box.Arguments("n", root, [], []));
    }

    [Fact]
    public void TheEngineIsFoundOnThePath()
    {
        string exe = OperatingSystem.IsWindows() ? "podman.exe" : "podman";
        string? Env(string name) => name == "PATH" ? string.Join(Path.PathSeparator, "a", "b") : null;
        Assert.Equal(Path.Combine("b", exe), ContainerSandbox.Find("podman", Env, p => p == Path.Combine("b", exe)));
        Assert.Null(ContainerSandbox.Find("podman", Env, _ => false));
    }

    [Fact]
    public void AProjectCanPickItsOwnBox()
    {
        var options = new PermissionOptions { SandboxImage = "base" };
        options.SandboxProjects[Project] = new ProjectSandbox { Kind = SandboxKind.Container, Image = "mine" };

        Assert.Equal((SandboxKind.Container, new ContainerBox("podman", "mine")), options.SandboxFor(Project + Path.DirectorySeparatorChar));
        Assert.Equal((options.SandboxKind, new ContainerBox("podman", "base")), options.SandboxFor(Other));
    }
}

// The real container box, where podman and the image are there.
public sealed class ContainerTests : IDisposable
{
    private const string Image = "mcr.microsoft.com/dotnet/sdk:10.0";
    private readonly TempWorkspace project = new TempWorkspace().With("inside.txt", "inside\n");
    private readonly TempWorkspace outside = new TempWorkspace().With("secret.txt", "secret\n");

    public void Dispose()
    {
        project.Dispose();
        outside.Dispose();
    }

    private static string? Engine()
    {
        if (ContainerSandbox.Find("podman") is not { } podman)
            return null;
        try {
            var check = new ProcessStartInfo(podman, ["image", "exists", Image]) { UseShellExecute = false, CreateNoWindow = true };
            using Process process = Process.Start(check)!;
            process.WaitForExit(30_000);
            return process.ExitCode == 0 ? podman : null;
        }
        catch (System.ComponentModel.Win32Exception) {
            return null;
        }
    }

    private Task<ShellRun> Run(string engine, string command, IReadOnlyList<string>? read = null, IReadOnlyList<string>? write = null) =>
        Shell.RunAsync(command, project.Root, sandbox: new ContainerSandbox(
            new SandboxRules(project.Root, read ?? [], write ?? [], Network: false), new ContainerBox("podman", Image), engine));

    [Fact]
    public async Task OnlyTheProjectIsThereAndItCanBeChanged()
    {
        if (Engine() is not { } engine)
            return;
        Directory.CreateDirectory(Path.Combine(project.Root, "sub"));
        string secret = ContainerSandbox.InBox(Path.Combine(outside.Root, "secret.txt"));

        ShellRun run = await Run(engine, $"cat inside.txt && echo made > made.txt && cat {secret}; cd sub");

        Assert.Contains("inside", run.Output);
        Assert.DoesNotContain("secret\n", run.Output);
        Assert.True(File.Exists(Path.Combine(project.Root, "made.txt")));
        Assert.Equal(Path.Combine(project.Root, "sub"), run.EndedIn, ignoreCase: OperatingSystem.IsWindows());
    }

    [Fact]
    public async Task AFolderLetInToReadIsThereReadOnly()
    {
        if (Engine() is not { } engine)
            return;
        string folder = ContainerSandbox.InBox(outside.Root);

        ShellRun run = await Run(engine, $"cat {folder}/secret.txt && echo x > {folder}/new.txt", read: [outside.Root]);

        Assert.Contains("secret", run.Output);
        Assert.False(File.Exists(Path.Combine(outside.Root, "new.txt")));
    }

    [Fact]
    public async Task AFolderLetInToChangeCanBeWritten()
    {
        if (Engine() is not { } engine)
            return;

        await Run(engine, $"echo x > {ContainerSandbox.InBox(outside.Root)}/new.txt", write: [outside.Root]);

        Assert.True(File.Exists(Path.Combine(outside.Root, "new.txt")));
    }
}

// The WSL box: bash in a WSL distro, in bubblewrap. Everything reads, only the project and the folders let in change.
public sealed class WslArgumentsTests
{
    private static readonly string Project = OperatingSystem.IsWindows() ? "G:\\Home\\p" : "/home/u/p";
    private static readonly string Other = OperatingSystem.IsWindows() ? "D:\\data" : "/data";
    private static readonly string Where = OperatingSystem.IsWindows() ? "C:\\t\\where.tmp" : "/t/where.tmp";

    private static IReadOnlyList<string> Args(bool network = true) =>
        new WslSandbox(new SandboxRules(Project, [], [Other], network), new WslBox("Ubuntu"))
            .Arguments("Ubuntu", "/home/u", Project, ["-c", "echo hi"], [Where]);

    private static int Find(IReadOnlyList<string> args, params string[] part)
    {
        for (int i = 0; i + part.Length <= args.Count; ++i)
            if (args.Skip(i).Take(part.Length).SequenceEqual(part))
                return i;
        return -1;
    }

    [Fact]
    public void WindowsPathsAreUnderMnt()
    {
        if (!OperatingSystem.IsWindows())
            return;
        Assert.Equal("/mnt/g/Home/p", WslSandbox.InWsl("G:\\Home\\p\\"));
        Assert.Equal("G:\\Home\\p", WslSandbox.FromWsl("/mnt/g/Home/p"));
        Assert.Null(WslSandbox.FromWsl("/home/u"));
    }

    [Fact]
    public void EverythingReadsOnlyTheProjectAndTheFoldersLetInChange()
    {
        var args = Args();
        Assert.Equal(["-d", "Ubuntu"], args.Take(2));
        int all = Find(args, "--ro-bind", "/", "/");
        Assert.True(all >= 0);
        Assert.True(Find(args, "--bind-try", WslSandbox.InWsl(Project), WslSandbox.InWsl(Project)) > all);
        Assert.True(Find(args, "--bind-try", WslSandbox.InWsl(Other), WslSandbox.InWsl(Other)) > all);
        Assert.True(Find(args, "--bind", WslSandbox.InWsl(Where), WslSandbox.InWsl(Where)) > all);
        Assert.True(Find(args, "--setenv", "HXT_WHERE", WslSandbox.InWsl(Where)) >= 0);
        // Caches (uv, pip...) are in the distro: they stay, and letting them in costs nothing.
        Assert.True(Find(args, "--bind", "/home/u/.cache", "/home/u/.cache") > all);
        Assert.Equal(["--chdir", WslSandbox.InWsl(Project), "--", "bash", "-c", "echo hi"], args.TakeLast(6));
    }

    // Windows programs would run outside the box: the way to them is shut.
    [Fact]
    public void WindowsProgramsCantBeStarted()
    {
        var args = Args();
        Assert.True(Find(args, "--tmpfs", "/run/WSL") > Find(args, "--ro-bind", "/", "/"));
        Assert.True(Find(args, "--unsetenv", "WSL_INTEROP") >= 0);
    }

    [Fact]
    public void TheNetworkIsCutOnlyWhenNotAllowed()
    {
        Assert.DoesNotContain("--unshare-net", Args());
        Assert.Contains("--unshare-net", Args(network: false));
    }

    // No distro set: the first one that isn't podman's or docker's own.
    [Theory]
    [InlineData("", new[] { "podman-machine-default", "Ubuntu", "Debian" }, "Ubuntu")]
    [InlineData("Debian", new[] { "Ubuntu", "Debian" }, "Debian")]
    [InlineData("", new[] { "podman-machine-default", "docker-desktop", "docker-desktop-data" }, null)]
    [InlineData("Arch", new[] { "Ubuntu" }, null)]
    public void TheDistroIsTheOneSetOrTheFirstOfTheUsers(string wanted, string[] installed, string? picked) =>
        Assert.Equal(picked, WslSandbox.Pick(installed, wanted));

    [Fact]
    public void OnWindowsWslIsTheDefaultBox()
    {
        var options = new PermissionOptions();
        Assert.Equal(OperatingSystem.IsWindows() ? SandboxKind.Wsl : SandboxKind.Native, options.SandboxKind);
        Assert.False(Sandboxes.HidesReads(SandboxKind.Wsl) && OperatingSystem.IsWindows());
    }
}

// The real WSL box, where WSL has a distro of the user's own with bubblewrap.
public sealed class WslTests : IDisposable
{
    private readonly TempWorkspace project = new TempWorkspace().With("inside.txt", "inside\n");
    private readonly TempWorkspace outside = new TempWorkspace().With("secret.txt", "secret\n");

    public void Dispose()
    {
        project.Dispose();
        outside.Dispose();
    }

    private WslSandbox? Box(IReadOnlyList<string>? write = null)
    {
        if (!OperatingSystem.IsWindows())
            return null;
        try {
            return Sandboxes.Create(new SandboxRules(project.Root, [], write ?? [], Network: true, Wsl: new WslBox(""))) as WslSandbox;
        }
        catch (HxTCode.Tools.ToolException) {
            return null;
        }
    }

    [Fact]
    public async Task ItRunsInLinuxInTheProject()
    {
        if (Box() is not { } box)
            return;

        ShellRun run = await Shell.RunAsync("cat inside.txt && uname -s && cd sub 2>/dev/null; mkdir -p sub && cd sub", project.Root, sandbox: box);

        Assert.Equal(0, run.ExitCode);
        Assert.Contains("inside", run.Output);
        Assert.Contains("Linux", run.Output);
        Assert.Equal(Path.Combine(project.Root, "sub"), run.EndedIn, ignoreCase: true);
    }

    [Fact]
    public async Task OutsideCanBeReadButNotChanged()
    {
        if (Box() is not { } box)
            return;
        string secret = WslSandbox.InWsl(Path.Combine(outside.Root, "secret.txt"));

        ShellRun run = await Shell.RunAsync($"cat '{secret}'; echo made > made.txt; echo x > '{secret}.new'", project.Root, sandbox: box);

        Assert.Contains("secret", run.Output);
        Assert.True(File.Exists(Path.Combine(project.Root, "made.txt")));
        Assert.False(File.Exists(Path.Combine(outside.Root, "secret.txt.new")));
    }

    [Fact]
    public async Task AFolderLetInCanBeChanged()
    {
        if (Box([outside.Root]) is not { } box)
            return;

        await Shell.RunAsync($"echo x > '{WslSandbox.InWsl(outside.Root)}/new.txt'", project.Root, sandbox: box);

        Assert.True(File.Exists(Path.Combine(outside.Root, "new.txt")));
    }

    // A Windows program would run outside the box: it doesn't start.
    [Fact]
    public async Task WindowsProgramsDontRun()
    {
        if (Box() is not { } box)
            return;
        string made = Path.Combine(outside.Root, "escaped.txt");

        ShellRun run = await Shell.RunAsync($"/mnt/c/Windows/System32/cmd.exe /c \"echo x> {made}\"; echo done", project.Root, sandbox: box);

        Assert.Contains("done", run.Output);
        Assert.False(File.Exists(made));
    }

    [Fact]
    public async Task TheCachesStayWritable()
    {
        if (Box() is not { } box)
            return;

        ShellRun run = await Shell.RunAsync("touch ~/.cache/hxtcode-test && rm ~/.cache/hxtcode-test && echo ok", project.Root, sandbox: box);

        Assert.Contains("ok", run.Output);
    }

    // Stopped (a timeout, Esc): what it runs in the distro is gone too.
    [Fact]
    public async Task StoppingItStopsItInTheDistro()
    {
        if (Box() is not { } box)
            return;
        string mark = "31." + Random.Shared.Next(100, 999);
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(3));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Shell.RunAsync($"sleep {mark}", project.Root, cancel: cancel.Token, sandbox: box));

        bool left = true;
        for (int i = 0; i < 20 && left; ++i) {
            await Task.Delay(500);
            ShellRun check = await Shell.RunAsync($"wsl.exe -d {box.Distro} -e sh -c \"pgrep -f 'slee[p] {mark}' || echo none\"", project.Root,
                shell: ShellProgram.Cmd);
            left = !check.Output.Contains("none");
        }
        Assert.False(left);
    }
}
