using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

// What the model hears when a command it started in the background ends.
public sealed class JobNewsTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly Jobs jobs = new();
    private readonly Monitors monitors = new((_, _) => { });
    private readonly ToolBox tools;
    private readonly List<Job> ended = [];

    public JobNewsTests()
    {
        tools = ToolBox.Coding(temp.Workspace, jobs: jobs, monitors: monitors);
        tools.ConfirmCommand = (_, _) => Task.FromResult(Approval.Once);
        jobs.Ended += job => {
            lock (ended)
                ended.Add(job);
        };
    }

    public void Dispose()
    {
        jobs.StopAll(TimeSpan.FromSeconds(5));
        temp.Dispose();
    }

    private Task<ToolResult> Run(string name, JsonObject arguments) =>
        tools.RunAsync(new ToolCall("c1", name, arguments.ToJsonString()));

    private async Task<Job> Ended(int id)
    {
        await TestCommands.Until(() => {
            lock (ended)
                return ended.Any(j => j.Id == id);
        });
        return jobs.Get(id)!;
    }

    [Fact]
    public async Task ACommandTheModelStartedTellsItHowItEnded()
    {
        await Run("run_command", new() { ["command"] = "echo one&& echo two", ["background"] = true });
        Job job = await Ended(1);

        string? news = JobNews.For(job, watched: false);

        Assert.NotNull(news);
        Assert.StartsWith("[job 1 ended]", news);
        Assert.Contains("ended with exit code 0", news);
        Assert.Contains("two", news);
        Assert.Contains("command_output (id 1)", news);
    }

    [Fact]
    public async Task OnlyTheLastLinesGo()
    {
        await Run("run_command", new() { ["command"] = TestCommands.Cmd ? "for /l %i in (1,1,30) do @echo line %i" : "seq 1 30 | sed 's/^/line /'",
            ["background"] = true });
        Job job = await Ended(1);

        string news = JobNews.For(job, watched: false)!;

        Assert.Contains("line 30", news);
        Assert.DoesNotContain("line 20\n", news);
    }

    [Fact]
    public async Task TheUsersBackgroundCommandIsToldAsTheirs()
    {
        jobs.Start("echo mine", temp.Root, started => started.ByUser = true);
        Job job = await Ended(1);

        string? news = JobNews.For(job, watched: false);

        Assert.NotNull(news);
        Assert.StartsWith("[job 1 ended] The user's background command, job 1 ($ echo mine) ended with exit code 0", news);
        Assert.Contains("mine", news);
    }

    [Fact]
    public async Task AJobNobodyAskedAboutIsNotTold()
    {
        jobs.Start("echo mine", temp.Root);
        Job job = await Ended(1);

        Assert.Null(JobNews.For(job, watched: false));
    }

    [Fact]
    public async Task AJobTheModelStoppedIsNotTold()
    {
        await Run("run_command", new() { ["command"] = TestCommands.Slow, ["background"] = true });

        await Run("stop_command", new() { ["id"] = 1 });
        Job job = await Ended(1);

        Assert.Null(JobNews.For(job, watched: false));
    }

    [Fact]
    public async Task AJobTheUserStoppedIsTold()
    {
        await Run("run_command", new() { ["command"] = TestCommands.Slow, ["background"] = true });

        jobs.Get(1)!.Stop();
        Job job = await Ended(1);

        Assert.Contains("stopped by the user", JobNews.For(job, watched: false));
    }

    [Fact]
    public async Task AWatchedJobIsLeftToItsMonitor()
    {
        await Run("run_command", new() { ["command"] = "echo hi", ["background"] = true });
        Job job = await Ended(1);

        Assert.Null(JobNews.For(job, watched: true));
    }

    // Jobs.Ended comes before the monitor hears of the end, so it still counts as watching.
    [Fact]
    public async Task AMonitorStillWatchesWhenTheJobsEndIsHeard()
    {
        bool? watched = null;
        jobs.Ended += job => watched = monitors.Watching(job);

        await Run("monitor", new() { ["command"] = "echo hi" });
        await Ended(1);

        Assert.True(watched);
        Assert.False(monitors.Watching(jobs.Get(1)!));
    }
}

public sealed class JobStartNoteTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly Jobs jobs = new();

    public void Dispose()
    {
        jobs.StopAll(TimeSpan.FromSeconds(5));
        temp.Dispose();
    }

    [Fact]
    public void AStartedJobIsNotedWithHowToReadIt()
    {
        Job job = jobs.Start(TestCommands.Slow, temp.Root, started => started.ByUser = true);

        string note = JobNews.Started(job, moved: false);

        Assert.StartsWith($"[job {job.Id} started] The user started job {job.Id} in the background: $ {TestCommands.Slow}", note);
        Assert.Contains($"command_output (id {job.Id})", note);
        Assert.DoesNotContain("so far", note);
    }

    [Fact]
    public async Task AMovedJobIsNotedWithWhatItSaidSoFar()
    {
        jobs.RunHere(TestCommands.Ticks(8), temp.Root, _ => { }, moved => moved.ByUser = true);
        await Task.Delay(1500);
        Job job = Assert.Single(jobs.MoveToBackground());

        string note = JobNews.Started(job, moved: true);

        Assert.StartsWith($"[job {job.Id} started] The user moved a command to the background as job {job.Id}", note);
        Assert.Contains("tick 1", note);
    }

    [Fact]
    public async Task TheNoteWaitsForTheNextPromptWithoutStartingATurn()
    {
        var session = new ChatSession();
        var added = new List<SessionEntry>();
        session.Added += added.Add;

        session.AddNote("[job 1 started] note");

        Assert.False(session.HasEvents);
        Assert.True(Assert.Single(added).Event);
        var connection = new FakeConnection("ok");
        await foreach (ChatChunk _ in session.SendAsync(connection, "how is it?")) { }
        ChatMessage sent = Assert.Single(connection.Calls[0]);
        Assert.StartsWith("[job 1 started] note", sent.Content);
        Assert.EndsWith("how is it?", sent.Content);
    }
}
