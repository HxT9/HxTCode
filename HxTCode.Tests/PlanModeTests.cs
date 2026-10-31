using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

public sealed class PlanModeTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().With("a.txt", "hello\n");
    private readonly ToolBox box;
    // What the user answers about a plan, and the plans shown.
    private Approval answer = Approval.Once;
    private readonly List<string> plans = [];

    public PlanModeTests()
    {
        box = ToolBox.Coding(temp.Workspace);
        box.ApprovePlan = (plan, _) => {
            plans.Add(plan);
            return Task.FromResult(answer);
        };
        // Changes are always allowed when asked, so a refusal can only come from plan mode.
        box.Confirm = (_, _) => Task.FromResult(Approval.Once);
    }

    public void Dispose() => temp.Dispose();

    private static readonly ToolCall Plan = new("p1", "exit_plan_mode", """{"plan":"1. Change a.txt"}""");
    private static readonly ToolCall Write = new("w1", "write_file", """{"path":"a.txt","content":"bye\n"}""");

    private IEnumerable<string> Names => box.Specs.Select(s => s.Name);

    [Fact]
    public void PlanModeOffersOnlyToolsThatLookAndExitPlanMode()
    {
        Assert.DoesNotContain("exit_plan_mode", Names);
        Assert.Contains("edit_file", Names);

        box.PlanMode = true;

        Assert.Equal(["read_file", "glob", "grep", "exit_plan_mode"], Names);
    }

    // The newer tools: what only looks (job output, the web, the todo list) stays; commands and
    // monitors don't.
    [Fact]
    public void PlanModeKeepsTheOtherToolsThatLook()
    {
        var jobs = new Jobs();
        var full = ToolBox.Coding(temp.Workspace, jobs: jobs, monitors: new Monitors((_, _) => { }),
            search: () => new DuckDuckGoSearch());
        full.Add([new TodoWriteTool()]);

        full.PlanMode = true;

        var names = full.Specs.Select(s => s.Name).ToList();
        Assert.Equal(["read_file", "glob", "grep", "exit_plan_mode", "command_output", "web_fetch", "web_search", "todo_write"], names);
    }

    [Fact]
    public async Task ACommandInPlanModeIsRefused()
    {
        int asked = 0;
        box.ConfirmCommand = (_, _) => {
            ++asked;
            return Task.FromResult(Approval.Once);
        };
        box.PlanMode = true;

        ToolResult result = await box.RunAsync(new ToolCall("c1", "run_command", "{\"command\":\"echo hi\"}"));

        Assert.False(result.Ok);
        Assert.Contains("Plan mode is on: run_command can't be used", result.Text);
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task AChangeInPlanModeIsRefusedAndTheFileStays()
    {
        box.PlanMode = true;

        ToolResult result = await box.RunAsync(Write);

        Assert.False(result.Ok);
        Assert.Contains("Plan mode is on: write_file can't be used", result.Text);
        Assert.Equal("hello\n", File.ReadAllText(Path.Combine(temp.Root, "a.txt")));
    }

    [Fact]
    public async Task ExitPlanModeOutsidePlanModeIsRefused()
    {
        ToolResult result = await box.RunAsync(Plan);

        Assert.False(result.Ok);
        Assert.Empty(plans);
    }

    [Fact]
    public async Task YesShowsThePlanAndEndsPlanMode()
    {
        box.PlanMode = true;
        int changed = 0;
        box.PlanModeChanged += () => ++changed;

        ToolResult result = await box.RunAsync(Plan);

        Assert.True(result.Ok);
        Assert.Equal("approved", result.Summary);
        Assert.Equal(["1. Change a.txt"], plans);
        // The card shows it after the question is gone.
        Assert.EndsWith("The plan:\n1. Change a.txt", result.Text);
        Assert.False(box.PlanMode);
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task YesAndAllowAllMakesChangesWithoutAsking()
    {
        box.PlanMode = true;
        answer = Approval.Always;
        int asked = 0;
        box.Confirm = (_, _) => {
            ++asked;
            return Task.FromResult(Approval.Deny);
        };

        ToolResult plan = await box.RunAsync(Plan);
        ToolResult write = await box.RunAsync(Write);

        Assert.Equal("approved, all changes allowed", plan.Summary);
        Assert.True(write.Ok);
        Assert.Equal(0, asked);
        Assert.Equal("bye\n", File.ReadAllText(Path.Combine(temp.Root, "a.txt")));
    }

    [Fact]
    public async Task NoKeepsPlanning()
    {
        box.PlanMode = true;
        answer = Approval.Deny;

        ToolResult result = await box.RunAsync(Plan);

        Assert.True(result.Ok);
        Assert.Equal("keep planning", result.Summary);
        Assert.Contains("wait for their message", result.Text);
        Assert.True(box.PlanMode);
    }

    [Fact]
    public async Task APlanNeedsText()
    {
        box.PlanMode = true;

        ToolResult result = await box.RunAsync(new ToolCall("p1", "exit_plan_mode", "{}"));

        Assert.False(result.Ok);
        Assert.Empty(plans);
        Assert.True(box.PlanMode);
    }

    [Fact]
    public void TheSystemPromptSaysSoInPlanMode()
    {
        Assert.Equal("base", PlanMode.SystemPrompt("base", planning: false));
        Assert.Equal("base\n\n" + PlanMode.Prompt, PlanMode.SystemPrompt("base", planning: true));
        Assert.Equal(PlanMode.Prompt, PlanMode.SystemPrompt(null, planning: true));
        Assert.Null(PlanMode.SystemPrompt(null, planning: false));
    }

    // The model plans, the user says yes, and the next request has every tool and the usual prompt.
    [Fact]
    public async Task AnApprovedPlanGoesOnWithAllToolsInTheSameTurn()
    {
        box.PlanMode = true;
        var session = new ChatSession(box, "be useful");
        var connection = new FakeConnection {
            Script = [
                [ChatChunk.ToolUse(Write)],
                [ChatChunk.ToolUse(Plan)],
                [ChatChunk.ToolUse(Write with { Id = "w2" })],
                [ChatChunk.Answer("done")],
            ],
        };

        await foreach (ChatChunk _ in session.SendAsync(connection, "change a.txt")) { }

        Assert.Contains(PlanMode.Prompt, connection.Calls[0][0].Content);
        Assert.DoesNotContain(connection.Tools[0]!, s => s.Name == "write_file");
        Assert.StartsWith("Error: Plan mode is on", connection.Calls[1][^1].Content);
        Assert.Equal("be useful", connection.Calls[2][0].Content);
        Assert.Contains(connection.Tools[2]!, s => s.Name == "write_file");
        Assert.DoesNotContain(connection.Tools[2]!, s => s.Name == "exit_plan_mode");
        Assert.Equal("bye\n", File.ReadAllText(Path.Combine(temp.Root, "a.txt")));
    }

    [Fact]
    public void PlanIsACommand() => Assert.Equal(Command.Plan, Commands.Parse(" /plan "));
}
