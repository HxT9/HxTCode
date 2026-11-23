using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tests;

public class OpenRouterLoginTests
{
    [Fact]
    public void TheChallengeIsTheVerifiersSha256InBase64Url()
    {
        var (verifier, challenge) = OpenRouterLogin.Pkce();

        Assert.True(verifier.Length >= 43);
        string expected = Convert.ToBase64String(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.Equal(expected, challenge);
    }

    [Fact]
    public void TheAuthorizeUrlCarriesTheCallbackChallengeAndState()
    {
        string url = OpenRouterLogin.AuthorizeUrl("http://localhost:5000/", "abc", "st");

        Assert.Equal("https://openrouter.ai/auth?callback_url=http%3A%2F%2Flocalhost%3A5000%2F&code_challenge=abc&code_challenge_method=S256&state=st", url);
    }

    // Plays the browser: goes to the callback with what OpenRouter would add.
    private static Action<string> Browser(Func<string, string> query) => url => {
        var parts = System.Web.HttpUtility.ParseQueryString(new Uri(url).Query);
        string callback = parts["callback_url"]!;
        _ = Task.Run(async () => {
            using var browser = new HttpClient();
            try {
                await browser.GetStringAsync(callback + "?" + query(parts["state"]!));
            }
            catch (HttpRequestException) { }
        });
    };

    [Fact]
    public async Task TheCodeFromTheBrowserIsTradedForAKey()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("{\"key\":\"sk-or-1\"}"));

        string key = await OpenRouterLogin.LoginAsync(Browser(state => $"code=c1&state={state}"), new HttpClient(handler));

        Assert.Equal("sk-or-1", key);
        var (request, body) = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("https://openrouter.ai/api/v1/auth/keys", request.RequestUri!.AbsoluteUri);
        JsonNode json = JsonNode.Parse(body!)!;
        Assert.Equal("c1", json["code"]!.GetValue<string>());
        Assert.Equal("S256", json["code_challenge_method"]!.GetValue<string>());
        Assert.True(json["code_verifier"]!.GetValue<string>().Length >= 43);
    }

    [Fact]
    public async Task AWrongStateIsRefused()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("{\"key\":\"sk-or-1\"}"));

        await Assert.ThrowsAsync<ConnectionException>(() =>
            OpenRouterLogin.LoginAsync(Browser(_ => "code=c1&state=other"), new HttpClient(handler)));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task NoCodeMeansNoLogin()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("{}"));

        var error = await Assert.ThrowsAsync<ConnectionException>(() =>
            OpenRouterLogin.LoginAsync(Browser(state => $"error=access_denied&state={state}"), new HttpClient(handler)));
        Assert.Contains("access_denied", error.Message);
    }

    [Fact]
    public async Task ARefusedTradeSaysWhy()
    {
        var handler = new FakeHandler((_, _) =>
            FakeHandler.Text("{\"error\":{\"message\":\"Invalid code\"}}", System.Net.HttpStatusCode.Forbidden));

        var error = await Assert.ThrowsAsync<ConnectionException>(() =>
            OpenRouterLogin.LoginAsync(Browser(state => $"code=c1&state={state}"), new HttpClient(handler)));
        Assert.Contains("Invalid code", error.Message);
    }

    [Fact]
    public async Task StoppingEndsTheWait()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            OpenRouterLogin.LoginAsync(_ => { }, new HttpClient(new FakeHandler((_, _) => FakeHandler.Text("{}"))), cancel.Token));
    }
}

public class ConnectionDraftsTests
{
    [Fact]
    public void EachTypeKeepsItsOwnKeyUrlAndModel()
    {
        var settings = new Settings { Connection = new LocalOpenAiConnection { Url = "http://box:1", Model = "m", ApiKey = "local-key" } };
        var drafts = new ConnectionDrafts(settings);

        Assert.Equal(0, ConnectionDrafts.TypeOf(settings.Connection));
        drafts[1].ApiKey = "sk-or-1";
        drafts[1].Model = "a/x";
        drafts.Keep(settings, 1);

        var openRouter = Assert.IsType<OpenRouterConnection>(settings.Connection);
        Assert.Equal("sk-or-1", openRouter.ApiKey);
        var local = Assert.IsType<LocalOpenAiConnection>(Assert.Single(settings.OtherConnections, c => c.GetType() == typeof(LocalOpenAiConnection)));
        Assert.Equal(("http://box:1", "m", "local-key"), (local.Url, local.Model, local.ApiKey));

        // Back again, from a fresh /settings: each still has its own.
        var again = new ConnectionDrafts(settings);
        Assert.Equal("local-key", again[0].ApiKey);
        Assert.Equal("sk-or-1", again[1].ApiKey);
    }

