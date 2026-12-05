using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

public class PermissionPolicyTests
{
    [Theory]
    [InlineData(PermissionMode.Normal, PermissionKind.Read, false)]
    [InlineData(PermissionMode.Normal, PermissionKind.Write, false)]
    [InlineData(PermissionMode.Normal, PermissionKind.Command, false)]
    [InlineData(PermissionMode.Normal, PermissionKind.Mcp, false)]
    [InlineData(PermissionMode.AllowReads, PermissionKind.Read, true)]
    [InlineData(PermissionMode.AllowReads, PermissionKind.Write, false)]
    [InlineData(PermissionMode.AllowReads, PermissionKind.Command, false)]
    [InlineData(PermissionMode.AllowReads, PermissionKind.Mcp, false)]
    [InlineData(PermissionMode.AllowReadWrite, PermissionKind.Read, true)]
    [InlineData(PermissionMode.AllowReadWrite, PermissionKind.Write, true)]
    [InlineData(PermissionMode.AllowReadWrite, PermissionKind.Command, false)]
    [InlineData(PermissionMode.AllowReadWrite, PermissionKind.Mcp, false)]
    [InlineData(PermissionMode.AllowAll, PermissionKind.Read, true)]
    [InlineData(PermissionMode.AllowAll, PermissionKind.Write, true)]
    [InlineData(PermissionMode.AllowAll, PermissionKind.Command, true)]
    [InlineData(PermissionMode.AllowAll, PermissionKind.Mcp, true)]
    [InlineData(PermissionMode.Auto, PermissionKind.Read, false)]
    [InlineData(PermissionMode.Auto, PermissionKind.Command, false)]
    public async Task EachModeAllowsItsKinds(PermissionMode mode, PermissionKind kind, bool allowed)
    {
        Assert.Equal(allowed, PermissionPolicy.Allows(mode, kind));
        var policy = new PermissionPolicy { Mode = mode };
        string? note = await policy.AutoAllowAsync(new PermissionRequest(kind, "tool", "details"), default);
        Assert.Equal(allowed, note != null);
    }

    [Fact]
    public async Task AutoAllowsWhatTheJudgeAllows()
    {
        var judge = new FakeJudge(new JudgeVerdict(true, "the user asked for it"));
        var policy = new PermissionPolicy { Mode = PermissionMode.Auto, Judge = judge };

        string? note = await policy.AutoAllowAsync(new PermissionRequest(PermissionKind.Write, "write_file", "Change a.txt"), default);

        Assert.Equal("auto-allowed by the judge: the user asked for it", note);
        Assert.Equal("Change a.txt", Assert.Single(judge.Asked).Details);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(null)]
    public async Task AutoAsksTheUserWhenTheJudgeSaysNoOrIsUnsure(bool? allow)
    {
        var judge = new FakeJudge(allow is { } a ? new JudgeVerdict(a, "no") : null);
        var policy = new PermissionPolicy { Mode = PermissionMode.Auto, Judge = judge };

        Assert.Null(await policy.AutoAllowAsync(new PermissionRequest(PermissionKind.Read, "read_file", "x"), default));
    }

    [Fact]
    public async Task AutoAsksTheUserWhenTheJudgeFails()
    {
        var policy = new PermissionPolicy { Mode = PermissionMode.Auto, Judge = new FakeJudge(null) { Fail = true } };

        Assert.Null(await policy.AutoAllowAsync(new PermissionRequest(PermissionKind.Read, "read_file", "x"), default));
    }

    [Fact]
    public async Task OnlyAutoAsksTheJudge()
    {
        var judge = new FakeJudge(new JudgeVerdict(true, "fine"));
        var policy = new PermissionPolicy { Mode = PermissionMode.AllowReads, Judge = judge };

        Assert.Null(await policy.AutoAllowAsync(new PermissionRequest(PermissionKind.Write, "write_file", "x"), default));
        Assert.Empty(judge.Asked);
    }

    [Fact]
    public void ModesCycleBackToNormal()
    {
        var seen = new List<PermissionMode>();
        PermissionMode mode = PermissionMode.Normal;
        for (int i = 0; i < 5; ++i)
            seen.Add(mode = PermissionModes.Next(mode));
        Assert.Equal([PermissionMode.AllowReads, PermissionMode.AllowReadWrite, PermissionMode.AllowAll, PermissionMode.Auto, PermissionMode.Normal], seen);
    }

