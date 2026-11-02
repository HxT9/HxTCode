using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

internal static class TestCommands
{
    public static readonly bool Windows = OperatingSystem.IsWindows();
    // Runs until stopped (a minute at most).
    public static string Slow => Windows ? "ping -n 60 127.0.0.1 >nul" : "sleep 60";
    // Says "tick n" every half second or so, `count` times.
    public static string Ticks(int count) => Windows
        ? $"for /l %i in (1,1,{count}) do @(echo tick %i & ping -n 2 127.0.0.1 >nul)"
        : $"for i in $(seq 1 {count}); do echo tick $i; sleep 0.5; done";

    public static async Task Until(Func<bool> condition, int seconds = 10)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition()) {
            if (DateTime.UtcNow > until)
                throw new TimeoutException("waited too long");
            await Task.Delay(20);
        }
    }
}

public class ShellBackgroundTests
{
    [Theory]
    [InlineData("npm run dev &", "npm run dev")]
    [InlineData("  serve  & ", "serve")]
    public void OneAmpersandAtTheEndRunsInTheBackground(string command, string background) =>
        Assert.Equal(background, Shell.Background(command));

    [Theory]
    [InlineData("a && b")]
    [InlineData("a &&")]
    [InlineData("echo ^&")]
    [InlineData("&")]
    [InlineData("a & b")]
    public void AnythingElseDoesNot(string command) =>
        Assert.Null(Shell.Background(command));

    [Fact]
    public void JobsIsACommand() =>
        Assert.Equal(Command.Jobs, HxTCode.Commands.Parse("/jobs"));
}

public sealed class JobsTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly Jobs jobs;

    public JobsTests() => jobs = new Jobs(Path.Combine(temp.Root, "logs"));

    public void Dispose()
    {
        jobs.StopAll(TimeSpan.FromSeconds(5));
        temp.Dispose();
    }

    [Fact]
    public async Task AJobRunsWhileTheCallerGoesOn()
    {
        int changed = 0;
        jobs.Changed += () => Interlocked.Increment(ref changed);

        Job job = jobs.Start("echo hi", temp.Root);
        await job.Done;

        Assert.Equal(1, job.Id);
        Assert.False(job.Running);
        Assert.Equal(0, job.ExitCode);
        Assert.Contains("hi", job.Read().Text);
        Assert.Equal("ended with exit code 0", job.State);
        Assert.Equal(2, changed);
        Assert.Equal(0, jobs.Running);
    }

    [Fact]
    public async Task ItsOutputIsLogged()
    {
        Job job = jobs.Start("echo logged", temp.Root);
        await job.Done;

        Assert.NotNull(job.LogPath);
        Assert.Contains("logged", File.ReadAllText(job.LogPath));
    }

    [Fact]
    public async Task NewOnlyGivesWhatCameSinceTheLastRead()
    {
        Job job = jobs.Start(TestCommands.Ticks(3), temp.Root);
        await TestCommands.Until(() => job.Read().Text.Contains("tick 1"));
        job.Read(newOnly: true);

        await job.Done;
        string later = job.Read(newOnly: true).Text;

        Assert.DoesNotContain("tick 1", later);
        Assert.Contains("tick 3", later);
        Assert.Equal("", job.Read(newOnly: true).Text);
    }

    [Fact]
    public async Task StoppingKillsIt()
    {
        Job job = jobs.Start(TestCommands.Slow, temp.Root);
        Assert.True(job.Running);
        Assert.Equal(1, jobs.Running);

        job.Stop();
        await job.Done.WaitAsync(TimeSpan.FromSeconds(10));

        Assert.True(job.Stopped);
        Assert.Equal("stopped", job.State);
        Assert.Equal(0, jobs.Running);
    }

    [Fact]
    public void StopAllStopsEveryOne()
    {
        Job a = jobs.Start(TestCommands.Slow, temp.Root);
        Job b = jobs.Start(TestCommands.Slow, temp.Root);

        jobs.StopAll(TimeSpan.FromSeconds(10));

        Assert.False(a.Running);
        Assert.False(b.Running);
    }

    [Fact]
    public async Task OnlyTheLastOutputIsKeptInMemory()
    {
        var small = new Jobs(null, keep: 1000);
        Job job = small.Start(Windows ? "for /l %i in (1,1,500) do @echo line %i" : "seq 1 500 | sed 's/^/line /'", temp.Root);
        await job.Done;

        var (text, lost) = job.Read();

        Assert.True(lost > 0);
        Assert.True(text.Length <= 1250);
        Assert.Contains("line 500", text);
        Assert.DoesNotContain("line 1\n", text.Replace("\r", ""));
    }

    [Fact]
    public async Task AFolderThatIsGoneEndsIt()
    {
        Job job = jobs.Start("echo hi", Path.Combine(temp.Root, "nope"));
        await job.Done;

        Assert.Equal(-1, job.ExitCode);
        Assert.Contains("Couldn't run it", job.Read().Text);
    }

    [Fact]
    public async Task TheTailIsTheLastLines()
    {
        Job job = jobs.Start(Windows ? "for /l %i in (1,1,30) do @echo line %i" : "seq 1 30 | sed 's/^/line /'", temp.Root);
        await job.Done;

        Assert.Equal(["line 28", "line 29", "line 30"], job.Tail(3).Select(l => l.TrimEnd()));
    }

    [Fact]
    public void OldLogsGo()
    {
        string folder = Path.Combine(temp.Root, "old");
        Directory.CreateDirectory(folder);
        string old = Path.Combine(folder, "a.log"), fresh = Path.Combine(folder, "b.log");
        File.WriteAllText(old, "x");
        File.WriteAllText(fresh, "y");
        File.SetLastWriteTime(old, DateTime.Now.AddDays(-8));

        Jobs.CleanLogs(folder, DateTime.Now);

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(fresh));
    }

    private static bool Windows => TestCommands.Windows;
}

