using System.Text;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

// Ctrl+B: a command running in the foreground goes on as a background job.
public sealed class MoveToBackgroundTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly Jobs jobs;

    public MoveToBackgroundTests() => jobs = new Jobs(Path.Combine(temp.Root, "logs"));

    public void Dispose()
    {
        jobs.StopAll(TimeSpan.FromSeconds(5));
        temp.Dispose();
    }

    [Fact]
    public async Task AMovedCommandGoesOnAsAJob()
    {
        var here = new StringBuilder();
        ForegroundRun run = jobs.RunHere(TestCommands.Ticks(8), temp.Root, piece => {
            lock (here)
                here.Append(piece);
        });
        await TestCommands.Until(() => {
            lock (here)
                return here.ToString().Contains("tick 1");
        });

        Job job = Assert.Single(jobs.MoveToBackground());

        Assert.Same(job, await run.Moved);
        Assert.True(job.Running);
        await TestCommands.Until(() => job.Read().Text.Contains("tick 3"));
        // What it said before the move is in the job too; what came after isn't shown here.
        Assert.Contains("tick 1", job.Read().Text);
        lock (here)
            Assert.DoesNotContain("tick 3", here.ToString());
        Assert.Empty(jobs.MoveToBackground());

        job.Stop();
        await job.Done;
        Assert.True(job.Stopped);
    }

    [Fact]
    public async Task AMovedCommandIsSetUpBeforeItRuns()
    {
        jobs.RunHere(TestCommands.Slow, temp.Root, _ => { }, moved => moved.ByUser = true);
        await Task.Delay(300);

        Job job = Assert.Single(jobs.MoveToBackground());

        Assert.True(job.ByUser);
        // Its time counts from when it started, not from the move.
        Assert.True(DateTime.Now - job.Started >= TimeSpan.FromMilliseconds(250));
    }

    [Fact]
    public void NothingRunningMeansNothingToMove() =>
        Assert.Empty(jobs.MoveToBackground());

    [Fact]
    public async Task AFinishedCommandStaysWhereItWas()
    {
        ForegroundRun run = jobs.RunHere("echo hi", temp.Root, _ => { });
        ShellRun done = await run.Done;

        Assert.Equal(0, done.ExitCode);
        Assert.Empty(jobs.MoveToBackground());
        Assert.Empty(jobs.All);
    }

    [Fact]
    public async Task StoppingBeforeTheMoveStopsIt()
    {
        ForegroundRun run = jobs.RunHere(TestCommands.Slow, temp.Root, _ => { });

        run.Stop();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run.Done);
        Assert.Empty(jobs.MoveToBackground());
    }

    [Fact]
    public async Task StoppingAfterTheMoveLeavesTheJobRunning()
    {
        ForegroundRun run = jobs.RunHere(TestCommands.Slow, temp.Root, _ => { });
        await Task.Delay(300);
        Job job = Assert.Single(jobs.MoveToBackground());

        run.Stop();
        await Task.Delay(500);

        Assert.True(job.Running);
    }

    [Fact]
    public async Task TheModelHearsItsCommandMovedAndTheTimeoutNoLongerStopsIt()
    {
        var tools = ToolBox.Coding(temp.Workspace, jobs: jobs);
        tools.ConfirmCommand = (_, _) => Task.FromResult(Approval.Once);
        var arguments = new JsonObject { ["command"] = TestCommands.Ticks(8), ["timeout"] = 2 };
        Task<ToolResult> running = tools.RunAsync(new ToolCall("c1", "run_command", arguments.ToJsonString()));
        Job? job = null;
        await TestCommands.Until(() => (job = jobs.MoveToBackground().FirstOrDefault()) != null);

        ToolResult result = await running;

        Assert.True(result.Ok);
        Assert.Contains($"moved it to the background: it goes on as job {job!.Id}", result.Text);
        Assert.Contains("command_output", result.Text);
        Assert.True(job.ForModel);
        await Task.Delay(2500);
        Assert.True(job.Running);
    }
}