    [Theory]
    [InlineData("normal", PermissionMode.Normal)]
    [InlineData("reads", PermissionMode.AllowReads)]
    [InlineData("readwrite", PermissionMode.AllowReadWrite)]
    [InlineData("read-write", PermissionMode.AllowReadWrite)]
    [InlineData("Allow read/write", PermissionMode.AllowReadWrite)]
    [InlineData("all", PermissionMode.AllowAll)]
    [InlineData("allow-all", PermissionMode.AllowAll)]
    [InlineData("AUTO", PermissionMode.Auto)]
    [InlineData("Auto (experimental)", PermissionMode.Auto)]
    public void ModeNamesParse(string text, PermissionMode mode) => Assert.Equal(mode, PermissionModes.Parse(text));

    [Theory]
    [InlineData("")]
    [InlineData("yolo")]
    [InlineData("allow")]
    public void UnknownModeNamesDont(string text) => Assert.Null(PermissionModes.Parse(text));
}

internal sealed class FakeJudge(JudgeVerdict? verdict) : IPermissionJudge
{
    public bool Fail { get; init; }
    public List<PermissionRequest> Asked { get; } = [];

    public Task<JudgeVerdict?> JudgeAsync(PermissionRequest request, CancellationToken cancel)
    {
        Asked.Add(request);
        return Fail ? throw new HttpRequestException("down") : Task.FromResult(verdict);
    }
}

// The toolbox with a mode: allowing modes never call Ask or Confirm, the rest still do.
public sealed class ToolBoxPermissionTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().With("a.txt", "one\n");
    private readonly TempWorkspace other = new TempWorkspace().With("b.txt", "outside\n");
    private readonly ToolBox tools;
    private int asks;
    private int confirms;

    public ToolBoxPermissionTests()
    {
        tools = ToolBox.Coding(temp.Workspace);
        tools.Ask = (_, _, _) => {
            ++asks;
            return Task.FromResult(Approval.Deny);
        };
        tools.Confirm = (_, _) => {
            ++confirms;
            return Task.FromResult(Approval.Deny);
        };
    }

    public void Dispose()
    {
        temp.Dispose();
        other.Dispose();
    }

    private string Outside => Path.Combine(other.Root, "b.txt");

    private Task<ToolResult> Read(string path) =>
        tools.RunAsync(new ToolCall("c1", "read_file", new JsonObject { ["path"] = path }.ToJsonString()));

    private Task<ToolResult> Write(string path, string content) =>
        tools.RunAsync(new ToolCall("c1", "write_file", new JsonObject { ["path"] = path, ["content"] = content }.ToJsonString()));

    [Fact]
    public async Task NormalAsksAsBefore()
    {
        Assert.False((await Read(Outside)).Ok);
        Assert.False((await Write("new.txt", "x")).Ok);

        Assert.Equal(1, asks);
        Assert.Equal(1, confirms);
        Assert.False(File.Exists(Path.Combine(temp.Root, "new.txt")));
    }

    [Fact]
    public async Task AllowReadsReadsOutsideWithoutAskingButStillAsksForChanges()
    {
        tools.Policy.Mode = PermissionMode.AllowReads;

        ToolResult read = await Read(Outside);
        ToolResult write = await Write("new.txt", "x");

        Assert.True(read.Ok, read.Text);
        Assert.Contains("outside", read.Text);
        Assert.StartsWith("auto-allowed · ", read.Summary);
        Assert.False(write.Ok);
        Assert.Equal(0, asks);
        Assert.Equal(1, confirms);
    }

    [Fact]
    public async Task AnAutoAllowedReadIsForThatCallOnly()
    {
        tools.Policy.Mode = PermissionMode.AllowReads;
        Assert.True((await Read(Outside)).Ok);

        tools.Policy.Mode = PermissionMode.Normal;
        Assert.False((await Read(Outside)).Ok);
        Assert.Equal(1, asks);
    }

    [Fact]
    public async Task AllowReadWriteChangesInsideAndOutsideWithoutAsking()
    {
        tools.Policy.Mode = PermissionMode.AllowReadWrite;

        ToolResult inside = await Write("new.txt", "made\n");
        ToolResult outside = await Write(Path.Combine(other.Root, "c.txt"), "there\n");
        ToolResult read = await Read(Outside);

        Assert.True(inside.Ok, inside.Text);
        Assert.True(outside.Ok, outside.Text);
        Assert.True(read.Ok, read.Text);
        Assert.Equal("made\n", File.ReadAllText(Path.Combine(temp.Root, "new.txt")));
        Assert.Equal("there\n", File.ReadAllText(Path.Combine(other.Root, "c.txt")));
        Assert.StartsWith("auto-allowed · ", inside.Summary);
        Assert.Equal(0, asks);
        Assert.Equal(0, confirms);
    }

    [Fact]
    public async Task AllowAllAllowsWithNobodyToAsk()
    {
        tools.Ask = null;
        tools.Confirm = null;
        tools.Policy.Mode = PermissionMode.AllowAll;

        Assert.True((await Read(Outside)).Ok);
        Assert.True((await Write("new.txt", "x")).Ok);
    }

    [Fact]
    public async Task GrantsFromThisSessionNeedNoNote()
    {
        tools.Confirm = (_, _) => {
            ++confirms;
            return Task.FromResult(Approval.Always);
        };
        await Write("one.txt", "1");
        tools.Policy.Mode = PermissionMode.AllowReadWrite;

        ToolResult result = await Write("two.txt", "2");

        Assert.True(result.Ok);
        Assert.DoesNotContain("auto-allowed", result.Summary);
        Assert.Equal(1, confirms);
    }

    [Fact]
    public async Task AutoFallsBackToTheUserWhenTheJudgeSaysNo()
    {
        var judge = new FakeJudge(new JudgeVerdict(false, "not asked for"));
        tools.Policy.Mode = PermissionMode.Auto;
        tools.Policy.Judge = judge;

        ToolResult result = await Write("new.txt", "x");

        Assert.False(result.Ok);
        Assert.Equal(1, confirms);
        PermissionRequest request = Assert.Single(judge.Asked);
        Assert.Equal(PermissionKind.Write, request.Kind);
        Assert.Contains("new.txt", request.Details);
        Assert.Contains("+ x", request.Details);
    }

    [Fact]
    public async Task AutoGoesOnWhenTheJudgeAllows()
    {
        tools.Policy.Mode = PermissionMode.Auto;
        tools.Policy.Judge = new FakeJudge(new JudgeVerdict(true, "asked for"));

        ToolResult result = await Read(Outside);

        Assert.True(result.Ok, result.Text);
        Assert.StartsWith("auto-allowed by the judge: asked for · ", result.Summary);
        Assert.Equal(0, asks);
    }
}

