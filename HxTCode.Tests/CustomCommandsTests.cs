namespace HxTCode.Tests;

public sealed class CustomCommandsTests : IDisposable
{
    private readonly TempWorkspace project = new();
    private readonly TempWorkspace user = new();

    public void Dispose()
    {
        project.Dispose();
        user.Dispose();
    }

    private TempWorkspace ProjectCommand(string name, string text) => project.With(Path.Combine(".hxtcode", "commands", name + ".md"), text);

    private TempWorkspace UserCommand(string name, string text) => user.With(name + ".md", text);

    private IReadOnlyList<CustomCommand> Load() => CustomCommands.Load(project.Root, user.Root);

    private static CustomCommand Own(string body) => new("c", "", body, true);

    [Fact]
    public void CommandsComeFromTheProjectAndTheUser()
    {
        ProjectCommand("review", "Review the diff.");
        UserCommand("explain", "Explain it.");
        user.With("notes.txt", "not a command");

        var commands = Load();

        Assert.Equal(["explain", "review"], commands.Select(c => c.Name));
        Assert.False(commands[0].Project);
        Assert.True(commands[1].Project);
        Assert.Equal("Review the diff.", commands[1].Body);
    }

    [Fact]
    public void NoFoldersNoCommands()
    {
        Assert.Empty(CustomCommands.Load(Path.Combine(project.Root, "nope"), Path.Combine(user.Root, "nope")));
    }

    [Fact]
    public void TheProjectsCommandWinsOverTheUsers()
    {
        ProjectCommand("review", "project one");
        UserCommand("Review", "user one");

        CustomCommand review = Assert.Single(Load());

        Assert.Equal("project one", review.Body);
    }

    [Fact]
    public void BuiltInCommandsCantBeReplaced()
    {
        ProjectCommand("clear", "not clearing");
        UserCommand("Settings", "no settings");
        ProjectCommand("two words", "a name with a space");

        Assert.Empty(Load());
    }

    [Fact]
    public void TheFrontmatterGivesTheDescription()
    {
        ProjectCommand("review", "---\ndescription: Review the changes\nmodel: ignored\n---\n\nLook at $ARGUMENTS.\n");

        CustomCommand review = Assert.Single(Load());

        Assert.Equal("Review the changes", review.Description);
        Assert.Equal("Look at $ARGUMENTS.", review.Body);
    }

    [Theory]
    [InlineData("---\r\ndescription: \"Quoted\"\r\n---\r\nBody", "Quoted", "Body")]
    [InlineData("No frontmatter\n---\nhere", "", "No frontmatter\n---\nhere")]
    [InlineData("---\ndescription: never closed\nBody", "", "---\ndescription: never closed\nBody")]
    [InlineData("---\n---\nBody", "", "Body")]
    public void Frontmatter(string text, string description, string body)
    {
        Assert.Equal((description, body), CustomCommands.Frontmatter(text));
    }

    [Fact]
    public void ArgumentsGoWhereTheBodySays()
    {
        Assert.Equal("Fix bug 12 in App.cs", Own("Fix $ARGUMENTS").Expand(" bug 12 in App.cs "));
        Assert.Equal("Move a.cs to b/", Own("Move $1 to $2").Expand("a.cs b/"));
        Assert.Equal("Rename my file to x", Own("Rename $1 to $2").Expand("\"my file\" x"));
    }

    [Fact]
    public void MissingArgumentsAreEmpty()
    {
        Assert.Equal("Compare a with .", Own("Compare $1 with $2.").Expand("a"));
        Assert.Equal("Fix ", Own("Fix $ARGUMENTS").Expand(""));
    }

    [Fact]
    public void ArgumentsAreNotExpandedTwice()
    {
        Assert.Equal("say $1", Own("say $ARGUMENTS").Expand("$1"));
    }

    [Fact]
    public void ABodyWithoutPlaceholdersGetsTheArgumentsAtTheEnd()
    {
        Assert.Equal("Review the diff.\n\nfocus on tests", Own("Review the diff.\n").Expand("focus on tests"));
        Assert.Equal("Review the diff.\n", Own("Review the diff.\n").Expand(""));
    }

    [Theory]
    [InlineData("/review", "review", "")]
    [InlineData("  /review  some  args ", "review", "some  args")]
    [InlineData("/review\nnext line", "review", "next line")]
    public void ParseSplitsTheNameFromTheArguments(string text, string name, string arguments)
    {
        Assert.Equal((name, arguments), CustomCommands.Parse(text));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("review")]
    [InlineData("")]
    public void ParseIgnoresNonCommands(string text)
    {
        Assert.Null(CustomCommands.Parse(text));
    }

    [Fact]
    public void FindLooksUpTheName()
    {
        ProjectCommand("review", "x");
        var commands = Load();

        Assert.Equal("review", CustomCommands.Find(commands, "/Review now")?.Name);
        Assert.Null(CustomCommands.Find(commands, "/other"));
        Assert.Null(CustomCommands.Find(commands, "review"));
    }

    [Fact]
    public void TheSuggestionsListBuiltInsThenOwnCommands()
    {
        ProjectCommand("review", "---\ndescription: Review the diff\n---\nx");
        UserCommand("explain", "explain $1");

        var suggestions = CustomCommands.Suggestions(Load());

        Assert.Equal(Commands.All.Select(c => (c.Name, c.Arguments, c.Description)), suggestions.Take(Commands.All.Count));
        // An own command that puts its arguments in its text shows "[args]".
        Assert.Equal([("explain", "[args]", "(user)"), ("review", "", "Review the diff (project)")], suggestions.Skip(Commands.All.Count));
    }

    [Fact]
    public void ACommandWithArgumentsIsNoBuiltIn()
    {
        // "/review x" isn't a built-in: the app then looks for a command file.
        Assert.Equal(Command.Unknown, Commands.Parse("/review x"));
    }

    [Fact]
    public void TheUsersCommandsLiveInTheHomeFolder()
    {
        Assert.Equal(Path.Combine("user", ".HxTCode", "commands"), Home.CommandsFolder(null, "user"));
        Assert.Equal(Path.Combine("t", "commands"), Home.CommandsFolder("t", "user"));
    }

    // The model is told how to make a command when the user asks for one: where and in what form.
    [Fact]
    public void TheModelIsToldHowToMakeOne()
    {
        string text = CustomCommands.ForModel(Path.Combine("home", "commands"));

        Assert.Contains(Path.Combine(".hxtcode", "commands", "<name>.md"), text);
        Assert.Contains(Path.Combine("home", "commands", "<name>.md"), text);
        Assert.Contains("description:", text);
        Assert.Contains("$ARGUMENTS", text);
        Assert.Contains("$1", text);
    }
}
