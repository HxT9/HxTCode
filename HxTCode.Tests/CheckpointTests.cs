using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

public sealed class CheckpointTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().With("a.txt", "one\n").With("b.txt", "bee\n");
    private readonly string folder;
    private readonly ToolBox tools;
    private Checkpoints checkpoints;

    public CheckpointTests()
    {
        folder = Path.Combine(temp.Root, ".sessions", "s1.checkpoints");
        checkpoints = new Checkpoints(folder);
        tools = ToolBox.Coding(temp.Workspace);
        tools.Confirm = (_, _) => Task.FromResult(Approval.Once);
    }

    public void Dispose() => temp.Dispose();

    private string Full(string path) => Path.Combine(temp.Root, path);

    private string Text(string path) => File.ReadAllText(Full(path));

    // Runs a change tool as the model's turn started by message `turn`.
    private async Task<ToolResult> Change(int turn, string name, object arguments)
    {
        var call = new ToolCall("c", name, JsonNode.Parse(System.Text.Json.JsonSerializer.Serialize(arguments))!.ToJsonString());
        ToolResult result = await tools.RunAsync(call, default, (full, before) => checkpoints.Record(turn, full, before));
        Assert.True(result.Ok, result.Text);
        return result;
    }

    private Task Edit(int turn, string path, string from, string to) =>
        Change(turn, "edit_file", new { path, old_text = from, new_text = to });

    private Task Write(int turn, string path, string content) => Change(turn, "write_file", new { path, content });

    private Task Delete(int turn, string path) => Change(turn, "delete_file", new { path });

    [Fact]
    public async Task AnAppliedChangeSavesTheFileAsItWas()
    {
        await Edit(0, "a.txt", "one", "two");

        FileRestore file = Assert.Single(checkpoints.Plan(0));
        Assert.Equal(Full("a.txt"), file.Full);
        Assert.Equal(RestoreKind.Restore, file.Kind);
        Assert.False(file.ChangedSince);
        Assert.Single(Directory.GetFiles(folder, "*.bak"), bak => File.ReadAllText(bak) == "one\n");
    }

    [Fact]
    public async Task ADeniedChangeSavesNothing()
    {
        tools.Confirm = (_, _) => Task.FromResult(Approval.Deny);
        var call = new ToolCall("c", "edit_file", "{\"path\":\"a.txt\",\"old_text\":\"one\",\"new_text\":\"two\"}");

        await tools.RunAsync(call, default, (full, before) => checkpoints.Record(0, full, before));

        Assert.Empty(checkpoints.Plan(0));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public async Task AnEditGoesBack()
    {
        await Edit(0, "a.txt", "one", "two");

        var done = checkpoints.Restore(0);

        Assert.Null(Assert.Single(done).Error);
        Assert.Equal("one\n", Text("a.txt"));
    }

    [Fact]
    public async Task AFileTheModelMadeIsDeleted()
    {
        await Write(0, "sub/new.txt", "fresh\n");

        Assert.Equal(RestoreKind.Delete, Assert.Single(checkpoints.Plan(0)).Kind);
        checkpoints.Restore(0);

        Assert.False(File.Exists(Full("sub/new.txt")));
    }

    [Fact]
    public async Task AFileTheModelDeletedIsMadeAgain()
    {
        File.WriteAllBytes(Full("bin.dat"), [0, 1, 2, 255]);
        await Delete(0, "bin.dat");

        Assert.Equal(RestoreKind.Recreate, Assert.Single(checkpoints.Plan(0)).Kind);
        checkpoints.Restore(0);

        Assert.Equal(new byte[] { 0, 1, 2, 255 }, File.ReadAllBytes(Full("bin.dat")));
    }

    [Fact]
    public async Task SeveralChangesToOneFileGoBackToTheFirst()
    {
        await Edit(0, "a.txt", "one", "two");
        await Edit(2, "a.txt", "two", "three");
        await Edit(4, "a.txt", "three", "four");

        Assert.Single(checkpoints.Plan(2));
        checkpoints.Restore(2);

        Assert.Equal("two\n", Text("a.txt"));
        checkpoints.Restore(0);
        Assert.Equal("one\n", Text("a.txt"));
    }

    [Fact]
    public async Task ChangesBeforeThePointStay()
    {
        await Edit(0, "a.txt", "one", "two");
        await Edit(2, "b.txt", "bee", "wasp");

        checkpoints.Restore(2);

        Assert.Equal("two\n", Text("a.txt"));
        Assert.Equal("bee\n", Text("b.txt"));
    }

    [Fact]
    public async Task AFileMadeThenDeletedHasNothingToPutBack()
    {
        await Write(0, "tmp.txt", "x");
        await Delete(0, "tmp.txt");

        Assert.Empty(checkpoints.Plan(0));
    }

    [Fact]
    public async Task AFileChangedSinceBySomeoneElseIsSaidAndStillPutBack()
    {
        await Edit(0, "a.txt", "one", "two");
        File.WriteAllText(Full("a.txt"), "the user's\n");

        Assert.True(Assert.Single(checkpoints.Plan(0)).ChangedSince);
        var done = checkpoints.Restore(0);

        Assert.True(Assert.Single(done).File.ChangedSince);
        Assert.Equal("one\n", Text("a.txt"));
    }

    [Fact]
    public async Task RestoredChangesAreForgotten()
    {
        await Edit(0, "a.txt", "one", "two");
        checkpoints.Restore(0);
        File.WriteAllText(Full("a.txt"), "later\n");

        Assert.Empty(checkpoints.Plan(0));
    }

    [Fact]
    public async Task DetachedChangesComeBeforeTheNextMessage()
    {
        await Edit(2, "a.txt", "one", "two");

        // The conversation went back to before message 2; a new message 2 is sent.
        checkpoints.Detach(2);

        Assert.Empty(checkpoints.Plan(2));
        Assert.Single(checkpoints.Plan(0));
    }

    [Fact]
    public async Task CheckpointsSurviveAReload()
    {
        await Edit(0, "a.txt", "one", "two");
        await Write(2, "c.txt", "sea\n");
        await Edit(4, "b.txt", "bee", "wasp");
        checkpoints.Restore(4);
        await Edit(4, "a.txt", "two", "three");
        checkpoints.Detach(4);

        checkpoints = new Checkpoints(folder);

        Assert.Equal([Full("a.txt"), Full("c.txt")], checkpoints.Plan(0).Select(f => f.Full));
        Assert.Equal([Full("c.txt"), Full("a.txt")], checkpoints.Plan(2).Select(f => f.Full));
        Assert.Equal([Full("a.txt")], checkpoints.Plan(3).Select(f => f.Full));
        Assert.Empty(checkpoints.Plan(4));
        checkpoints.Restore(0);
        Assert.Equal("one\n", Text("a.txt"));
        Assert.False(File.Exists(Full("c.txt")));
    }

    [Fact]
    public async Task ABrokenLineIsSkipped()
    {
        await Edit(0, "a.txt", "one", "two");
        File.AppendAllText(Path.Combine(folder, "index.jsonl"), "{\"turn\": 1, \"fi");

        Assert.Single(new Checkpoints(folder).Plan(0));
    }

    [Fact]
    public async Task TheSessionsFolderKeepsThemBesideItsFile()
    {
        var store = new SessionStore(Path.Combine(temp.Root, ".home"), temp.Root);
        store.Append("s1", new SessionEntry(new ChatMessage(ChatRole.User, "hi")));
        checkpoints = new Checkpoints(store.CheckpointsFolder("s1"));
        await Edit(0, "a.txt", "one", "two");

        Assert.Equal(Path.Combine(store.Folder, "s1.checkpoints"), checkpoints.Folder);
        Assert.Equal(["s1"], store.List().Select(s => s.Id));
    }

    [Fact]
    public void NoFolderMeansNothingToPutBack() =>
        Assert.Empty(new Checkpoints(Path.Combine(temp.Root, "nowhere")).Plan(0));
}

