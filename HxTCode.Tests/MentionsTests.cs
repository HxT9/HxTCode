using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

public sealed class MentionParseTests
{
    private static string[] Paths(string text) => Mentions.Parse(text).Select(m => m.Path).ToArray();

    [Fact]
    public void PathsKeepTheirDotsAndSlashes()
    {
        Assert.Equal(["src/App.cs", "../notes/todo.v2.md", "./a"], Paths("look at @src/App.cs and @../notes/todo.v2.md @./a"));
    }

    [Fact]
    public void AMentionStartsTheTextOrFollowsASpace()
    {
        Assert.Equal(["a.txt", "b.txt"], Paths("@a.txt\n@b.txt"));
        Assert.Equal(0, Mentions.Parse("@a.txt")[0].Start);
    }

    [Theory]
    [InlineData("write to a@b.com please")]
    [InlineData("user@host:path")]
    [InlineData("just an @ alone")]
    [InlineData("@")]
    public void EmailsAndLoneAtsAreNoMentions(string text)
    {
        Assert.Empty(Mentions.Parse(text));
    }

    [Fact]
    public void PunctuationAfterAPathEndsTheSentence()
    {
        Assert.Equal(["src/App.cs", "b.txt", "c.md"], Paths("see @src/App.cs, then (@b.txt) and @c.md."));
    }

    [Fact]
    public void DotsAloneAreFolders()
    {
        Assert.Equal([".", ".."], Paths("@. and @.."));
    }
}

public sealed class MentionCandidateTests
{
    private static readonly string[] Paths = ["src/", "src/App.cs", "src/Ui/AppView.cs", "docs/apple.md", "tests/Mapper.cs"];

    [Fact]
    public void ANameStartingWithTheQueryComesFirst()
    {
        Assert.Equal(["src/App.cs", "docs/apple.md", "src/Ui/AppView.cs", "tests/Mapper.cs"], Mentions.Candidates(Paths, "app"));
    }

    [Fact]
    public void LettersInOrderMatchLast()
    {
        Assert.Equal(["src/Ui/AppView.cs"], Mentions.Candidates(Paths, "suav"));
    }

    [Fact]
    public void AnEmptyQueryOffersEverythingUpToTheCap()
    {
        Assert.Equal(5, Mentions.Candidates(Paths, "").Count);
        Assert.Equal(2, Mentions.Candidates(Paths, "", max: 2).Count);
    }

    [Fact]
    public void TheListingHoldsFilesAndTheirFolders()
    {
        using var temp = new TempWorkspace().With("a.txt", "").With("src/Ui/View.cs", "").With("bin/out.dll", "");

        Assert.Equal(["a.txt", "src/", "src/Ui/", "src/Ui/View.cs"], Mentions.Listing(temp.Workspace));
    }
}

