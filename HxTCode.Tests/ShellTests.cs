using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

public class ShellCommandTests
{
    [Theory]
    [InlineData("!dir", "dir")]
    [InlineData("  !  git status ", "git status")]
    [InlineData("!", "")]
    public void BangStartsACommand(string text, string command)
    {
        Assert.Equal(command, Shell.Command(text));
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("say !hi")]
    [InlineData("/settings")]
    public void AnythingElseIsNot(string text)
    {
        Assert.Null(Shell.Command(text));
    }

    [Fact]
    public void ABangIsNotASlashCommand()
    {
        Assert.Equal(Command.None, Commands.Parse("!dir"));
    }

    [Fact]
    public void TheModelSeesWhereItRan()
    {
        Assert.Contains("in the project folder", Shell.ForModel(new ShellRun("dir", "", 0)));
        Assert.Contains(Path.Combine("proj", "src"), Shell.ForModel(new ShellRun("dir", "", 0, Path.Combine("proj", "src"))));
    }

    [Fact]
    public void TheModelSeesTheCommandItsExitCodeAndItsOutput()
    {
        string text = Shell.ForModel(new ShellRun("git status", "clean\n", 1));

        Assert.Contains("git status", text);
        Assert.Contains("exit code 1", text);
        Assert.Contains("clean", text);
    }
}

public sealed class ShellRunTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().With("marker.txt", "x").With(Path.Combine("sub", "inner.txt"), "y");

    public void Dispose() => temp.Dispose();

    private static readonly bool Windows = OperatingSystem.IsWindows();

    [Fact]
    public async Task OutputAndExitCodeComeBack()
    {
        ShellRun run = await Shell.RunAsync("echo hello", temp.Root);

        Assert.Equal("echo hello", run.Command);
        Assert.Contains("hello", run.Output);
        Assert.Equal(0, run.ExitCode);
    }

    [Fact]
    public async Task AFailingCommandKeepsItsExitCode()
    {
        ShellRun run = await Shell.RunAsync(Windows ? "exit /b 3" : "exit 3", temp.Root);

        Assert.Equal(3, run.ExitCode);
    }

    [Fact]
    public async Task ErrorsAreInTheOutputToo()
    {
        ShellRun run = await Shell.RunAsync("echo oops 1>&2", temp.Root);

        Assert.Contains("oops", run.Output);
    }

    [Fact]
    public async Task ItRunsInTheProjectFolder()
    {
        ShellRun run = await Shell.RunAsync(Windows ? "dir /b" : "ls", temp.Root);

        Assert.Contains("marker.txt", run.Output);
    }

    [Fact]
    public async Task ItSaysWhereItRanAndWhereItEnded()
    {
        ShellRun run = await Shell.RunAsync("cd sub", temp.Root);

        Assert.Equal(temp.Root, run.Folder);
        Assert.Equal(Path.Combine(temp.Root, "sub"), run.EndedIn, ignoreCase: Windows);
        Assert.Equal("", run.Output);
    }

    [Fact]
    public async Task ItRunsWhereItIsTold()
    {
        ShellRun run = await Shell.RunAsync(Windows ? "dir /b" : "ls", Path.Combine(temp.Root, "sub"));

        Assert.Contains("inner.txt", run.Output);
    }

    [Fact]
    public async Task FindingWhereItEndedKeepsTheExitCode()
    {
        ShellRun run = await Shell.RunAsync(Windows ? "dir nosuchfile" : "ls nosuchfile", temp.Root);

        Assert.NotEqual(0, run.ExitCode);
        Assert.NotNull(run.EndedIn);
    }

    [Fact]
    public async Task LoopsAndBracketsRunAsTyped()
    {
        ShellRun loop = await Shell.RunAsync(Windows ? "for %i in (a b) do @echo %i" : "for i in a b; do echo $i; done", temp.Root);
        ShellRun brackets = await Shell.RunAsync("echo (hi)", temp.Root);

        Assert.Equal("a\nb\n", loop.Output);
        Assert.NotNull(loop.EndedIn);
        Assert.Equal(Windows ? "(hi)\n" : "", Windows ? brackets.Output : "");
    }

    [Fact]
    public async Task OutputIsShownWhileItRuns()
    {
        var pieces = new List<string>();

        await Shell.RunAsync("echo one", temp.Root, piece => { lock (pieces) pieces.Add(piece); });

        Assert.Contains("one", string.Concat(pieces));
    }

    [Fact]
    public async Task ItCantWaitForInput()
    {
        // stdin is closed: a command that reads it ends instead of hanging.
        ShellRun run = await Shell.RunAsync(Windows ? "findstr x" : "cat", temp.Root).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.NotNull(run);
    }

    [Fact]
    public async Task StoppingKillsIt()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        var started = DateTime.UtcNow;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Shell.RunAsync(Windows ? "ping -n 30 127.0.0.1 >nul" : "sleep 30", temp.Root, cancel: cancel.Token));

        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(10));
    }

    // Regression: a ping with its output shown went on for about 10 s after Esc.
    [Fact]
    public async Task StoppingACommandThatTalksIsQuick()
    {
        using var cancel = new CancellationTokenSource();
        var lines = 0;
        Task<ShellRun> run = Shell.RunAsync(Windows ? "ping -n 20 127.0.0.1" : "for i in $(seq 20); do echo $i; sleep 1; done",
            temp.Root, _ => Interlocked.Increment(ref lines), cancel.Token);
        await Task.Delay(2000);
        int before = lines;

        var stopped = DateTime.UtcNow;
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.True(DateTime.UtcNow - stopped < TimeSpan.FromSeconds(1), $"took {DateTime.UtcNow - stopped}");
        Assert.True(lines <= before + 1, $"{lines - before} lines after the stop");
    }

    [Fact]
    public async Task LongOutputIsCut()
    {
        string command = Windows ? "for /l %i in (1,1,20000) do @echo line %i" : "seq 1 20000 | sed 's/^/line /'";

        ShellRun run = await Shell.RunAsync(command, temp.Root);

        Assert.True(run.Output.Length <= Shell.MaxOutput + 100);
        Assert.Contains("output cut", run.Output);
        Assert.Contains("line 20000", run.Output);
    }

    [Fact]
    public async Task EveryLineIsPassedOnEvenWhenTheOutputIsCut()
    {
        string command = Windows ? "for /l %i in (1,1,20000) do @echo line %i" : "seq 1 20000 | sed 's/^/line /'";
        int lines = 0;

        await Shell.RunAsync(command, temp.Root, _ => ++lines);

        Assert.Equal(20000, lines);
    }
}