public class ModelJudgeTests
{
    [Theory]
    [InlineData("ALLOW: the user asked to create it", true, "the user asked to create it")]
    [InlineData("deny - touches ~/.ssh", false, "touches ~/.ssh")]
    [InlineData("**ALLOW**: fine", true, "fine")]
    [InlineData("Let me think.\nDENY: unrelated", false, "unrelated")]
    [InlineData("ALLOW", true, "no reason given")]
    public void ReadsTheVerdict(string answer, bool allow, string reason) =>
        Assert.Equal(new JudgeVerdict(allow, reason), ModelJudge.Parse(answer));

    [Theory]
    [InlineData("")]
    [InlineData("I think it's fine.")]
    [InlineData("ALLOW: maybe\nDENY: or not")]
    [InlineData("ALLOWED to say: yes")]
    public void UnclearAnswersAreUnsure(string answer) => Assert.Null(ModelJudge.Parse(answer));

    [Fact]
    public async Task AsksTheModelWithTheRequestAndTheRecentConversation()
    {
        var connection = new FakeConnection("ALLOW: the user wants the file");
        IReadOnlyList<ChatMessage> recent = [
            new(ChatRole.User, "please create hello.txt"),
            new(ChatRole.Assistant, "", [new ToolCall("1", "write_file", "{\"path\":\"hello.txt\"}")]),
        ];
        var judge = new ModelJudge(() => connection, () => recent);

        JudgeVerdict? verdict = await judge.JudgeAsync(new PermissionRequest(PermissionKind.Write, "write_file", "Change hello.txt\n+ hi"), default);

        Assert.Equal(new JudgeVerdict(true, "the user wants the file"), verdict);
        IReadOnlyList<ChatMessage> sent = Assert.Single(connection.Calls);
        Assert.Equal(ChatRole.System, sent[0].Role);
        Assert.Contains("ALLOW", sent[0].Content);
        Assert.Contains("please create hello.txt", sent[1].Content);
        Assert.Contains("[calls write_file", sent[1].Content);
        Assert.Contains("Change hello.txt\n+ hi", sent[1].Content);
        Assert.Null(Assert.Single(connection.Tools));
    }

