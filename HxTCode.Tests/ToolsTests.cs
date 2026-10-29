using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

// A throwaway folder with a few files in it.
public sealed class TempWorkspace : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "hxtcode-tests-" + Guid.NewGuid().ToString("N"));
    public Workspace Workspace { get; }

    public TempWorkspace()
    {
        Directory.CreateDirectory(Root);
        Workspace = new Workspace(Root);
    }

    public TempWorkspace With(string path, string text)
    {
        string full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, text);
        return this;
    }

    public TempWorkspace WithBytes(string path, byte[] bytes)
    {
        string full = Path.Combine(Root, path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllBytes(full, bytes);
        return this;
    }

    public void Dispose()
    {
        try {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException) { }
    }
}

public class WorkspaceTests : IDisposable
{
    private readonly TempWorkspace temp = new();

    public void Dispose() => temp.Dispose();

    [Theory]
    [InlineData("a.cs")]
    [InlineData("src/a.cs")]
    [InlineData("src/../a.cs")]
    [InlineData(".")]
    [InlineData("")]
    public void PathsInsideAreResolved(string path) =>
        Assert.StartsWith(temp.Root, temp.Workspace.Resolve(path));

    [Theory]
    [InlineData("..")]
    [InlineData("../secret.txt")]
    [InlineData("src/../../secret.txt")]
    public void PathsOutsideAreRefused(string path) =>
        Assert.Throws<ToolException>(() => temp.Workspace.Resolve(path));

    [Fact]
    public void AbsolutePathsOutsideAreRefused()
    {
        Assert.Throws<ToolException>(() => temp.Workspace.Resolve(Path.GetTempPath()));
        // A sibling folder whose name starts with the root's name is still outside.
        Assert.Throws<ToolException>(() => temp.Workspace.Resolve(temp.Root + "-other/x"));
    }

    [Fact]
    public void FilesSkipBuildOutputAndHiddenFolders()
    {
        temp.With("b.txt", "").With("a.txt", "").With("src/c.cs", "").With("bin/d.dll", "")
            .With("obj/e.json", "").With(".git/config", "").With("node_modules/x/f.js", "");

        Assert.Equal(["a.txt", "b.txt", "src/c.cs"], temp.Workspace.Files(temp.Root));
    }

    [Theory]
    [InlineData("*.cs", "a.cs", true)]
    [InlineData("*.cs", "src/deep/a.cs", true)]
    [InlineData("*.cs", "a.csx", false)]
    [InlineData("src/*.cs", "src/a.cs", true)]
    [InlineData("src/*.cs", "src/deep/a.cs", false)]
    [InlineData("src/**/*.cs", "src/a.cs", true)]
    [InlineData("src/**/*.cs", "src/deep/er/a.cs", true)]
    [InlineData("**/*.cs", "a.cs", true)]
    [InlineData("**", "any/thing.txt", true)]
    [InlineData("*.{cs,h}", "x/a.h", true)]
    [InlineData("*.{cs,h}", "a.cpp", false)]
    [InlineData("a?.txt", "ab.txt", true)]
    [InlineData("a?.txt", "a/.txt", false)]
    [InlineData("./src/*.cs", "src/a.cs", true)]
    [InlineData("a+b.txt", "a+b.txt", true)]
    public void GlobsMatchPaths(string pattern, string path, bool matches) =>
        Assert.Equal(matches, Workspace.Glob(pattern).IsMatch(path));
}