// Background commands through the toolbox: started with the user's OK, read and stopped by id.
public sealed class JobToolsTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly Jobs jobs = new();
    private readonly ToolBox tools;
    private int asked;
    private readonly List<CommandAsk> asks = [];

    public JobToolsTests()
    {
        tools = ToolBox.Coding(temp.Workspace, jobs: jobs);
        tools.ConfirmCommand = (ask, _) => {
            ++asked;
            lock (asks)
                asks.Add(ask);
            return Task.FromResult(Approval.Once);
        };
    }

    public void Dispose()
    {
        jobs.StopAll(TimeSpan.FromSeconds(5));
        temp.Dispose();
    }

    private Task<ToolResult> Run(string name, JsonObject arguments) =>
        tools.RunAsync(new ToolCall("c1", name, arguments.ToJsonString()));

    [Fact]
    public void TheJobToolsComeWithJobs()
    {
        Assert.Contains("command_output", tools.Specs.Select(s => s.Name));
        Assert.Contains("stop_command", tools.Specs.Select(s => s.Name));
        Assert.DoesNotContain("command_output", ToolBox.Coding(temp.Workspace).Specs.Select(s => s.Name));
    }

    [Fact]
    public async Task ABackgroundCommandIsAskedAboutAndReturnsAtOnce()
    {
        var started = DateTime.UtcNow;

        ToolResult result = await Run("run_command", new() { ["command"] = TestCommands.Slow, ["background"] = true });

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
        Assert.Equal(1, asked);
        Assert.True(Assert.Single(asks).Background);
        Assert.True(result.Ok);
        Assert.Contains("job 1", result.Text);
        Assert.True(jobs.Get(1)!.Running);
        Assert.Equal("Start " + TestCommands.Slow, tools.Title(new ToolCall("c1", "run_command",
            new JsonObject { ["command"] = TestCommands.Slow, ["background"] = true }.ToJsonString())));
    }

    [Fact]
    public async Task ItsOutputSaysWhetherItStillRuns()
    {
        await Run("run_command", new() { ["command"] = TestCommands.Ticks(2), ["background"] = true });
        Job job = jobs.Get(1)!;
        await TestCommands.Until(() => job.Read().Text.Contains("tick 1"));

        ToolResult running = await Run("command_output", new() { ["id"] = 1 });
        await job.Done;
        ToolResult ended = await Run("command_output", new() { ["id"] = "1", ["new_only"] = true });

        Assert.Contains("is running for", running.Text);
        Assert.Contains("tick 1", running.Text);
        Assert.StartsWith("running", running.Summary);
        Assert.Contains("ended with exit code 0", ended.Text);
        Assert.DoesNotContain("tick 1", ended.Text);
        Assert.Contains("tick 2", ended.Text);
    }

    [Fact]
    public async Task StopCommandStopsIt()
    {
        await Run("run_command", new() { ["command"] = TestCommands.Slow, ["background"] = true });

        ToolResult result = await Run("stop_command", new() { ["id"] = 1 });
        ToolResult again = await Run("stop_command", new() { ["id"] = 1 });

        Assert.True(result.Ok);
        Assert.Equal("Stopped job 1.", result.Text);
        Assert.False(jobs.Get(1)!.Running);
        Assert.Equal("Job 1 already stopped.", again.Text);
    }

    [Fact]
    public async Task AnUnknownJobIsAnError()
    {
        ToolResult result = await Run("command_output", new() { ["id"] = 7 });

        Assert.False(result.Ok);
        Assert.Contains("There is no job 7", result.Text);
    }

    [Fact]
    public async Task WithoutJobsThereIsNoBackground()
    {
        var plain = ToolBox.Coding(temp.Workspace);
        plain.ConfirmCommand = (_, _) => Task.FromResult(Approval.Once);

        ToolResult result = await plain.RunAsync(new ToolCall("c1", "run_command",
            new JsonObject { ["command"] = "echo hi", ["background"] = true }.ToJsonString()));

        Assert.False(result.Ok);
        Assert.Contains("background", result.Text);
    }

    [Fact]
    public async Task AModelStartsReadsAndStopsAServerInOneTurn()
    {
        var session = new ChatSession(tools);
        var start = new ToolCall("c1", "run_command", new JsonObject { ["command"] = TestCommands.Ticks(30), ["background"] = true }.ToJsonString());
        var read = new ToolCall("c2", "command_output", "{\"id\":1}");
        var stop = new ToolCall("c3", "stop_command", "{\"id\":1}");
        var connection = new FakeConnection {
            Script = [[ChatChunk.ToolUse(start)], [ChatChunk.ToolUse(read)], [ChatChunk.ToolUse(stop)], [ChatChunk.Answer("Done.")]],
        };

        await foreach (ChatChunk _ in session.SendAsync(connection, "start it")) { }

        var results = session.Messages.Where(m => m.Role == ChatRole.Tool).Select(m => m.Content).ToList();
        Assert.Contains("Started job 1", results[0]);
        Assert.Contains("Job 1", results[1]);
        Assert.Equal("Stopped job 1.", results[2]);
        Assert.False(jobs.Get(1)!.Running);
    }
}
