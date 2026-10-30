using System.Text;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

public class LineDiffTests
{
    [Fact]
    public void OnlyTheChangeAndAFewLinesAroundIt()
    {
        string before = string.Join('\n', Enumerable.Range(1, 20).Select(i => $"line {i}")) + '\n';
        string after = before.Replace("line 10\n", "line ten\n");

        string diff = LineDiff.Of(before, after);

        Assert.Equal("@@ line 8\n  line 8\n  line 9\n- line 10\n+ line ten\n  line 11\n  line 12\n", diff);
    }

    [Fact]
    public void ANewFileIsAllAdded() =>
        Assert.Equal("@@ line 1\n+ a\n+ b\n", LineDiff.Of("", "a\nb\n"));

    [Fact]
    public void CarriageReturnsDontCount() =>
        Assert.Equal("", LineDiff.Of("a\r\nb\r\n", "a\nb\n"));

    [Fact]
    public void AHugeDiffIsCut()
    {
        string after = string.Concat(Enumerable.Range(0, 1000).Select(i => $"{i}\n"));

        string diff = LineDiff.Of("", after);

        Assert.True(diff.Split('\n').Length < LineDiff.MaxLines + 5);
        Assert.Contains("more lines", diff);
    }

    [Fact]
    public void CountsWhatWasAddedAndRemoved() =>
        Assert.Equal("+2 -1", LineDiff.Summary(LineDiff.Of("a\nb\n", "a\nc\nd\n")));
}