public sealed class ShellFolderTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().With(Path.Combine("sub", "a.txt"), "x");
    private string Sub => Path.Combine(temp.Root, "sub");

    public void Dispose() => temp.Dispose();

    [Fact]
    public void ACdInsideTheProjectSticks()
    {
        Assert.Equal((Sub, false), Shell.NextFolder(temp.Root, Sub, temp.Workspace));
    }

    [Fact]
    public void ACdOutsideGoesBackToTheProject()
    {
        Assert.Equal((temp.Root, true), Shell.NextFolder(Sub, Path.GetDirectoryName(temp.Root), temp.Workspace));
    }

    [Fact]
    public void NotKnowingWhereItEndedKeepsTheFolder()
    {
        Assert.Equal((Sub, false), Shell.NextFolder(Sub, null, temp.Workspace));
    }

    [Fact]
    public void AFolderThatIsGoneGoesBackToTheProject()
    {
        string gone = Path.Combine(temp.Root, "gone");

        Assert.Equal((temp.Root, true), Shell.NextFolder(temp.Root, gone, temp.Workspace));
        Assert.Equal((temp.Root, true), Shell.NextFolder(gone, null, temp.Workspace));
    }
}

public sealed class ChatSessionShellTests : IDisposable
{
    private readonly TempWorkspace temp = new();

    public void Dispose() => temp.Dispose();

    [Fact]
    public void ARunJoinsTheConversationAndIsReported()
    {
        var session = new ChatSession();
        var added = new List<SessionEntry>();
        session.Added += added.Add;
        var run = new ShellRun("dir", "a.txt\n", 0);

        session.AddShell(run);

        Assert.Equal(ChatRole.User, session.Messages[0].Role);
        Assert.Equal(Shell.ForModel(run), session.Messages[0].Content);
        Assert.Equal(run, Assert.Single(added).Shell);
    }

    [Fact]
    public async Task TheNextPromptIsSentInTheSameUserMessage()
    {
        // Chat templates want user and assistant to take turns.
        var session = new ChatSession();
        session.AddShell(new ShellRun("dir", "a.txt\n", 0));
        var connection = new FakeConnection("It has a.txt.");

        await foreach (ChatChunk _ in session.SendAsync(connection, "what's here?")) { }

        ChatMessage sent = Assert.Single(connection.Calls[0]);
        Assert.Contains("a.txt", sent.Content);
        Assert.EndsWith("what's here?", sent.Content);
    }

    [Fact]
    public void ARunIsSavedAndComesBack()
    {
        var store = new SessionStore(temp.Root, temp.Root);
        var run = new ShellRun("git log", "abc first\n", 0, Path.Combine(temp.Root, "src"));
        var session = new ChatSession();
        session.Added += entry => store.Append("s1", entry);

        session.AddShell(run);

        SessionEntry loaded = Assert.Single(store.Load("s1"));
        Assert.Equal(run, loaded.Shell);
        Assert.Equal(Shell.ForModel(run), loaded.Message.Content);
    }
}
