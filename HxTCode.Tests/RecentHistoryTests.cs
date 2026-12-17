using HxTCode.Connections;

namespace HxTCode.Tests;

// A long chat opens on its last messages; the earlier ones load from a row on top.
public class RecentHistoryTests
{
    private static SessionEntry User(string text) => new(new ChatMessage(ChatRole.User, text));
    private static SessionEntry Calls(params string[] ids) =>
        new(new ChatMessage(ChatRole.Assistant, "", ids.Select(id => new ToolCall(id, "read_file", "{}")).ToList()));
    private static SessionEntry Result(string id) => new(new ChatMessage(ChatRole.Tool, "ok", ToolCallId: id));

    [Fact]
    public void AShortChatIsShownWhole()
    {
        List<SessionEntry> entries = [User("a"), User("b")];

        Assert.Equal(0, RecentHistory.Start(entries, 50));
    }

    [Fact]
    public void ALongChatShowsItsLastMessages()
    {
        List<SessionEntry> entries = Enumerable.Range(0, 120).Select(i => User($"m{i}")).ToList();

        Assert.Equal(70, RecentHistory.Start(entries, 50));
    }

    [Fact]
    public void ItNeverStartsOnAResultWithoutItsCall()
    {
        List<SessionEntry> entries = [User("a"), Calls("1", "2", "3"), Result("1"), Result("2"), Result("3"), User("b")];

        // The last 3 would start on result 2: the call before them comes too.
        Assert.Equal(1, RecentHistory.Start(entries, 3));
    }

    [Fact]
    public void LoadingMoreMovesTheStartBack()
    {
        List<SessionEntry> entries = Enumerable.Range(0, 300).Select(i => User($"m{i}")).ToList();

        Assert.Equal(150, RecentHistory.More(entries, 250, 100));
        Assert.Equal(0, RecentHistory.More(entries, 50, 100));
        Assert.Equal(0, RecentHistory.More(entries, 250, int.MaxValue));
    }
}
