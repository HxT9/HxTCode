using System.Text.Json.Nodes;
using HxTCode.Agent;
using HxTCode.Connections;
using HxTCode.Mcp;
using HxTCode.Tools;

namespace HxTCode.Tests;

// The model's thinking goes back with its messages (reasoning_content): a model like Qwen4 keeps it
// (preserve_thinking), others drop it in their template. Sent as the engine wrote it, so its cache matches.
public sealed class ReasoningTests : IDisposable
{
    private readonly TempWorkspace temp = new();
    private readonly Jobs jobs = new();
    private readonly McpManager mcp = new([]);

    public void Dispose()
    {
        jobs.StopAll(TimeSpan.FromSeconds(5));
        mcp.Dispose();
        temp.Dispose();
    }

    [Fact]
    public void AnAssistantMessagesThinkingIsSentAsReasoningContent()
    {
        JsonNode json = LocalOpenAiConnection.MessageJson(new ChatMessage(ChatRole.Assistant, "hi", Reasoning: "plan"));
        Assert.Equal("plan", json["reasoning_content"]!.GetValue<string>());
        Assert.Null(LocalOpenAiConnection.MessageJson(new ChatMessage(ChatRole.Assistant, "hi"))["reasoning_content"]);
    }

    [Fact]
    public void ALoadedSessionGetsItsThinkingBack()
    {
        var entries = new[] {
            new SessionEntry(new ChatMessage(ChatRole.User, "one")),
            new SessionEntry(new ChatMessage(ChatRole.Assistant, "1"), Thinking: "count"),
        };

        ChatMessage[] messages = Compaction.ForModel(entries).ToArray();

        Assert.Null(messages[0].Reasoning);
        Assert.Equal("count", messages[1].Reasoning);
    }

    [Fact]
    public async Task TheNextStepSeesTheThinkingBeforeTheToolCall()
    {
        File.WriteAllText(Path.Combine(temp.Root, "a.txt"), "hello");
        var read = new ToolCall("r1", "read_file", "{\"path\":\"a.txt\"}");
        var fake = new FakeConnection {
            Script = [
                [ChatChunk.Thought("read a"), ChatChunk.ToolUse(read)],
                [ChatChunk.Thought("got it"), ChatChunk.Answer("done")],
                [ChatChunk.Answer("again")],
            ],
        };
        var store = new SessionStore(Path.Combine(temp.Root, ".home"), temp.Root);
        using var agent = new AgentSession(temp.Workspace, store, jobs, mcp, Path.Combine(temp.Root, "mcp.json"),
            () => new DuckDuckGoSearch(), () => fake);
        var ended = 0;
        agent.Listen(e => {
            if (e is Working { Label: null })
                Interlocked.Increment(ref ended);
        });

        agent.Send("read it");
        await TestCommands.Until(() => Volatile.Read(ref ended) >= 1);
        agent.Send("more");
        await TestCommands.Until(() => fake.Calls.Count == 3);

        Assert.Equal("read a", fake.Calls[1].Single(m => m.ToolCalls != null).Reasoning);
        Assert.Contains(fake.Calls[2], m => m.Role == ChatRole.Assistant && m.Reasoning == "got it");
    }
}
