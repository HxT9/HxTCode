namespace HxTCode.Tests;

public class HomeTests
{
    [Fact]
    public void WithoutTheVariableEverythingIsInTheUsersHxTCodeFolder()
    {
        Assert.Equal(Path.Combine("user", ".HxTCode", "settings.json"), Home.SettingsPath(null, "user"));
        Assert.Equal(Path.Combine("user", ".HxTCode", "mcp.json"), Home.McpPath(null, "user"));
        Assert.Equal(Path.Combine("user", ".HxTCode"), Home.SessionsRoot(null, "user"));
    }

    [Fact]
    public void TheVariableKeepsEverythingInOneFolder()
    {
        Assert.Equal(Path.Combine("t", "settings.json"), Home.SettingsPath("t", "user"));
        Assert.Equal("t", Home.SessionsRoot("t", "user"));
    }

    [Fact]
    public void AnEmptyVariableIsIgnored() =>
        Assert.Equal(Path.Combine("user", ".HxTCode"), Home.SessionsRoot("", "user"));

    [Fact]
    public void TheOldAppDataFilesAreBroughtOverOnce()
    {
        string root = Path.Combine(Path.GetTempPath(), "hxt-home-" + Guid.NewGuid().ToString("N"));
        try {
            string user = Path.Combine(root, "user"), appData = Path.Combine(root, "app");
            Directory.CreateDirectory(Path.Combine(appData, "HxTCode"));
            File.WriteAllText(Path.Combine(appData, "HxTCode", "settings.json"), "old settings");
            File.WriteAllText(Path.Combine(appData, "HxTCode", "mcp.json"), "old mcp");
            Directory.CreateDirectory(Path.Combine(user, ".HxTCode"));
            File.WriteAllText(Path.Combine(user, ".HxTCode", "mcp.json"), "new mcp");

            Home.BringOld(null, user, appData);

            Assert.Equal("old settings", File.ReadAllText(Home.SettingsPath(null, user)));
            // What is already in the new place stays.
            Assert.Equal("new mcp", File.ReadAllText(Home.McpPath(null, user)));
            // The old files stay too, as they were.
            Assert.Equal("old settings", File.ReadAllText(Path.Combine(appData, "HxTCode", "settings.json")));
        }
        finally {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void WithTheVariableNothingIsBroughtOver()
    {
        string root = Path.Combine(Path.GetTempPath(), "hxt-home-" + Guid.NewGuid().ToString("N"));
        try {
            string user = Path.Combine(root, "user"), appData = Path.Combine(root, "app"), home = Path.Combine(root, "t");
            Directory.CreateDirectory(Path.Combine(appData, "HxTCode"));
            File.WriteAllText(Path.Combine(appData, "HxTCode", "settings.json"), "old settings");

            Home.BringOld(home, user, appData);

            Assert.False(File.Exists(Home.SettingsPath(home, user)));
            Assert.False(Directory.Exists(Path.Combine(user, ".HxTCode")));
        }
        finally {
            Directory.Delete(root, true);
        }
    }
}
