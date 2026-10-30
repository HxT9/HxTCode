using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

public sealed class InstructionsTests : IDisposable
{
    // outer/HXTCODE.md is above the git root, so it doesn't count.
    private readonly TempWorkspace temp = new TempWorkspace()
        .With("outer/HXTCODE.md", "outer")
        .With("outer/repo/.git/HEAD", "ref")
        .With("outer/repo/HXTCODE.md", "repo rules")
        .With("outer/repo/src/app/CLAUDE.md", "app rules")
        .With("home/HXTCODE.md", "my rules");

    private string Repo => Path.Combine(temp.Root, "outer", "repo");
    private string Project => Path.Combine(Repo, "src", "app");
    private string HomeFolder => Path.Combine(temp.Root, "home");

    public void Dispose() => temp.Dispose();

    [Fact]
    public void UserFileFirstThenFromTheGitRootDown()
    {
        IReadOnlyList<InstructionFile> files = Instructions.Find(Project, HomeFolder);

        Assert.Equal([Path.Combine(HomeFolder, "HXTCODE.md"), Path.Combine(Repo, "HXTCODE.md"), Path.Combine(Project, "CLAUDE.md")],
            files.Select(f => f.Path));
        Assert.Equal(["my rules", "repo rules", "app rules"], files.Select(f => f.Text));
    }

    [Fact]
    public void FoldersStopAtTheGitRoot() =>
        Assert.Equal([Repo, Path.Combine(Repo, "src"), Project], Instructions.Folders(Project + Path.DirectorySeparatorChar));

    [Fact]
    public void AWorktreesGitFileCountsAsTheRootToo()
    {
        temp.With("outer/repo/src/.git", "gitdir: elsewhere");

        Assert.Equal([Path.Combine(Repo, "src"), Project], Instructions.Folders(Project));
    }

    [Fact]
    public void WithoutGitTheyGoUpToTheDrive()
    {
        IReadOnlyList<string> folders = Instructions.Folders(HomeFolder);

        Assert.Equal(Path.GetPathRoot(HomeFolder), folders[0]);
        Assert.Equal(HomeFolder, folders[^1]);
    }

    [Theory]
    [InlineData(new[] { "AGENTS.md" }, "AGENTS.md")]
    [InlineData(new[] { "CLAUDE.md", "AGENTS.md" }, "CLAUDE.md")]
    [InlineData(new[] { "HXTCODE.md", "CLAUDE.md", "AGENTS.md" }, "HXTCODE.md")]
    public void HxtcodeWinsThenClaudeThenAgents(string[] present, string used)
    {
        foreach (string name in present)
            temp.With("outer/repo/src/" + name, name);

        IReadOnlyList<InstructionFile> files = Instructions.Find(Path.Combine(Repo, "src"), null);

        Assert.Equal(Path.Combine(Repo, "src", used), files[^1].Path);
        Assert.Equal(2, files.Count);
    }

    [Fact]
    public void TheUserFolderHasNoFallbacks()
    {
        temp.With("home2/CLAUDE.md", "not mine");

        Assert.DoesNotContain(Instructions.Find(Repo, Path.Combine(temp.Root, "home2")), f => f.Text == "not mine");
    }

    [Fact]
    public void AFileFoundTwiceComesOnce() =>
        Assert.Single(Instructions.Find(Repo, Repo));

    [Fact]
    public void LongFilesAreCut()
    {
        temp.With("outer/repo/HXTCODE.md", new string('x', Instructions.MaxChars + 500));

        string text = Instructions.Find(Repo, null)[0].Text;

        Assert.StartsWith(new string('x', Instructions.MaxChars) + "\n(cut:", text);
        Assert.True(text.Length < Instructions.MaxChars + 100);
    }
}

