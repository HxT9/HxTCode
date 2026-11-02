namespace HxTCode.Tests;

// What the bar above the model shows: one way into the jobs, one into the monitors.
public sealed class BackgroundItemsTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly Jobs jobs = new();
    private readonly Monitors monitors = new((_, _) => { });

    public void Dispose()
    {
        jobs.StopAll(TimeSpan.FromSeconds(5));
        temp.Dispose();
    }

    [Fact]
    public void NothingRunningShowsNothing() => Assert.Empty(BackgroundItems.Of(jobs, monitors));

    [Fact]
    public void RunningJobsAreOneEntry()
    {
        jobs.Start(TestCommands.Slow, temp.Root);
        jobs.Start(TestCommands.Slow, temp.Root);

        var item = Assert.Single(BackgroundItems.Of(jobs, monitors));

        Assert.Equal("● 2 jobs running", item.Label);
        Assert.Equal(BackgroundKind.Jobs, item.Kind);
    }

    [Fact]
    public async Task AnEndedJobLeavesTheBar()
    {
        Job job = jobs.Start("echo hi", temp.Root);
        await job.Done;

        Assert.Empty(BackgroundItems.Of(jobs, monitors));
    }

    [Fact]
    public void ActiveMonitorsAreTheirOwnEntry()
    {
        Job job = jobs.Start(TestCommands.Slow, temp.Root);
        monitors.Watch(job, "error");

        var items = BackgroundItems.Of(jobs, monitors);

        Assert.Equal(["● 1 job running", "◉ 1 monitor"], items.Select(i => i.Label));
        Assert.Equal(BackgroundKind.Monitors, items[1].Kind);
    }
}
