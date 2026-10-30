namespace HxTCode.Tests;

public class HomeTests
{
    [Fact]
    public void WithoutTheVariableTheUsualPlacesAreUsed()
    {
        Assert.Equal(Path.Combine("app", "HxTCode", "settings.json"), Home.SettingsPath(null, "app"));
        Assert.Equal(Path.Combine("user", ".HxTCode"), Home.SessionsRoot(null, "user"));
    }

    [Fact]
    public void TheVariableKeepsEverythingInOneFolder()
    {
        Assert.Equal(Path.Combine("t", "settings.json"), Home.SettingsPath("t", "app"));
        Assert.Equal("t", Home.SessionsRoot("t", "user"));
    }

    [Fact]
    public void AnEmptyVariableIsIgnored() =>
        Assert.Equal(Path.Combine("user", ".HxTCode"), Home.SessionsRoot("", "user"));
}
