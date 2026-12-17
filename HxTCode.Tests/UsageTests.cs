using HxTCode.Connections;

namespace HxTCode.Tests;

public class UsageTextTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(999, "999")]
    [InlineData(1234, "1.2k")]
    [InlineData(12345, "12.3k")]
    [InlineData(131072, "131k")]
    [InlineData(2_500_000, "2.5M")]
    public void CountsAreShort(int count, string text) => Assert.Equal(text, UsageText.Count(count));

    [Fact]
    public void SpeedIsPrefillAndGeneration() =>
        Assert.Equal("[52 pp/270 tgs]", UsageText.Speed(new ChatStats(20, 7, 5, 52.4, 269.75)));

    // While it writes, the speed now (when the server says it); under the finished answer, the average.
    [Fact]
    public void TheLiveSpeedIsTheOneNow()
    {
        var stats = new ChatStats(20, 7, 5, 52.4, 20.2, OutputPerSecondNow: 27.4);
        Assert.Equal("[52 pp/27 tgs]", UsageText.Speed(stats, live: true));
        Assert.Equal("[52 pp/20 tgs]", UsageText.Speed(stats));
        Assert.Equal("[52 pp/20 tgs]", UsageText.Speed(stats with { OutputPerSecondNow = 0 }, live: true));
    }

    [Fact]
    public void ReadingThePromptSaysHowFar()
    {
        Assert.Equal("Reading the prompt 46% · 1.2k/2.6k, 800 cached · 950 tok/s",
            UsageText.Reading(new ChatStats(2600, 800, 0, 950.4, 0, new PromptRead(1200, 2600)), speed: true));
        Assert.Equal("Reading the prompt 46% · 1.2k/2.6k, 800 cached",
            UsageText.Reading(new ChatStats(2600, 800, 0, 950.4, 0, new PromptRead(1200, 2600)), speed: false));
        Assert.Equal("Reading the prompt 0% · 0/500",
            UsageText.Reading(new ChatStats(500, 0, 0, 0, 0, new PromptRead(0, 500)), speed: true));
    }

    [Fact]
    public void ContextIsUsedOverMax()
    {
        Assert.Equal("12.3k/131k", UsageText.Context(12345, 131072));
        Assert.Equal("12.3k", UsageText.Context(12345, null));
    }

    [Fact]
    public void ThePercentOfTheContextIsRoundedDownAndNeedsItsSize()
    {
        Assert.Equal(9, UsageText.Percent(12345, 131072));
        Assert.Equal(100, UsageText.Percent(200, 100));
        Assert.Null(UsageText.Percent(12345, null));
        Assert.Null(UsageText.Percent(12345, 0));
    }

    [Fact]
    public void TokensAreInOutCached() =>
        Assert.Equal("[1.2k in/30 out/1k cached]", UsageText.Tokens(new ChatUsage(1234, 30, 1000, 0)));
}

public class ChatSessionUsageTests
{
    [Fact]
    public async Task UsageAddsUpOverRequestsAndTheContextIsTheLastOne()
    {
        var session = new ChatSession();
        var seen = new List<ChatUsage>();
        session.UsageChanged += seen.Add;
        var first = new FakeConnection { Script = [[ChatChunk.Answer("a"), ChatChunk.Usage(new ChatStats(10, 0, 2))]] };

        await foreach (ChatChunk _ in session.SendAsync(first, "one")) { }
        await foreach (ChatChunk _ in session.SendAsync(new FakeConnection { Script = [[ChatChunk.Usage(new ChatStats(15, 12, 3))]] }, "two")) { }

        // "in" is what the server had to read: the second prompt was 12 of 15 tokens from cache.
        Assert.Equal(new ChatUsage(13, 5, 12, 18), session.Usage);
        Assert.Equal(session.Usage, seen[^1]);
    }

    [Fact]
    public async Task UsageShowsWhileTheAnswerRuns()
    {
        var session = new ChatSession();
        var seen = new List<ChatUsage>();
        session.UsageChanged += seen.Add;
        var connection = new FakeConnection { Script = [[ChatChunk.Usage(new ChatStats(10, 0, 1)), ChatChunk.Usage(new ChatStats(10, 0, 4, 50, 100))]] };

        await foreach (ChatChunk _ in session.SendAsync(connection, "one")) { }

        Assert.Equal(new ChatUsage(10, 4, 0, 14, new ChatStats(10, 0, 4, 50, 100)), seen[1]);
        Assert.Null(session.Usage.Live);
    }

    [Fact]
    public async Task StatsAreNotPartOfTheAnswer()
    {
        var session = new ChatSession();
        var connection = new FakeConnection { Script = [[ChatChunk.Thought("hm"), ChatChunk.Usage(new ChatStats(1, 0, 1)), ChatChunk.Answer("a")]] };

        var chunks = new List<ChatChunk>();
        await foreach (ChatChunk chunk in session.SendAsync(connection, "one"))
            chunks.Add(chunk);

        Assert.DoesNotContain(chunks, c => c.Kind == ChunkKind.Stats);
    }

    [Fact]
    public async Task AStoppedAnswerStillCounts()
    {
        var session = new ChatSession();
        using var cancel = new CancellationTokenSource();
        var connection = new FakeConnection { Script = [[ChatChunk.Answer("a"), ChatChunk.Usage(new ChatStats(10, 0, 2))]], HangAfter = true };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => {
            await foreach (ChatChunk chunk in session.SendAsync(connection, "one", cancel.Token))
                if (chunk.Kind == ChunkKind.Text)
                    cancel.CancelAfter(50);
        });

        Assert.Equal(new ChatUsage(10, 2, 0, 12), session.Usage);
    }
}

public sealed class UiOptionsTests : IDisposable
{
    private readonly TempWorkspace temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void EverythingShowsByDefault()
    {
        UiOptions ui = new Settings().Ui;

        Assert.True(ui.ShowSpeed && ui.ShowContext && ui.ShowTokens);
    }

    [Fact]
    public void OptionsAreSavedAndLoaded()
    {
        string path = Path.Combine(temp.Root, "settings.json");
        new Settings { Ui = new UiOptions { ShowContext = false, ShowTokens = false } }.Save(path);

        UiOptions ui = Settings.Load(path).Ui;

        Assert.False(ui.ShowContext);
        Assert.True(ui.ShowSpeed);
        Assert.False(ui.ShowTokens);
    }

    [Fact]
    public void EveryOptionHasAName()
    {
        var ui = new UiOptions();
        bool[] values = UiOptions.Names.Select((_, i) => ui.Get(i)).ToArray();
        for (int i = 0; i < UiOptions.Names.Length; ++i)
            ui.Set(i, false);

        Assert.Equal(3, UiOptions.Names.Length);
        Assert.All(values, Assert.True);
        Assert.False(ui.ShowSpeed || ui.ShowContext || ui.ShowTokens);
    }
}
