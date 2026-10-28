using HxTCode.Connections;

namespace HxTCode.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string dir = Path.Combine(Path.GetTempPath(), "HxTCodeTests", Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(dir, "nested", "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(dir))
            Directory.Delete(dir, recursive: true);
    }

    [Fact]
    public void DefaultsToLocalOllama()
    {
        var connection = Assert.IsType<LocalOpenAiConnection>(new Settings().Connection);
        Assert.Equal("http://localhost:11434", connection.Url);
        Assert.Equal("", connection.Model);
    }

    [Fact]
    public void SaveAndLoadKeepTheConnectionTypeAndFields()
    {
        new Settings { Connection = new LocalOpenAiConnection { Url = "http://box:1234", Model = "qwen3:8b" } }.Save(FilePath);

        var connection = Assert.IsType<LocalOpenAiConnection>(Settings.Load(FilePath).Connection);

        Assert.Equal("http://box:1234", connection.Url);
        Assert.Equal("qwen3:8b", connection.Model);
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void FileNamesTheConnectionType()
    {
        new Settings().Save(FilePath);

        Assert.Contains("\"type\": \"local-openai\"", File.ReadAllText(FilePath));
    }

    [Fact]
    public void MissingFileGivesDefaults() =>
        Assert.IsType<LocalOpenAiConnection>(Settings.Load(FilePath).Connection);

    [Theory]
    [InlineData("not json")]
    [InlineData("{\"Connection\":{\"type\":\"martian\"}}")]
    public void BrokenFileGivesDefaults(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, content);

        var connection = Assert.IsType<LocalOpenAiConnection>(Settings.Load(FilePath).Connection);
        Assert.Equal(LocalOpenAiConnection.DefaultUrl, connection.Url);
    }

    [Fact]
    public void SaveOverwrites()
    {
        new Settings { Connection = new LocalOpenAiConnection { Model = "a" } }.Save(FilePath);
        new Settings { Connection = new LocalOpenAiConnection { Model = "b" } }.Save(FilePath);

        Assert.Equal("b", ((LocalOpenAiConnection)Settings.Load(FilePath).Connection).Model);
    }
}