public sealed class MemoryStoreTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly MemoryStore memories;

    public MemoryStoreTests() => memories = new MemoryStore(Path.Combine(temp.Root, "memory"));

    public void Dispose() => temp.Dispose();

    private string Index => File.ReadAllText(memories.IndexPath);

    [Fact]
    public void AMemoryIsAMarkdownFileWithAHeader()
    {
        Assert.False(memories.Save("Test command", "How to run the tests", "Project", "Run `dotnet test`.\n"));

        string path = Path.Combine(memories.Folder, "test-command.md");
        Assert.Equal("---\nname: Test command\ndescription: How to run the tests\ntype: project\n---\nRun `dotnet test`.\n",
            File.ReadAllText(path));
        Assert.Equal(new Memory("Test command", "How to run the tests", "project", "Run `dotnet test`.", path), memories.Find("test command"));
    }

    [Fact]
    public void SavingAddsAnIndexLine()
    {
        memories.Save("a", "first", "user", "x");
        memories.Save("b", "second", "feedback", "y");

        Assert.Equal("- [a](a.md) (user): first\n- [b](b.md) (feedback): second\n", Index);
        Assert.Equal(Index.Trim(), memories.Index());
    }

    [Fact]
    public void SavingTheSameNameUpdatesItsLine()
    {
        memories.Save("a", "first", "user", "x");
        memories.Save("b", "second", "user", "y");

        Assert.True(memories.Save("A", "changed", "reference", "z"));

        Assert.Equal("- [A](a.md) (reference): changed\n- [b](b.md) (user): second\n", Index);
        Assert.Equal("z", memories.Find("a")!.Content);
        Assert.Equal(2, memories.List().Count);
    }

    [Fact]
    public void ForgetRemovesTheFileAndItsLineOnly()
    {
        File.WriteAllText(Path.Combine(temp.Root, "keep.txt"), "");
        memories.Save("a", "first", "user", "x");
        memories.Save("b", "second", "user", "y");
        File.AppendAllText(memories.IndexPath, "a note of the user's\n");

        Assert.True(memories.Forget("a"));

        Assert.False(File.Exists(Path.Combine(memories.Folder, "a.md")));
        Assert.Equal("- [b](b.md) (user): second\na note of the user's\n", Index);
        Assert.False(memories.Forget("a"));
    }

    [Fact]
    public void ListSkipsTheIndexAndReadsFilesWithoutAHeader()
    {
        memories.Save("b", "second", "user", "y");
        File.WriteAllText(Path.Combine(memories.Folder, "loose.md"), "just text\n");

        IReadOnlyList<Memory> all = memories.List();

        Assert.Equal(["b", "loose"], all.Select(m => m.Name));
        Assert.Equal("just text", all[1].Content);
        Assert.Equal("", all[1].Type);
    }

    [Theory]
    [InlineData("Build & Run!", "build-run.md")]
    [InlineData("  user's  name ", "user-s-name.md")]
    [InlineData("MEMORY", "memory-note.md")]
    public void NamesBecomeSafeFileNames(string name, string file) =>
        Assert.Equal(Path.Combine(memories.Folder, file), memories.PathOf(name));

    [Fact]
    public void BadInputIsRefused()
    {
        Assert.Throws<ToolException>(() => memories.Save("a", "d", "secret", "x"));
        Assert.Throws<ToolException>(() => memories.Save("!!!", "d", "user", "x"));
        Assert.False(Directory.Exists(memories.Folder));
    }

    [Fact]
    public void NameAndDescriptionStayOnOneLine()
    {
        memories.Save("a\nb", "two\r\nlines", "user", "x");

        Assert.Equal("- [a b](a-b.md) (user): two lines\n", Index);
    }

    [Fact]
    public void AHugeIndexIsCut()
    {
        Directory.CreateDirectory(memories.Folder);
        File.WriteAllText(memories.IndexPath, new string('x', MemoryStore.MaxIndexChars + 10));

        Assert.Contains("(cut:", memories.Index());
        Assert.Equal("", new MemoryStore(Path.Combine(temp.Root, "none")).Index());
    }

    [Fact]
    public void TheFolderIsNextToTheProjectsSessions()
    {
        var sessions = new SessionStore(temp.Root, "C:\\work");

        Assert.Equal(Path.Combine(sessions.Folder, "memory"), MemoryStore.For(sessions).Folder);
    }
}

public sealed class SystemPromptTests : IDisposable
{
    private readonly TempWorkspace temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void InstructionsComeInOrderInTheirOwnSection()
    {
        string prompt = SystemPrompt.Build("C:\\p", [new("C:\\HXTCODE.md", "outer"), new("C:\\p\\CLAUDE.md", "inner")], null);

        Assert.StartsWith("You are HxTCode", prompt);
        Assert.Contains("C:\\p.", prompt);
        int start = prompt.IndexOf("<instructions>"), end = prompt.IndexOf("</instructions>");
        Assert.True(start > 0 && end > start);
        Assert.True(prompt.IndexOf("## C:\\HXTCODE.md\nouter") is var outer && outer > start
            && prompt.IndexOf("## C:\\p\\CLAUDE.md\ninner") > outer);
        Assert.DoesNotContain("<memory>", prompt);
    }

    // The base keeps telling the model about every tool it has.
    [Fact]
    public void TheBaseKnowsTheOtherTools()
    {
        string prompt = SystemPrompt.Build("C:\\p", [], null);

        foreach (string tool in new[] { "run_command", "command_output", "monitor", "todo_write", "web_fetch", "exit_plan_mode" })
            Assert.Contains(tool, prompt);
        Assert.Contains(".hxtcode", prompt);
        Assert.DoesNotContain("You cannot run commands", prompt);
        Assert.DoesNotContain("mcp__", prompt);
        Assert.Contains("mcp__", SystemPrompt.Build("C:\\p", [], null, mcp: true));
    }

    [Fact]
    public void NoInstructionsNoSection() =>
        Assert.DoesNotContain("<instructions>", SystemPrompt.Build("C:\\p", [], null));

