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
        new Settings { Connection = new LocalOpenAiConnection { Url = "http://box:1234", Model = "qwen3:8b", ApiKey = "sk-1" } }.Save(FilePath);

        var connection = Assert.IsType<LocalOpenAiConnection>(Settings.Load(FilePath).Connection);

        Assert.Equal("http://box:1234", connection.Url);
        Assert.Equal("qwen3:8b", connection.Model);
        Assert.Equal("sk-1", connection.ApiKey);
        Assert.False(File.Exists(FilePath + ".tmp"));
    }

    [Fact]
    public void StyleDefaultsToClassic() => Assert.Equal(UiStyle.Classic, new Settings().Style);

    [Fact]
    public void StyleIsSavedByName()
    {
        new Settings { Style = UiStyle.StarryNight }.Save(FilePath);

        Assert.Contains("\"StarryNight\"", File.ReadAllText(FilePath));
        Assert.Equal(UiStyle.StarryNight, Settings.Load(FilePath).Style);
    }

    [Fact]
    public void AnOldFileWithoutAStyleIsClassic()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "{\"Connection\":{\"type\":\"local-openai\",\"Url\":\"http://box:1\"}}");

        Assert.Equal(UiStyle.Classic, Settings.Load(FilePath).Style);
    }

    [Fact]
    public void WebSearchIsSavedByNameWithItsUrl()
    {
        new Settings { Web = { Search = SearchProvider.SearXNG, SearxngUrl = "http://box:8888" } }.Save(FilePath);

        Assert.Contains("\"SearXNG\"", File.ReadAllText(FilePath));
        WebOptions web = Settings.Load(FilePath).Web;
        Assert.Equal(SearchProvider.SearXNG, web.Search);
        Assert.Equal("http://box:8888", web.SearxngUrl);
    }

    [Fact]
    public void AnOldFileSearchesDuckDuckGo()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath, "{\"Connection\":{\"type\":\"local-openai\",\"Url\":\"http://box:1\"}}");

        Assert.Equal(SearchProvider.DuckDuckGo, Settings.Load(FilePath).Web.Search);
        Assert.IsType<HxTCode.Tools.DuckDuckGoSearch>(HxTCode.Tools.SearchProviders.From(Settings.Load(FilePath).Web));
    }

    [Fact]
    public void EverySearchProviderHasAName() =>
        Assert.Equal(Enum.GetValues<SearchProvider>().Length, WebOptions.Names.Length);

    [Fact]
    public void EveryStyleHasAName()
    {
        Assert.Equal(Enum.GetValues<UiStyle>().Length, UiStyles.Labels.Length);
        Assert.Equal("Starry night", UiStyles.Name(UiStyle.StarryNight));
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