public sealed class WriteToolsTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().With("a.txt", "one\ntwo\nthree\n");
    private readonly ToolBox tools;
    private readonly List<Change> asked = [];
    private Approval answer = Approval.Once;

    public WriteToolsTests()
    {
        tools = ToolBox.Coding(temp.Workspace);
        tools.Confirm = (change, _) => {
            asked.Add(change);
            return Task.FromResult(answer);
        };
    }

    public void Dispose() => temp.Dispose();

    private string A => Path.Combine(temp.Root, "a.txt");

    private Task<ToolResult> Edit(string path, string oldText, string newText, bool all = false) =>
        tools.RunAsync(new ToolCall("c1", "edit_file", new JsonObject {
            ["path"] = path, ["old_text"] = oldText, ["new_text"] = newText, ["replace_all"] = all,
        }.ToJsonString()));

    private Task<ToolResult> Delete(string path) =>
        tools.RunAsync(new ToolCall("c1", "delete_file", new JsonObject { ["path"] = path }.ToJsonString()));

    private Task<ToolResult> Write(string path, string content) =>
        tools.RunAsync(new ToolCall("c1", "write_file", new JsonObject { ["path"] = path, ["content"] = content }.ToJsonString()));

    [Fact]
    public async Task AnEditIsShownThenMade()
    {
        ToolResult result = await Edit("a.txt", "two", "2");

        Assert.True(result.Ok, result.Text);
        Assert.Equal("one\n2\nthree\n", File.ReadAllText(A));
        Change change = Assert.Single(asked);
        Assert.Equal("a.txt", change.Path);
        Assert.Contains("- two\n+ 2\n", change.Diff);
        Assert.Equal("+1 -1", result.Summary);
    }

    [Fact]
    public async Task ADeniedEditLeavesTheFileAlone()
    {
        answer = Approval.Deny;

        ToolResult result = await Edit("a.txt", "two", "2");

        Assert.False(result.Ok);
        Assert.Contains("did not allow", result.Text);
        Assert.Equal("one\ntwo\nthree\n", File.ReadAllText(A));
    }

    [Fact]
    public async Task AllowingAllStopsAsking()
    {
        answer = Approval.Always;

        await Edit("a.txt", "one", "1");
        await Edit("a.txt", "two", "2");

        Assert.Single(asked);
        Assert.Equal("1\n2\nthree\n", File.ReadAllText(A));
    }

    [Fact]
    public async Task WithNobodyToAskNothingChanges()
    {
        var silent = ToolBox.Coding(temp.Workspace);

        ToolResult result = await silent.RunAsync(new ToolCall("c1", "write_file", "{\"path\":\"b.txt\",\"content\":\"x\"}"));

        Assert.False(result.Ok);
        Assert.False(File.Exists(Path.Combine(temp.Root, "b.txt")));
    }

    [Theory]
    [InlineData("missing", "not found")]
    [InlineData("o", "2 times")]
    [InlineData("two", "nothing to change", "two")]
    public async Task ABadEditIsExplainedWithoutAsking(string oldText, string why, string newText = "x")
    {
        ToolResult result = await Edit("a.txt", oldText, newText);

        Assert.False(result.Ok);
        Assert.Contains(why, result.Text);
        Assert.Empty(asked);
    }

    [Fact]
    public async Task ReplaceAllChangesEveryOne()
    {
        await Edit("a.txt", "o", "0", all: true);

        Assert.Equal("0ne\ntw0\nthree\n", File.ReadAllText(A));
    }

    [Fact]
    public async Task WindowsLineEndingsAndTheBomStay()
    {
        byte[] bom = [0xEF, 0xBB, 0xBF];
        File.WriteAllBytes(A, [.. bom, .. Encoding.UTF8.GetBytes("one\r\ntwo\r\nthree\r\n")]);

        ToolResult result = await Edit("a.txt", "one\ntwo", "one\nzwei");

        Assert.True(result.Ok, result.Text);
        Assert.Equal([.. bom, .. Encoding.UTF8.GetBytes("one\r\nzwei\r\nthree\r\n")], File.ReadAllBytes(A));
    }

    [Fact]
    public async Task AFileChangedWhileAskingIsNotOverwritten()
    {
        tools.Confirm = (_, _) => {
            File.WriteAllText(A, "someone else\n");
            return Task.FromResult(Approval.Once);
        };

        ToolResult result = await Edit("a.txt", "two", "2");

        Assert.False(result.Ok);
        Assert.Contains("changed", result.Text);
        Assert.Equal("someone else\n", File.ReadAllText(A));
    }

    [Fact]
    public async Task WriteMakesTheFileAndItsFolders()
    {
        ToolResult result = await Write("src/new/b.cs", "class B {}\n");

        Assert.True(result.Ok, result.Text);
        Assert.Equal("class B {}\n", File.ReadAllText(Path.Combine(temp.Root, "src", "new", "b.cs")));
        Assert.Contains("+ class B {}", Assert.Single(asked).Diff);
    }

    [Fact]
    public async Task WriteOverAFileShowsWhatChanges()
    {
        await Write("a.txt", "one\nTWO\nthree\n");

        Assert.Contains("- two\n+ TWO\n", Assert.Single(asked).Diff);
        Assert.Equal("one\nTWO\nthree\n", File.ReadAllText(A));
    }

    [Fact]
    public async Task AChangeOutsideTheProjectNamesItsFolder()
    {
        using var other = new TempWorkspace();
        string file = Path.Combine(other.Root, "new", "x.txt");

        ToolResult result = await Write(file, "x");

        Assert.True(result.Ok, result.Text);
        Assert.Equal("x", File.ReadAllText(file));
        Change change = Assert.Single(asked);
        Assert.Equal(Path.Combine(other.Root, "new"), change.Outside, ignoreCase: OperatingSystem.IsWindows());
    }

    [Fact]
    public async Task ALinkToOutsideCountsAsOutside()
    {
        using var other = new TempWorkspace();
        OutsideTests.Link(Path.Combine(temp.Root, "link"), other.Root);

        await Write("link/x.txt", "x");

        Assert.Equal(other.Root, Assert.Single(asked).Outside, ignoreCase: OperatingSystem.IsWindows());
    }

    [Fact]
    public async Task ADeniedChangeOutsideWritesNothing()
    {
        using var other = new TempWorkspace();
        answer = Approval.Deny;

        await Write(Path.Combine(other.Root, "x.txt"), "x");

        Assert.False(File.Exists(Path.Combine(other.Root, "x.txt")));
    }

    [Fact]
    public async Task AllowingAllChangesStillAsksOutside()
    {
        using var other = new TempWorkspace();
        answer = Approval.Always;
        await Edit("a.txt", "one", "1");
        answer = Approval.Once;

        await Write(Path.Combine(other.Root, "x.txt"), "x");

        Assert.Equal(2, asked.Count);
        Assert.NotNull(asked[1].Outside);
    }

    [Fact]
    public async Task AllowingAnOutsideFolderCoversOnlyThatFolder()
    {
        using var other = new TempWorkspace();
        using var third = new TempWorkspace();
        answer = Approval.Always;

        await Write(Path.Combine(other.Root, "x.txt"), "x");
        await Write(Path.Combine(other.Root, "sub", "y.txt"), "y");
        answer = Approval.Once;
        await Write(Path.Combine(third.Root, "z.txt"), "z");
        // Inside the project still asks: the answer was for that folder only.
        await Edit("a.txt", "one", "1");

        Assert.Equal(3, asked.Count);
        Assert.True(File.Exists(Path.Combine(other.Root, "sub", "y.txt")));
    }

    [Fact]
    public async Task ADeleteShowsWhatGoesThenDeletes()
    {
        ToolResult result = await Delete("a.txt");

        Assert.True(result.Ok, result.Text);
        Assert.False(File.Exists(A));
        Change change = Assert.Single(asked);
        Assert.True(change.Deletes);
        Assert.Contains("- one\n- two\n- three\n", change.Diff);
        Assert.Contains("Deleted a.txt", result.Text);
    }

    [Fact]
    public async Task ADeniedDeleteKeepsTheFile()
    {
        answer = Approval.Deny;

        ToolResult result = await Delete("a.txt");

        Assert.False(result.Ok);
        Assert.True(File.Exists(A));
    }

    [Fact]
    public async Task AFolderIsNotDeleted()
    {
        Directory.CreateDirectory(Path.Combine(temp.Root, "src"));

        ToolResult result = await Delete("src");

        Assert.False(result.Ok);
        Assert.Contains("is a folder", result.Text);
        Assert.True(Directory.Exists(Path.Combine(temp.Root, "src")));
        Assert.Empty(asked);
    }

    [Fact]
    public async Task AMissingFileIsExplained()
    {
        ToolResult result = await Delete("nope.txt");

        Assert.False(result.Ok);
        Assert.Contains("does not exist", result.Text);
        Assert.Empty(asked);
    }

    [Fact]
    public async Task ABinaryFileCanBeDeleted()
    {
        temp.WithBytes("pic.png", [0x89, 0x50, 0x00, 0x01]);

        ToolResult result = await Delete("pic.png");

        Assert.True(result.Ok, result.Text);
        Assert.False(File.Exists(Path.Combine(temp.Root, "pic.png")));
        Assert.Contains("binary file, 4 bytes", Assert.Single(asked).Diff);
    }

    [Fact]
    public async Task AFileChangedWhileAskingIsNotDeleted()
    {
        tools.Confirm = (_, _) => {
            File.WriteAllText(A, "someone else\n");
            return Task.FromResult(Approval.Once);
        };

        ToolResult result = await Delete("a.txt");

        Assert.False(result.Ok);
        Assert.Equal("someone else\n", File.ReadAllText(A));
    }

    [Fact]
    public async Task ADeleteOutsideTheProjectIsAskedByFolder()
    {
        using var other = new TempWorkspace();
        string file = Path.Combine(other.Root, "x.txt");
        File.WriteAllText(file, "x");
        answer = Approval.Always;
        await Edit("a.txt", "one", "1");
        answer = Approval.Once;

        ToolResult result = await Delete(file);

        Assert.True(result.Ok, result.Text);
        Assert.False(File.Exists(file));
        Assert.Equal(other.Root, asked[1].Outside, ignoreCase: OperatingSystem.IsWindows());
    }

    [Fact]
    public async Task ABinaryFileIsNotEdited()
    {
        temp.WithBytes("pic.png", [0x89, 0x50, 0x00, 0x01]);

        ToolResult result = await Edit("pic.png", "P", "Q");

        Assert.False(result.Ok);
        Assert.Contains("not a text file", result.Text);
    }
}