public sealed class MentionAttachTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace()
        .With("src/App.cs", "class App\n{\n}\n")
        .With("src/Ui/View.cs", "class View;\n");
    private readonly TempWorkspace other = new TempWorkspace().With("notes.txt", "outside\n");

    public void Dispose()
    {
        temp.Dispose();
        other.Dispose();
    }

    private ToolBox Tools() => ToolBox.ReadOnly(temp.Workspace);

    [Fact]
    public async Task AFileGoesWithNumberedLines()
    {
        Attached attached = await Mentions.AttachAsync("what is @src/App.cs?", Tools(), temp.Workspace);

        Assert.Equal("what is @src/App.cs?\n\n<file path=\"src/App.cs\" summary=\"3 lines\">\n1  class App\n2  {\n3  }\n</file>", attached.ForModel);
        Assert.Equal([("src/App.cs", "3 lines")], attached.Paths);
    }

    [Fact]
    public async Task AFolderGoesAsItsListing()
    {
        Attached attached = await Mentions.AttachAsync("@src/", Tools(), temp.Workspace);

        Assert.Contains("<folder path=\"src/\" summary=\"2 files\">\nsrc/App.cs\nsrc/Ui/View.cs\n</folder>", attached.ForModel);
    }

    [Fact]
    public async Task UnknownPathsAndEmailsStayText()
    {
        const string prompt = "mail a@src/App.cs or read @nope.cs";

        Attached attached = await Mentions.AttachAsync(prompt, Tools(), temp.Workspace);

        Assert.Equal(prompt, attached.ForModel);
        Assert.Empty(attached.Paths);
    }

    [Fact]
    public async Task APathMentionedTwiceGoesOnce()
    {
        Attached attached = await Mentions.AttachAsync("@src/App.cs and @./src/App.cs", Tools(), temp.Workspace);

        Assert.Single(attached.Paths);
    }

    [Fact]
    public async Task ALongFileIsCappedLikeReadFile()
    {
        temp.With("long.txt", string.Join('\n', Enumerable.Range(1, ReadFileTool.DefaultLimit + 50)));

        Attached attached = await Mentions.AttachAsync("@long.txt", Tools(), temp.Workspace);

        Assert.Contains($"summary=\"lines 1-{ReadFileTool.DefaultLimit} of {ReadFileTool.DefaultLimit + 50}\"", attached.ForModel);
        Assert.Contains("(50 more lines: read on with offset", attached.ForModel);
    }

    [Fact]
    public async Task NoMoreThanMaxPathsGo()
    {
        for (int i = 0; i <= Mentions.MaxPaths; ++i)
            temp.With($"f{i}.txt", "x\n");
        string prompt = string.Join(' ', Enumerable.Range(0, Mentions.MaxPaths + 1).Select(i => $"@f{i}.txt"));

        Attached attached = await Mentions.AttachAsync(prompt, Tools(), temp.Workspace);

        Assert.Equal(Mentions.MaxPaths, Mentions.Summaries(attached.ForModel).Count);
        Assert.Equal($"not attached: more than {Mentions.MaxPaths} paths", attached.Paths[^1].Summary);
    }

    [Fact]
    public async Task NoMoreThanMaxCharsGo()
    {
        // Each file reads as close to read_file's cap; three of them pass the total.
        string line = new('x', ReadFileTool.MaxLineLength - 10);
        string big = string.Join('\n', Enumerable.Repeat(line, ReadFileTool.MaxChars / line.Length));
        int fit = Mentions.MaxChars / ReadFileTool.MaxChars;
        for (int i = 0; i <= fit; ++i)
            temp.With($"big{i}.txt", big);
        string prompt = string.Join(' ', Enumerable.Range(0, fit + 1).Select(i => $"@big{i}.txt"));

        Attached attached = await Mentions.AttachAsync(prompt, Tools(), temp.Workspace);

        Assert.Equal(fit, Mentions.Summaries(attached.ForModel).Count);
        Assert.Equal("not attached: too much text already", attached.Paths[^1].Summary);
    }

    [Fact]
    public async Task OutsideTheProjectTheUserIsAsked()
    {
        var tools = Tools();
        var asked = new List<string>();
        tools.Ask = (folder, _, _) => {
            asked.Add(folder);
            return Task.FromResult(Approval.Once);
        };
        string notes = Path.Combine(other.Root, "notes.txt");

        Attached attached = await Mentions.AttachAsync("@" + notes, tools, temp.Workspace);

        Assert.Single(asked);
        Assert.Contains("1  outside", attached.ForModel);
    }

    [Fact]
    public async Task APastedPictureIsAttachedWithoutAsking()
    {
        var tools = Tools();
        var asked = new List<string>();
        tools.Ask = (folder, _, _) => {
            asked.Add(folder);
            return Task.FromResult(Approval.Deny);
        };
        string shot = Path.Combine(other.Root, "paste-1.png");
        File.WriteAllBytes(shot, [0x89, 0x50, 0x4E, 0x47]);

        Attached attached = await Mentions.AttachAsync(Mentions.Quote(shot), tools, temp.Workspace, pasted: other.Root);

        Assert.Empty(asked);
        Assert.Equal(shot, Assert.Single(attached.Images).Path);
    }

    [Fact]
    public async Task OtherFilesInThePastedFolderAreStillAsked()
    {
        var tools = Tools();
        var asked = new List<string>();
        tools.Ask = (folder, _, _) => {
            asked.Add(folder);
            return Task.FromResult(Approval.Deny);
        };

        Attached attached = await Mentions.AttachAsync("@" + Path.Combine(other.Root, "notes.txt"), tools, temp.Workspace, pasted: other.Root);

        Assert.Single(asked);
        Assert.Empty(attached.Images);
    }

    [Fact]
    public async Task OutsideTheProjectANoLeavesItOut()
    {
        var tools = Tools();
        tools.Ask = (_, _, _) => Task.FromResult(Approval.Deny);
        string prompt = "@" + Path.Combine(other.Root, "notes.txt");

        Attached attached = await Mentions.AttachAsync(prompt, tools, temp.Workspace);

        Assert.Equal(prompt, attached.ForModel);
        Assert.StartsWith("not attached: The user did not allow", attached.Paths[0].Summary);
    }

    [Fact]
    public async Task TheModelGetsTheFilesWhileTheSessionKeepsWhatWasTyped()
    {
        var session = new ChatSession(Tools());
        var added = new List<SessionEntry>();
        session.Added += added.Add;
        var connection = new FakeConnection("It's empty.");
        Attached attached = await Mentions.AttachAsync("what's in @src/App.cs", Tools(), temp.Workspace);

        await foreach (ChatChunk _ in session.SendAsync(connection, attached.ForModel, typed: "what's in @src/App.cs")) { }

        Assert.Contains("1  class App", connection.Calls[0][^1].Content);
        Assert.Equal("what's in @src/App.cs", added[0].Typed);
        Assert.Equal("what's in @src/App.cs", added[0].Shown);
        Assert.Null(added[1].Typed);
    }

    [Fact]
    public async Task APromptWithoutFilesHasNothingTyped()
    {
        var session = new ChatSession();
        var added = new List<SessionEntry>();
        session.Added += added.Add;

        await foreach (ChatChunk _ in session.SendAsync(new FakeConnection("Hi."), "hello", typed: "hello")) { }

        Assert.Null(added[0].Typed);
    }

    [Fact]
    public void TheSavedSessionShowsWhatWasTyped()
    {
        using var home = new TempWorkspace();
        var store = new SessionStore(home.Root, temp.Root);
        string forModel = "@src/App.cs\n\n<file path=\"src/App.cs\" summary=\"3 lines\">\n1  class App\n</file>";
        store.Append("s1", new SessionEntry(new ChatMessage(ChatRole.User, forModel), Typed: "@src/App.cs"));

        SessionEntry entry = Assert.Single(store.Load("s1"));

        Assert.Equal(forModel, entry.Message.Content);
        Assert.Equal("@src/App.cs", entry.Shown);
        Assert.Equal("@src/App.cs", store.List()[0].Title);
        Assert.Equal("@src/App.cs", RewindPoint.From([entry])[0].Text);
        Assert.Equal([("src/App.cs", "3 lines")], Mentions.Summaries(entry.Message.Content));
    }
}