public class ReadOnlyToolTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly ToolBox tools;

    public ReadOnlyToolTests() => tools = ToolBox.ReadOnly(temp.Workspace);

    public void Dispose() => temp.Dispose();

    private Task<ToolResult> Run(string name, JsonObject arguments) =>
        tools.RunAsync(new ToolCall("c1", name, arguments.ToJsonString()));

    [Fact]
    public void OffersReadGlobAndGrep() =>
        Assert.Equal(["read_file", "glob", "grep"], tools.Specs.Select(s => s.Name));

    [Fact]
    public async Task ReadNumbersTheLines()
    {
        temp.With("a.txt", "one\ntwo\nthree\n");

        ToolResult result = await Run("read_file", new() { ["path"] = "a.txt" });

        Assert.True(result.Ok);
        Assert.Equal("1  one\n2  two\n3  three\n", result.Text);
        Assert.Equal("3 lines", result.Summary);
    }

    [Fact]
    public async Task ReadTakesAWindowAndSaysWhereToGoOn()
    {
        temp.With("a.txt", string.Join('\n', Enumerable.Range(1, 10).Select(i => "line" + i)));

        ToolResult result = await Run("read_file", new() { ["path"] = "a.txt", ["offset"] = 3, ["limit"] = "2" });

        Assert.Equal("3  line3\n4  line4\n(6 more lines: read on with offset 5)\n", result.Text);
        Assert.Equal("lines 3-4 of 10", result.Summary);
    }

    [Fact]
    public async Task ReadCutsVeryLongLines()
    {
        temp.With("a.txt", new string('x', 2000));

        ToolResult result = await Run("read_file", new() { ["path"] = "a.txt" });

        Assert.EndsWith(" [...]\n", result.Text);
        Assert.True(result.Text.Length < 600);
    }

    [Theory]
    [InlineData("missing.txt", "does not exist")]
    [InlineData("src", "is a folder")]
    [InlineData("pic.png", "not a text file")]
    [InlineData("../x.txt", "outside the workspace")]
    public async Task ReadExplainsWhatWentWrong(string path, string why)
    {
        temp.With("src/a.cs", "").WithBytes("pic.png", [0x89, 0x50, 0x00, 0x01]);

        ToolResult result = await Run("read_file", new() { ["path"] = path });

        Assert.False(result.Ok);
        Assert.StartsWith("Error: ", result.Text);
        Assert.Contains(why, result.Text);
    }

    [Fact]
    public async Task ReadPastTheEndIsAnError()
    {
        temp.With("a.txt", "one\n");

        ToolResult result = await Run("read_file", new() { ["path"] = "a.txt", ["offset"] = 5 });

        Assert.False(result.Ok);
        Assert.Contains("only 1 line.", result.Text);
    }

    [Fact]
    public async Task GlobListsMatchingFiles()
    {
        temp.With("a.cs", "").With("src/b.cs", "").With("src/c.txt", "").With("bin/d.cs", "");

        ToolResult result = await Run("glob", new() { ["pattern"] = "*.cs" });

        Assert.Equal("a.cs\nsrc/b.cs\n", result.Text);
        Assert.Equal("2 files", result.Summary);
    }

    [Fact]
    public async Task GlobPatternIsRelativeToThePath()
    {
        temp.With("a/x.cs", "").With("b/a/y.cs", "");

        ToolResult result = await Run("glob", new() { ["pattern"] = "a/*.cs", ["path"] = "b" });

        Assert.Equal("b/a/y.cs\n", result.Text);
    }

    [Fact]
    public async Task GlobWithNothingFoundSaysSo()
    {
        ToolResult result = await Run("glob", new() { ["pattern"] = "*.rs" });

        Assert.True(result.Ok);
        Assert.Equal("No files match.", result.Text);
    }

    [Fact]
    public async Task GlobStopsAtTheLimit()
    {
        for (int i = 0; i < GlobTool.MaxFiles + 5; ++i)
            temp.With($"f{i:D3}.txt", "");

        ToolResult result = await Run("glob", new() { ["pattern"] = "*.txt" });

        Assert.Equal(GlobTool.MaxFiles + 1, result.Text.TrimEnd('\n').Split('\n').Length);
        Assert.EndsWith("(5 more files: narrow the pattern)\n", result.Text);
        Assert.Equal($"{GlobTool.MaxFiles + 5} files", result.Summary);
    }

    [Fact]
    public async Task GrepFindsLinesWithTheirNumbers()
    {
        temp.With("a.cs", "int x;\n  return Divide(x);\n").With("b.txt", "Divide here too\n").WithBytes("c.bin", [0, 1, 2]);

        ToolResult result = await Run("grep", new() { ["pattern"] = "Divide\\(" });

        Assert.Equal("a.cs:2: return Divide(x);\n", result.Text);
        Assert.Equal("1 match in 1 file", result.Summary);
    }

    [Fact]
    public async Task GrepFiltersByGlobAndIgnoresCase()
    {
        temp.With("a.cs", "TODO one\n").With("b.txt", "todo two\n").With("src/c.cs", "todo three\nnothing\n");

        ToolResult result = await Run("grep", new() { ["pattern"] = "todo", ["glob"] = "*.cs", ["ignore_case"] = true });

        Assert.Equal("a.cs:1: TODO one\nsrc/c.cs:1: todo three\n", result.Text);
        Assert.Equal("2 matches in 2 files", result.Summary);
    }

    [Fact]
    public async Task GrepSearchesOneFileWhenThePathIsAFile()
    {
        temp.With("a.cs", "x\n").With("b.cs", "x\n");

        ToolResult result = await Run("grep", new() { ["pattern"] = "x", ["path"] = "b.cs" });

        Assert.Equal("b.cs:1: x\n", result.Text);
    }

    [Fact]
    public async Task GrepWithABadRegexExplains()
    {
        ToolResult result = await Run("grep", new() { ["pattern"] = "(unclosed" });

        Assert.False(result.Ok);
        Assert.Contains("Not a valid regular expression", result.Text);
    }

    [Fact]
    public async Task MissingRequiredArgumentIsAnError()
    {
        ToolResult result = await Run("grep", new());

        Assert.False(result.Ok);
        Assert.Contains("\"pattern\" is required", result.Text);
    }

    [Fact]
    public async Task UnknownToolAndBadJsonAreErrorsForTheModel()
    {
        ToolResult unknown = await tools.RunAsync(new ToolCall("c1", "write_file", "{}"));
        ToolResult broken = await tools.RunAsync(new ToolCall("c2", "glob", "{\"pattern\":"));

        Assert.False(unknown.Ok);
        Assert.Contains("read_file, glob, grep", unknown.Text);
        Assert.False(broken.Ok);
        Assert.Contains("not a JSON object", broken.Text);
    }

    [Fact]
    public void TitlesSayWhatRuns()
    {
        Assert.Equal("Read src/a.cs", tools.Title(new ToolCall("c", "read_file", "{\"path\":\"src/a.cs\"}")));
        Assert.Equal("Glob *.cs in src", tools.Title(new ToolCall("c", "glob", "{\"pattern\":\"*.cs\",\"path\":\"src\"}")));
        Assert.Equal("Grep \"foo\"", tools.Title(new ToolCall("c", "grep", "{\"pattern\":\"foo\"}")));
        Assert.Equal("glob", tools.Title(new ToolCall("c", "glob", "not json")));
        Assert.Equal("rm", tools.Title(new ToolCall("c", "rm", "{}")));
    }
}