    [Fact]
    public void ATypeNeverSetGetsItsDefaults()
    {
        var drafts = new ConnectionDrafts(new Settings());

        Assert.Equal(LocalOpenAiConnection.DefaultUrl, drafts[0].Url);
        Assert.IsType<OpenRouterConnection>(drafts[1]);
        Assert.Equal(OpenRouterConnection.ApiUrl, drafts[1].Url);
        Assert.Equal("", drafts[1].ApiKey);
    }

    [Fact]
    public void DraftsSayWhenTheyDifferFromTheSettings()
    {
        var settings = new Settings { Connection = new LocalOpenAiConnection { Url = "http://box:1", Model = "m" } };
        var drafts = new ConnectionDrafts(settings);

        Assert.False(drafts.Differ(settings, 0));
        // Another type picked, or any type's draft changed.
        Assert.True(drafts.Differ(settings, 1));
        drafts[1].ApiKey = "sk-or-1";
        Assert.True(drafts.Differ(settings, 0));
        drafts[1].ApiKey = "";
        drafts[0].ThinkingFormat = ThinkingFormat.Budget;
        Assert.True(drafts.Differ(settings, 0));
    }

    [Fact]
    public void ChangingADraftLeavesTheSettingsAloneUntilKept()
    {
        var settings = new Settings { Connection = new LocalOpenAiConnection { ApiKey = "a" } };

        new ConnectionDrafts(settings)[0].ApiKey = "b";

        Assert.Equal("a", ((LocalOpenAiConnection)settings.Connection).ApiKey);
    }

    [Fact]
    public void TheOtherTypesAreSavedToo()
    {
        string path = Path.Combine(Path.GetTempPath(), "hxtcode-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try {
            var settings = new Settings { Connection = new LocalOpenAiConnection { ApiKey = "local-key" } };
            var drafts = new ConnectionDrafts(settings);
            drafts[1].ApiKey = "sk-or-1";
            drafts.Keep(settings, 1);
            settings.Save(path);

            var loaded = new ConnectionDrafts(Settings.Load(path));
            Assert.Equal("local-key", loaded[0].ApiKey);
            Assert.Equal("sk-or-1", loaded[1].ApiKey);
        }
        finally {
            File.Delete(path);
        }
    }
}

public class OpenRouterConnectionTests
{
    [Fact]
    public void ItTalksToOpenRouter()
    {
        var connection = new OpenRouterConnection();

        Assert.Equal("https://openrouter.ai/api/v1", connection.Url);
        Assert.Equal("OpenRouter", connection.DisplayType);
    }

    [Fact]
    public async Task TheContextSizeComesFromTheModelList()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text(
            "{\"data\":[{\"id\":\"a/x\",\"context_length\":8192},{\"id\":\"b/y\",\"context_length\":200000}]}"));
        var connection = new OpenRouterConnection(new HttpClient(handler)) { Model = "b/y", ApiKey = "k" };

        Assert.Equal(200000, await connection.ContextSizeAsync());
        Assert.Equal("https://openrouter.ai/api/v1/models", handler.Requests[0].Request.RequestUri!.AbsoluteUri);
        Assert.Equal("Bearer k", handler.Requests[0].Request.Headers.Authorization?.ToString());
    }

    [Fact]
    public async Task AnUnknownModelHasNoContextSize()
    {
        var handler = new FakeHandler((_, _) => FakeHandler.Text("{\"data\":[{\"id\":\"a/x\",\"context_length\":8192}]}"));

        Assert.Null(await new OpenRouterConnection(new HttpClient(handler)) { Model = "z" }.ContextSizeAsync());
    }

    [Fact]
    public void SettingsKeepTheType()
    {
        string path = Path.Combine(Path.GetTempPath(), "hxtcode-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try {
            new Settings { Connection = new OpenRouterConnection { Model = "b/y", ApiKey = "sk-or-1" } }.Save(path);

            Assert.Contains("\"openrouter\"", File.ReadAllText(path));
            var connection = Assert.IsType<OpenRouterConnection>(Settings.Load(path).Connection);
            Assert.Equal("b/y", connection.Model);
            Assert.Equal("sk-or-1", connection.ApiKey);
        }
        finally {
            File.Delete(path);
        }
    }
}