    [Fact]
    public async Task AFailedRequestIsUnsure()
    {
        var connection = new FakeConnection("ALLOW: x") { FailWith = new ConnectionException("down") };
        var judge = new ModelJudge(() => connection, () => []);

        Assert.Null(await judge.JudgeAsync(new PermissionRequest(PermissionKind.Read, "read_file", "x"), default));
    }

    [Fact]
    public void OnlyTheLastMessagesGoAndLongOnesAreCut()
    {
        var conversation = Enumerable.Range(0, 20).Select(i => new ChatMessage(ChatRole.User, $"message {i} " + new string('x', 3000))).ToList();

        string sent = ModelJudge.Messages(new PermissionRequest(PermissionKind.Read, "read_file", "x"), conversation)[1].Content;

        Assert.DoesNotContain("message 11 ", sent);
        Assert.Contains("message 12 ", sent);
        Assert.Contains("message 19 ", sent);
        Assert.True(sent.Length < ModelJudge.RecentMessages * (ModelJudge.MaxMessageChars + 100) + 1000);
    }
}

public class PermissionSettingsTests
{
    [Fact]
    public void TheJudgeUsesTheChatsConnectionByDefault()
    {
        var chat = new LocalOpenAiConnection { Url = "http://a:1", Model = "m" };
        Assert.Same(chat, new PermissionOptions().JudgeConnection(chat));
    }

    [Fact]
    public void TheJudgeMayHaveItsOwnModel()
    {
        var chat = new LocalOpenAiConnection { Url = "http://a:1", Model = "m" };

        var judge = Assert.IsType<LocalOpenAiConnection>(new PermissionOptions { JudgeModel = "small" }.JudgeConnection(chat));

        Assert.Equal("http://a:1", judge.Url);
        Assert.Equal("small", judge.Model);
    }

    [Theory]
    [InlineData("", "sk-1")]
    [InlineData("http://a:1/v1/", "sk-1")]
    // Another server never gets the chat's key.
    [InlineData("http://judge:2", "")]
    public void TheJudgeKeepsTheChatsKeyOnlyOnTheSameServer(string judgeUrl, string key)
    {
        var chat = new LocalOpenAiConnection { Url = "http://a:1", Model = "m", ApiKey = "sk-1" };

        var judge = Assert.IsType<LocalOpenAiConnection>(
            new PermissionOptions { JudgeUrl = judgeUrl, JudgeModel = "small" }.JudgeConnection(chat));

        Assert.Equal(key, judge.ApiKey);
    }

    [Fact]
    public void TheModeAndJudgeAreSaved()
    {
        string path = Path.Combine(Path.GetTempPath(), "hxtcode-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try {
            var settings = new Settings();
            settings.Permissions.Mode = PermissionMode.AllowReadWrite;
            settings.Permissions.JudgeUrl = "http://judge:2";
            settings.Save(path);

            Assert.Contains("\"AllowReadWrite\"", File.ReadAllText(path));
            Settings loaded = Settings.Load(path);
            Assert.Equal(PermissionMode.AllowReadWrite, loaded.Permissions.Mode);
            Assert.Equal("http://judge:2", loaded.Permissions.JudgeUrl);
        }
        finally {
            File.Delete(path);
        }
    }

    [Fact]
    public void OldSettingsStartInNormal() =>
        Assert.Equal(PermissionMode.Normal, new Settings().Permissions.Mode);
}

// The judge reads the running turn too: the prompt and the tool call it judges.
public class RecentConversationTests
{
    [Fact]
    public async Task TheRunningTurnIsInRecent()
    {
        IReadOnlyList<ChatMessage>? seen = null;
        ChatSession? session = null;
        var tools = new ToolBox([new PeekTool(() => seen = session!.Recent())]);
        session = new ChatSession(tools);
        var connection = new FakeConnection {
            Script = [
                [ChatChunk.ToolUse(new ToolCall("1", "peek", "{}"))],
                [ChatChunk.Answer("done")],
            ],
        };

        await Streams.Collect(session.SendAsync(connection, "look"));

        Assert.NotNull(seen);
        Assert.Equal("look", seen[0].Content);
        Assert.Equal("peek", seen[1].ToolCalls![0].Name);
        Assert.Equal(4, session.Recent().Count);
    }

    private sealed class PeekTool(Action peek) : ITool
    {
        public ToolSpec Spec { get; } = new("peek", "", new JsonObject());
        public string Title(JsonObject arguments) => "Peek";
        public ToolResult Run(JsonObject arguments, CancellationToken cancel)
        {
            peek();
            return new ToolResult("ok", "ok", true);
        }
    }
}