public class ToolCallAssemblerTests
{
    private static JsonArray Pieces(string json) => JsonNode.Parse(json)!.AsArray();

    [Fact]
    public void StreamedPiecesJoinByIndex()
    {
        var calls = new ToolCallAssembler();

        calls.Feed(Pieces("[{\"index\":0,\"id\":\"call_a\",\"type\":\"function\",\"function\":{\"name\":\"read_file\",\"arguments\":\"\"}}]"));
        calls.Feed(Pieces("[{\"index\":0,\"function\":{\"arguments\":\"{\\\"path\\\":\"}}]"));
        calls.Feed(Pieces("[{\"index\":1,\"id\":\"call_b\",\"function\":{\"name\":\"glob\",\"arguments\":\"{}\"}}]"));
        calls.Feed(Pieces("[{\"index\":0,\"function\":{\"arguments\":\"\\\"a.cs\\\"}\"}}]"));

        Assert.Equal([new ToolCall("call_a", "read_file", "{\"path\":\"a.cs\"}"), new ToolCall("call_b", "glob", "{}")], calls.Build());
    }

    [Fact]
    public void WholeCallsWithoutIndexOrIdStillCount()
    {
        var calls = new ToolCallAssembler();

        calls.Feed(Pieces("[{\"function\":{\"name\":\"glob\",\"arguments\":{\"pattern\":\"*.cs\"}}}]"));
        calls.Feed(Pieces("[{\"function\":{\"name\":\"grep\"}}]"));

        Assert.Equal([new ToolCall("call_0", "glob", "{\"pattern\":\"*.cs\"}"), new ToolCall("call_1", "grep", "{}")], calls.Build());
    }

    [Fact]
    public void CallsWithoutANameAreDropped()
    {
        var calls = new ToolCallAssembler();

        calls.Feed(Pieces("[{\"index\":0,\"function\":{\"arguments\":\"{}\"}}, null]"));

        Assert.Empty(calls.Build());
    }
}