// The model's changes during a chat, saved with the message that started their turn.
public sealed class ChatSessionCheckpointTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().With("a.txt", "one\n");
    private readonly Checkpoints checkpoints;
    private readonly ChatSession session;

    public ChatSessionCheckpointTests()
    {
        checkpoints = new Checkpoints(Path.Combine(temp.Root, ".cp"));
        ToolBox tools = ToolBox.Coding(temp.Workspace);
        tools.Confirm = (_, _) => Task.FromResult(Approval.Once);
        session = new ChatSession(tools, null, checkpoints);
    }

    public void Dispose() => temp.Dispose();

    private static FakeConnection Edits(string from, string to) => new() {
        Script = [
            [ChatChunk.ToolUse(new ToolCall("c1", "edit_file", $"{{\"path\":\"a.txt\",\"old_text\":\"{from}\",\"new_text\":\"{to}\"}}"))],
            [ChatChunk.Answer("Done.")],
        ],
    };

    [Fact]
    public async Task ChangesAreSavedWithTheirPromptsIndex()
    {
        await foreach (ChatChunk _ in session.SendAsync(Edits("one", "two"), "first")) { }
        int second = session.Messages.Count;
        await foreach (ChatChunk _ in session.SendAsync(Edits("two", "three"), "second")) { }

        Assert.Equal("three\n", File.ReadAllText(Path.Combine(temp.Root, "a.txt")));
        Assert.Equal(ChatRole.User, session.Messages[second].Role);
        checkpoints.Restore(second);
        Assert.Equal("two\n", File.ReadAllText(Path.Combine(temp.Root, "a.txt")));
        checkpoints.Restore(0);
        Assert.Equal("one\n", File.ReadAllText(Path.Combine(temp.Root, "a.txt")));
    }

    // Rewinding counts the saved history (the screen's entries), which a compaction doesn't shorten,
    // while the model's messages start over from the summary: changes are kept by the entry's index.
    [Fact]
    public async Task AfterACompactionChangesAreKeptByTheirEntrysIndex()
    {
        var entries = new List<SessionEntry>();
        session.Added += entries.Add;
        session.HistoryIndex = () => entries.Count;
        await foreach (ChatChunk _ in session.SendAsync(Edits("one", "two"), "first")) { }
        await session.CompactAsync(new FakeConnection("they edited a.txt"));
        int second = entries.Count;

        await foreach (ChatChunk _ in session.SendAsync(Edits("two", "three"), "second")) { }

        Assert.Equal("second", entries[second].Message.Content);
        // The model's messages start over at the summary, so the prompt sits elsewhere there.
        Assert.NotEqual(second, session.Messages.ToList().FindIndex(m => m.Content == "second"));
        checkpoints.Restore(second);
        Assert.Equal("two\n", File.ReadAllText(Path.Combine(temp.Root, "a.txt")));
    }

    [Fact]
    public async Task ADroppedTurnsChangesComeBeforeTheNextPrompt()
    {
        var connection = new FakeConnection {
            Script = [
                [ChatChunk.ToolUse(new ToolCall("c1", "edit_file", "{\"path\":\"a.txt\",\"old_text\":\"one\",\"new_text\":\"two\"}"))],
            ],
        };
        var failing = new FailingSecondRequest(connection);

        await Assert.ThrowsAsync<HttpRequestException>(async () => {
            await foreach (ChatChunk _ in session.SendAsync(failing, "first")) { }
        });

        Assert.Empty(session.Messages);
        Assert.Empty(checkpoints.Plan(0));
    }

    // Streams the first request from `inner`, then fails.
    private sealed class FailingSecondRequest(IConnection inner) : IConnection
    {
        private int requests;

        public string DisplayType => "fake";

        public Task<IReadOnlyList<string>> ListModelsAsync(CancellationToken cancel = default) => inner.ListModelsAsync(cancel);

        public IAsyncEnumerable<ChatChunk> ChatAsync(IReadOnlyList<ChatMessage> messages, IReadOnlyList<ToolSpec>? tools = null,
            CancellationToken cancel = default) =>
            ++requests == 1 ? inner.ChatAsync(messages, tools, cancel) : throw new HttpRequestException("down");
    }
}

