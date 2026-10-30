using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

public sealed class TodoTests : IDisposable
{
    private readonly TempWorkspace temp = new();

    public void Dispose() => temp.Dispose();

    private const string Three = """
        {"todos":[{"content":"read the code","status":"completed"},
                  {"content":"write the tests","status":"in_progress"},
                  {"content":"run them","status":"pending"}]}
        """;

    private static IReadOnlyList<TodoItem> Parse(string json) => TodoList.Parse((JsonObject)JsonNode.Parse(json)!);

    private static string Error(string json) => Assert.Throws<ToolException>(() => Parse(json)).Message;

    private static TodoItem Item(string content, TodoStatus status) => new(content, status);

    [Fact]
    public void ParsesTheList()
    {
        Assert.Equal([
            Item("read the code", TodoStatus.Completed),
            Item("write the tests", TodoStatus.InProgress),
            Item("run them", TodoStatus.Pending),
        ], Parse(Three));
    }

    [Fact]
    public void AcceptsTheListAsAStringAndLooseStatusNames()
    {
        var items = Parse("""{"todos":"[{\"content\":\"a\",\"status\":\"In-Progress\"},{\"content\":\"b\",\"status\":\"PENDING\"}]"}""");

        Assert.Equal([Item("a", TodoStatus.InProgress), Item("b", TodoStatus.Pending)], items);
    }

    [Fact]
    public void AnEmptyListClearsIt() => Assert.Empty(Parse("""{"todos":[]}"""));

    [Fact]
    public void RefusesTwoItemsInProgress()
    {
        string message = Error("""{"todos":[{"content":"a","status":"in_progress"},{"content":"b","status":"in_progress"}]}""");

        Assert.Contains("Only one item may be in_progress", message);
        Assert.Contains("\"a\", \"b\"", message);
    }

    [Theory]
    [InlineData("""{}""", "\"todos\" is required")]
    [InlineData("""{"todos":"not json"}""", "not JSON")]
    [InlineData("""{"todos":[1]}""", "todos[0] must be an object")]
    [InlineData("""{"todos":[{"status":"pending"}]}""", "todos[0].content is required")]
    [InlineData("""{"todos":[{"content":"a","status":"pending"},{"content":"b","status":"doing"}]}""", "todos[1].status must be pending, in_progress or completed, not \"doing\"")]
    [InlineData("""{"todos":[{"content":"a"}]}""", "todos[0].status must be")]
    public void ExplainsWhatIsWrong(string json, string expected) => Assert.Contains(expected, Error(json));

    [Fact]
    public void RendersOneMarkedLinePerItem()
    {
        var items = Parse(Three);

        Assert.Equal("☑ read the code\n▶ write the tests\n☐ run them", TodoList.Text(items));
        Assert.Equal("1/3 done", TodoList.Summary(items));
        Assert.False(TodoList.AllDone(items));
        Assert.True(TodoList.AllDone([Item("a", TodoStatus.Completed)]));
    }

    [Fact]
    public void ATallListDropsDoneItemsFirstThenCutsTheEnd()
    {
        TodoItem[] items = [
            Item("1", TodoStatus.Completed), Item("2", TodoStatus.Completed), Item("3", TodoStatus.InProgress),
            Item("4", TodoStatus.Pending), Item("5", TodoStatus.Pending), Item("6", TodoStatus.Pending),
        ];

        Assert.Equal((items, 0), TodoList.Window(items, 6));
        var (shown, more) = TodoList.Window(items, 4);
        Assert.Equal(["3", "4", "5"], shown.Select(i => i.Content));
        Assert.Equal(3, more);
    }

