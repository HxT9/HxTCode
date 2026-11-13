namespace HxTCode.Tests;

public class HelpTests
{
    [Theory]
    [InlineData("/help", Command.Help)]
    [InlineData(" /HELP ", Command.Help)]
    [InlineData("/help x", Command.Unknown)]
    public void HelpIsACommand(string text, Command command) => Assert.Equal(command, Commands.Parse(text));

    [Fact]
    public void ItListsEveryCommandWithItsArguments()
    {
        string help = Help.Text();

        foreach (var (name, arguments, description, _) in Commands.All) {
            Assert.Contains($"`/{name}{(arguments.Length > 0 ? " " + arguments : "")}`", help);
            Assert.Contains(description, help);
        }
    }

    [Fact]
    public void ItSaysTheKeysAndHowToAddYourOwn()
    {
        string help = Help.Text();

        foreach (string part in new[] { "Esc", "Shift+Up", "Shift+Tab", "Alt+V", "@path", "!command", ".hxtcode/commands", "$ARGUMENTS", "HXTCODE.md" })
            Assert.Contains(part, help);
    }
}

public class WelcomeInfoTests
{
    [Theory]
    [InlineData("1.0.0+dd9970f0123456789", "1.0.0 (dd9970f)")]
    [InlineData("1.2.3+abc", "1.2.3 (abc)")]
    [InlineData("1.0.0", "1.0.0")]
    [InlineData(null, "?")]
    public void TheVersionHasAShortCommit(string? informational, string shown) =>
        Assert.Equal(shown, WelcomeInfo.Version(informational));

    [Fact]
    public void NothingSavedSaysSo() =>
        Assert.Equal("no saved conversations here yet", WelcomeInfo.Resume([]));

    [Fact]
    public void SavedOnesGiveTheCountAndTheLast()
    {
        var sessions = new List<SessionInfo> {
            new("b", "Fix the login page so it stops looping forever", new DateTime(2026, 11, 3, 14, 5, 0), 12),
            new("a", "older", new DateTime(2026, 11, 1, 9, 0, 0), 3),
        };

        // The date as the /resume list writes it (the month in the user's language).
        Assert.Equal($"2 saved, last \"Fix the login page so it stop…\" ({sessions[0].Updated:dd MMM HH:mm}): /resume",
            WelcomeInfo.Resume(sessions));
    }

    [Fact]
    public void TheBoxSaysVersionFolderResumeAndHelp()
    {
        var rows = WelcomeInfo.Rows("1.0.0", "~/code", []);

        Assert.Equal(["Version", "Folder", "Resume", "Help"], rows.Select(r => r.Label));
        Assert.Equal("~/code", rows[1].Text);
        Assert.Contains("/help", rows[3].Text);
    }
}