public class RewindChoicesTests
{
    [Fact]
    public void WithNoFilesOnlyTheConversationGoes() =>
        Assert.Equal([RewindMode.Conversation, null], RewindChoices.For(0).Select(c => c.Mode));

    [Fact]
    public void WithFilesTheCodeCanGoToo()
    {
        var choices = RewindChoices.For(2);

        Assert.Equal([RewindMode.Both, RewindMode.Conversation, RewindMode.Code, null], choices.Select(c => c.Mode));
        Assert.Equal("Go back in the conversation and the code", choices[0].Row);
        Assert.Equal("Cancel", choices[3].Row);
    }

    [Fact]
    public void EachFileSaysWhatHappensToIt()
    {
        Assert.Equal("restore  a.txt", RewindChoices.Describe(new FileRestore("x", RestoreKind.Restore, false), "a.txt"));
        Assert.StartsWith("delete   n.txt", RewindChoices.Describe(new FileRestore("x", RestoreKind.Delete, false), "n.txt"));
        Assert.StartsWith("recreate d.txt", RewindChoices.Describe(new FileRestore("x", RestoreKind.Recreate, false), "d.txt"));
        Assert.Contains("changed since", RewindChoices.Describe(new FileRestore("x", RestoreKind.Restore, true), "a.txt"));
    }

    [Fact]
    public void TheSummaryCountsWhatWasPutBack()
    {
        var ok = new FileRestore("a", RestoreKind.Restore, false);
        var changed = new FileRestore("b", RestoreKind.Restore, true);

        Assert.Equal("1 file put back", RewindChoices.Summary([(ok, null)]));
        Assert.Equal("2 files put back (1 had been changed by someone else since)", RewindChoices.Summary([(ok, null), (changed, null)]));
        Assert.Equal("1 file put back; 1 file couldn't be: locked", RewindChoices.Summary([(ok, null), (ok, "locked")]));
    }
}
