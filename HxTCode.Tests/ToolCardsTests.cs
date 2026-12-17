using HxTCode.Connections;
using HxTCode.Ui;

namespace HxTCode.Tests;

// How tool cards look in the chat: reads in a row share one, changes show their diff, commands their time.
public class ToolCardsTests
{
    [Fact]
    public void ReadsAndSearchesInARowShareOneTitle()
    {
        Assert.True(ToolCards.Groups("read_file"));
        Assert.True(ToolCards.Groups("grep"));
        Assert.True(ToolCards.Groups("glob"));
        Assert.False(ToolCards.Groups("edit_file"));
        Assert.False(ToolCards.Groups("run_command"));

        Assert.Equal("Read 1 file", ToolCards.GroupTitle(["read_file"]));
        Assert.Equal("Searched for 1 pattern, read 2 files", ToolCards.GroupTitle(["read_file", "grep", "read_file"]));
        Assert.Equal("Searched for 2 patterns", ToolCards.GroupTitle(["glob", "grep"]));
    }

    [Fact]
    public void AChangeShowsItsDiffWithoutTheHeader()
    {
        const string result = "Changed src/a.cs:\n@@ line 3\n  same\n- old\n+ new\n";

        Assert.Equal([("  ⋯", '@'), ("3   same", ' '), ("4 - old", '-'), ("4 + new", '+')], ToolCards.Diff(result, 10));
    }

    // Each line its number: kept and added ones the new text's, removed ones the old text's.
    [Fact]
    public void DiffLinesHaveTheirNumbers()
    {
        const string result = "Changed a.cs:\n@@ line 9\n  a\n+ b\n+ c\n  d\n@@ line 20\n- e\n- f\n+ g\n  h\n";

        Assert.Equal([
            ("   ⋯", '@'), (" 9   a", ' '), ("10 + b", '+'), ("11 + c", '+'), ("12   d", ' '),
            ("   ⋯", '@'), ("18 - e", '-'), ("19 - f", '-'), ("20 + g", '+'), ("21   h", ' '),
        ], ToolCards.Diff(result, 50));
    }

    [Fact]
    public void ALongDiffIsCutWithHowManyMore()
    {
        string result = "Changed a.txt:\n@@ line 1\n" + string.Concat(Enumerable.Range(1, 12).Select(i => $"+ line {i}\n"));

        var lines = ToolCards.Diff(result, 10);

        Assert.Equal(11, lines.Count);
        Assert.Equal(("9 + line 9", '+'), lines[9]);
        Assert.Equal(("… +3 lines", '…'), lines[10]);
    }

    [Fact]
    public void WritesShowFewerLinesThanEdits()
    {
        Assert.True(ToolCards.DiffRows("write_file") < ToolCards.DiffRows("edit_file"));
        Assert.True(ToolCards.ShowsDiff("edit_file"));
        Assert.True(ToolCards.ShowsDiff("write_file"));
        Assert.False(ToolCards.ShowsDiff("delete_file"));
    }

    [Fact]
    public void ARunningCommandShowsItsTimeAndTimeout()
    {
        Assert.Equal("Run dotnet test · 4s · timeout 10m", ToolCards.Running("Run dotnet test", TimeSpan.FromSeconds(4.6), TimeSpan.FromMinutes(10), 0));
        Assert.Equal("Run x · 75s · timeout 1m 30s · 3 lines", ToolCards.Running("Run x", TimeSpan.FromSeconds(75), TimeSpan.FromSeconds(90), 3));
        Assert.Equal("Run x · 0s · timeout 45s", ToolCards.Running("Run x", TimeSpan.Zero, TimeSpan.FromSeconds(45), 0));
    }

    // Not started yet (the user, the judge or other tools come first): no clock, its timeout hasn't begun.
    [Fact]
    public void ACommandNotStartedYetIsWaiting() =>
        Assert.Equal("Run x · waiting · timeout 45s", ToolCards.Running("Run x", null, TimeSpan.FromSeconds(45), 0));

    [Fact]
    public void TheTimeoutIsTheCommandsOwnOrTheDefault()
    {
        Assert.Equal(TimeSpan.FromSeconds(30), ToolCards.Timeout(new ToolCall("c", "run_command", "{\"command\":\"x\",\"timeout\":30}")));
        Assert.Equal(Tools.CommandTool.DefaultTimeout, ToolCards.Timeout(new ToolCall("c", "run_command", "{\"command\":\"x\"}")));
        Assert.Equal(Tools.CommandTool.MaxTimeout, ToolCards.Timeout(new ToolCall("c", "run_command", "{\"command\":\"x\",\"timeout\":99999}")));
        Assert.Equal(Tools.CommandTool.DefaultTimeout, ToolCards.Timeout(new ToolCall("c", "run_command", "not json")));
    }

    [Fact]
    public void TheRequestShowsANameAndValueALine()
    {
        Assert.Equal(["query: cats ⏎ dogs", "limit: 5", "tags: [\"a\",\"b\"]"],
            ToolCards.Request("{\"query\":\"cats\\ndogs\",\"limit\":5,\"tags\":[\"a\",\"b\"]}"));
        Assert.Empty(ToolCards.Request("{}"));
        Assert.Empty(ToolCards.Request(""));
        Assert.Equal(["not json"], ToolCards.Request("not json"));
    }

    [Fact]
    public void ALongRequestIsCut()
    {
        string many = "{" + string.Join(",", Enumerable.Range(1, 10).Select(i => $"\"k{i}\":{i}")) + "}";
        var lines = ToolCards.Request(many, rows: 3);
        Assert.Equal(["k1: 1", "k2: 2", "k3: 3", "… +7 more"], lines);

        string wide = ToolCards.Request("{\"text\":\"" + new string('x', 500) + "\"}", width: 20).Single();
        Assert.Equal("text: " + new string('x', 13) + "…", wide);
    }

    // "Read 2 files (App.cs, Ui.cs)": a group's line says what it looked at, the verbs dropped.
    [Fact]
    public void AGroupSaysWhatItLookedAt()
    {
        Assert.Equal(" (App.cs, src/Ui.cs)", ToolCards.Targets(["Read App.cs", "Read src/Ui.cs"]));
        Assert.Equal(" (\"todo\" in src)", ToolCards.Targets(["Grep \"todo\" in src"]));
        Assert.Equal("", ToolCards.Targets([]));
    }
}