    [Fact]
    public void TheMemoryIndexIsInIt()
    {
        var memories = new MemoryStore(Path.Combine(temp.Root, "memory"));
        Assert.Contains("No memories yet.", SystemPrompt.Build("C:\\p", [], memories));

        memories.Save("tabs", "Indent with tabs", "feedback", "Tabs, not spaces.");
        string prompt = SystemPrompt.Build("C:\\p", [], memories);

        Assert.Contains("<memory>", prompt);
        Assert.Contains(memories.Folder, prompt);
        Assert.Contains("- [tabs](tabs.md) (feedback): Indent with tabs\n</memory>", prompt);
        Assert.DoesNotContain("Tabs, not spaces.", prompt);
    }
}

public sealed class MemoryToolTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly MemoryStore memories;
    private readonly ToolBox tools;

    public MemoryToolTests()
    {
        // Outside the project, like the real one.
        memories = new MemoryStore(Path.Combine(temp.Root + "-sessions", "memory"));
        tools = ToolBox.Coding(temp.Workspace, memories: memories);
    }

    public void Dispose()
    {
        temp.Dispose();
        try {
            Directory.Delete(temp.Root + "-sessions", recursive: true);
        }
        catch (IOException) { }
    }

    private static ToolCall Call(string name, JsonObject arguments) => new("c1", name, arguments.ToJsonString());

    private static ToolCall Remember(string name, string type = "user") => Call("remember", new JsonObject {
        ["name"] = name, ["description"] = "about " + name, ["type"] = type, ["content"] = "the details",
    });

    [Fact]
    public async Task RememberSavesWithoutAskingAndSaysWhat()
    {
        // Nobody to ask: a question would fail.
        ToolResult result = await tools.RunAsync(Remember("editor"));

        Assert.True(result.Ok, result.Text);
        Assert.Equal("saved", result.Summary);
        Assert.Equal("Saved memory \"editor\" (user): about editor\nthe details\n", result.Text);
        Assert.Equal("Remember editor", tools.Title(Remember("editor")));
        Assert.Contains("[editor](editor.md)", memories.Index());

        Assert.Equal("updated", (await tools.RunAsync(Remember("editor", "feedback"))).Summary);
    }

    [Fact]
    public async Task ABadTypeIsAnErrorTheModelCanRead()
    {
        ToolResult result = await tools.RunAsync(Remember("x", "whatever"));

        Assert.False(result.Ok);
        Assert.Contains("type must be one of", result.Text);
    }

    [Fact]
    public async Task ForgetRemovesIt()
    {
        await tools.RunAsync(Remember("editor"));

        ToolResult result = await tools.RunAsync(Call("forget", new JsonObject { ["name"] = "editor" }));

        Assert.True(result.Ok);
        Assert.Equal("", memories.Index());
        Assert.False((await tools.RunAsync(Call("forget", new JsonObject { ["name"] = "editor" }))).Ok);
    }

    [Fact]
    public async Task TheMemoryFolderIsReadableButNothingNextToIt()
    {
        await tools.RunAsync(Remember("editor"));
        File.WriteAllText(Path.Combine(temp.Root + "-sessions", "other.jsonl"), "{}");

        ToolResult memory = await tools.RunAsync(Call("read_file", new JsonObject { ["path"] = Path.Combine(memories.Folder, "editor.md") }));
        ToolResult other = await tools.RunAsync(Call("read_file", new JsonObject { ["path"] = Path.Combine(temp.Root + "-sessions", "other.jsonl") }));

        Assert.True(memory.Ok, memory.Text);
        Assert.Contains("the details", memory.Text);
        Assert.False(other.Ok);
        Assert.Contains("outside", other.Text);
    }

    [Fact]
    public void WithoutMemoriesThereAreNoMemoryTools() =>
        Assert.DoesNotContain(ToolBox.Coding(temp.Workspace).Specs, s => s.Name is "remember" or "forget");

    [Fact]
    public async Task TheModelRemembersThroughASession()
    {
        var session = new ChatSession(tools, SystemPrompt.Build(temp.Root, [], memories));
        var connection = new FakeConnection {
            Script = [
                [ChatChunk.ToolUse(Remember("editor"))],
                [ChatChunk.Answer("Saved.")],
            ],
        };

        string answer = await Streams.Collect(session.SendAsync(connection, "remember I use vim"));

        Assert.Equal("Saved.", answer);
        Assert.Contains("remember", connection.Tools[0]!.Select(t => t.Name));
        Assert.Contains("No memories yet.", connection.Calls[0][0].Content);
        Assert.Contains("Saved memory \"editor\"", connection.Calls[1][^1].Content);
        // The next session's prompt has it in the index.
        Assert.Contains("[editor](editor.md) (user): about editor", SystemPrompt.Build(temp.Root, [], memories));
    }
}