    [Fact]
    public async Task TheToolKeepsTheListAndSummarizesIt()
    {
        var todos = new TodoWriteTool();
        IReadOnlyList<TodoItem>? changed = null;
        todos.Changed += list => changed = list;
        var box = ToolBox.ReadOnly(temp.Workspace);
        box.Add([todos]);

        ToolResult result = await box.RunAsync(new ToolCall("c1", "todo_write", Three));

        Assert.True(result.Ok);
        Assert.Equal("1/3 done", result.Summary);
        Assert.Contains("▶ write the tests", result.Text);
        Assert.Equal(3, todos.Items.Count);
        Assert.Same(todos.Items, changed);
        Assert.Contains(box.Specs, s => s.Name == "todo_write");
    }

    [Fact]
    public async Task ABadListIsAnErrorAndKeepsTheOldOne()
    {
        var todos = new TodoWriteTool();
        var box = new ToolBox([todos]);
        await box.RunAsync(new ToolCall("c1", "todo_write", Three));

        ToolResult result = await box.RunAsync(new ToolCall("c2", "todo_write",
            """{"todos":[{"content":"a","status":"in_progress"},{"content":"b","status":"in_progress"}]}"""));

        Assert.False(result.Ok);
        Assert.StartsWith("Error: Only one item", result.Text);
        Assert.Equal(3, todos.Items.Count);
    }

    [Fact]
    public void ASavedSessionGivesBackTheLastListThatWorked()
    {
        var store = new SessionStore(temp.Root, temp.Root);
        const string bad = """{"todos":[{"content":"x","status":"nope"}]}""";
        SessionEntry[] saved = [
            new(new ChatMessage(ChatRole.User, "do it")),
            new(new ChatMessage(ChatRole.Assistant, "", [new ToolCall("c1", "todo_write", """{"todos":[{"content":"a","status":"pending"}]}""")])),
            new(new ChatMessage(ChatRole.Tool, "saved", ToolCallId: "c1"), Result: new ToolResult("saved", "0/1 done", true)),
            new(new ChatMessage(ChatRole.Assistant, "", [new ToolCall("c2", "todo_write", Three), new ToolCall("c3", "read_file", "{}")])),
            new(new ChatMessage(ChatRole.Tool, "saved", ToolCallId: "c2"), Result: new ToolResult("saved", "1/3 done", true)),
            new(new ChatMessage(ChatRole.Tool, "Error: no", ToolCallId: "c3"), Result: new ToolResult("Error: no", "no", false)),
            new(new ChatMessage(ChatRole.Assistant, "", [new ToolCall("c4", "todo_write", bad)])),
            new(new ChatMessage(ChatRole.Tool, "Error: bad", ToolCallId: "c4"), Result: new ToolResult("Error: bad", "bad", false)),
        ];
        foreach (SessionEntry entry in saved)
            store.Append("s1", entry);

        IReadOnlyList<SessionEntry> loaded = store.Load("s1");

        Assert.Equal(Parse(Three), TodoList.Last(loaded));
        // Going back to before the second list brings the first one back.
        Assert.Equal([Item("a", TodoStatus.Pending)], TodoList.Last(loaded.Take(3).ToList()));
        Assert.Empty(TodoList.Last(loaded.Take(1).ToList()));
    }

    [Fact]
    public async Task AChatTurnUpdatesTheListAndSavesIt()
    {
        var todos = new TodoWriteTool();
        var box = ToolBox.ReadOnly(temp.Workspace);
        box.Add([todos]);
        var session = new ChatSession(box, "be useful");
        var store = new SessionStore(temp.Root, temp.Root);
        session.Added += entry => store.Append("s1", entry);
        var connection = new FakeConnection {
            Script = [
                [ChatChunk.ToolUse(new ToolCall("c1", "todo_write", Three))],
                [ChatChunk.Answer("on it")],
            ],
        };

        await foreach (ChatChunk _ in session.SendAsync(connection, "do it")) { }

        Assert.Contains(connection.Tools[0]!, s => s.Name == "todo_write");
        Assert.Equal(3, todos.Items.Count);
        Assert.Equal(todos.Items, TodoList.Last(store.Load("s1")));
    }
}
