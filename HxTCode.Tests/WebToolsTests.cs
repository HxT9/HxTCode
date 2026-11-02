using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

public class HtmlTextTests
{
    private static string Text(string html, string? page = null) =>
        HtmlText.Convert(html, page == null ? null : new Uri(page)).Text;

    [Fact]
    public void HeadingsAndParagraphsBecomeMarkdown() =>
        Assert.Equal("# Title\n\nFirst paragraph.\n\n## Part\n\nSecond one.",
            Text("<h1>Title</h1><p>First   paragraph.</p>\n<h2>Part</h2><p>Second\n one.</p>"));

    [Fact]
    public void ScriptsStylesMenusAndFootersGo() =>
        Assert.Equal("Kept.",
            Text("<head><title>T</title><style>p{color:red}</style></head><body><nav><a href='/'>Home</a><nav>inner</nav>after</nav>" +
                 "<script>if (a < b) document.write('<p>no</p>');</script><p>Kept.</p><footer>(c) me</footer><!-- <p>comment</p> --></body>"));

    [Fact]
    public void TheTitleIsTakenFromTheHead() =>
        Assert.Equal("A & B page", HtmlText.Convert("<html><head><title> A &amp; B\n page </title></head><body>x</body></html>").Title);

    [Fact]
    public void LinksKeepTheirAddressMadeAbsolute() =>
        Assert.Equal("See [the docs](https://example.com/docs/intro) and [this](https://other.org/x).",
            Text("<p>See <a href=\"intro\">the <b></b>docs</a> and <a href='https://other.org/x'>this</a>.</p>", "https://example.com/docs/start"));

    [Fact]
    public void EmptyAndInPageLinksGo() =>
        Assert.Equal("Top and text", Text("<p><a href='#top'>Top</a> and <a href='/x'><img src='i.png'></a>text</p>"));

    [Fact]
    public void CodeBlocksKeepTheirLinesAndLanguage() =>
        Assert.Equal("Run:\n\n```csharp\nif (a < b)\n    Go();\n```\n\nDone with `Go`.",
            Text("<p>Run:</p><pre><code class=\"language-csharp\">\nif (a &lt; b)\n    <span>Go</span>();\n</code></pre><p>Done with <code>Go</code>.</p>"));

    [Fact]
    public void ListsGetMarksAndNumbers() =>
        Assert.Equal("- one\n- two\n  1. a\n  2. b\n- three\n\nAfter",
            Text("<ul><li>one</li><li>two<ol><li>a</li><li>b</li></ol></li><li>three</li></ul><p>After</p>"));

    [Fact]
    public void StylesBecomeMarksWithSpacesOutside() =>
        Assert.Equal("A **bold** and _italic_ word", Text("A <strong>bold </strong>and <em>italic</em> word"));

    [Fact]
    public void TableRowsStayOnTheirLines() =>
        Assert.Equal("Name | Size\na.txt | 3", Text("<table><tr><th>Name</th><th>Size</th></tr><tr><td>a.txt</td><td>3</td></tr></table>"));

    [Fact]
    public void EntitiesAreDecodedAndLoneBracketsKept() =>
        Assert.Equal("1 < 2 & \"x\" © é", Text("1 < 2 &amp; &quot;x&quot; &copy; &#233;"));

    [Fact]
    public void BrokenHtmlStillReads() =>
        Assert.Equal("one\n\ntwo\n- item", Text("<p>one<p>two<ul><li>item<div"));
}

public class SearchParsingTests
{
    private static string Sample(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name));

    [Fact]
    public void DuckDuckGoResultsAreReadWithoutAds()
    {
        IReadOnlyList<SearchResult> results = DuckDuckGoSearch.Parse(Sample("duckduckgo.html"));

        Assert.Equal(3, results.Count);
        Assert.Equal("xUnit Theory: Working With InlineData, MemberData, ClassData", results[0].Title);
        // The address comes out of DuckDuckGo's redirect.
        Assert.Equal("https://hamidmosalla.com/2017/02/25/xunit-theory-working-with-inlinedata-memberdata-classdata/", results[0].Url);
        Assert.StartsWith("Learn how to use xUnit Theory attribute", results[0].Snippet);
        Assert.Equal("Home | xUnit.net", results[1].Title);
        Assert.Equal("https://xunit.net/", results[1].Url);
        Assert.DoesNotContain(results, r => r.Title.Contains("Buy"));
    }

    [Fact]
    public void APageWithoutResultsGivesNone() =>
        Assert.Empty(DuckDuckGoSearch.Parse("<html><body><div class=\"no-results\">No results.</div></body></html>"));

    [Fact]
    public void SearxngJsonIsRead()
    {
        IReadOnlyList<SearchResult> results = SearxngSearch.Parse(
            """{"query":"x","results":[{"title":" A ","url":"https://a.org","content":"About a"},{"title":"no url"},{"title":"B","url":"https://b.org"}]}""");

        Assert.Equal([new SearchResult("A", "https://a.org", "About a"), new SearchResult("B", "https://b.org", "")], results);
    }

    [Fact]
    public void SearxngWithoutJsonIsAClearError() =>
        Assert.Contains("did not answer with JSON", Assert.Throws<SearchException>(() => SearxngSearch.Parse("<html>")).Message);

    [Fact]
    public void ResultsAreListedForTheModel() =>
        Assert.Equal("1. A\n   https://a.org\n   About a\n2. B\n   https://b.org\n",
            WebSearchTool.Format([new("A", "https://a.org", "About a"), new("B", "https://b.org", "")]));
}

public class WebBasicsTests
{
    [Theory]
    [InlineData("https://www.Example.com/a", "example.com")]
    [InlineData("http://docs.example.com", "docs.example.com")]
    [InlineData("http://localhost:8080/x", "localhost:8080")]
    public void DomainsAreWhatTheUserAllows(string url, string domain) =>
        Assert.Equal(domain, WebAccess.Domain(new Uri(url)));

    [Theory]
    [InlineData("example.com", "https://example.com/")]
    [InlineData(" http://a.org/x?y=1 ", "http://a.org/x?y=1")]
    public void AddressesWithoutSchemeAreHttps(string url, string address) =>
        Assert.Equal(address, WebFetchTool.Address(url).ToString());

    [Theory]
    [InlineData("text/html", true)]
    [InlineData("application/json", true)]
    [InlineData("image/svg+xml", true)]
    [InlineData("", true)]
    [InlineData("image/png", false)]
    [InlineData("application/pdf", false)]
    public void TextIsTold(string type, bool text) => Assert.Equal(text, Http.IsText(type));

    [Theory]
    [InlineData(500, "500 bytes")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(3 * 1024 * 1024, "3 MB")]
    public void SizesReadWell(long bytes, string text) => Assert.Equal(text, Http.Size(bytes));

    [Fact]
    public void TheMetaCharsetIsUsedWhenTheServerSaysNone()
    {
        byte[] body = [.. Encoding.ASCII.GetBytes("<meta charset=\"iso-8859-1\"><p>caf"), 0xE9, .. Encoding.ASCII.GetBytes("</p>")];
        var page = new Download(new Uri("http://a.org"), 200, "text/html", body.Length, body, false, null);

        Assert.EndsWith("café</p>", page.Text());
    }
}

// The permission flow, with a search provider that needs no network.
public class WebPermissionTests
{
    private sealed class FakeSearch : ISearchProvider
    {
        public int Searches;
        public string Name => "Fake";

        public IReadOnlyList<SearchResult> Search(string query, CancellationToken cancel)
        {
            ++Searches;
            return query == "nothing" ? [] : [new SearchResult("Hit for " + query, "https://hit.org", "snippet")];
        }
    }

    private readonly FakeSearch search = new();
    private readonly TempWorkspace temp = new();
    private readonly ToolBox tools;
    private readonly List<WebAsk> asked = [];
    private Approval answer = Approval.Once;

    public WebPermissionTests()
    {
        tools = ToolBox.Coding(temp.Workspace, search: () => search);
        tools.AskWeb = (ask, _) => {
            asked.Add(ask);
            return Task.FromResult(answer);
        };
    }

    private Task<ToolResult> Search(string query) =>
        tools.RunAsync(new ToolCall("c1", "web_search", new JsonObject { ["query"] = query }.ToJsonString()));

    [Fact]
    public void TheWebToolsAreThere() =>
        Assert.Contains(tools.Specs, s => s.Name == "web_fetch") ;

    [Fact]
    public async Task ASearchAsksFirst()
    {
        ToolResult result = await Search("xunit");

        Assert.True(result.Ok, result.Text);
        Assert.Equal("1. Hit for xunit\n   https://hit.org\n   snippet\n", result.Text);
        Assert.Equal(new WebAsk(true, "Fake", "xunit"), Assert.Single(asked));
    }

    [Theory]
    [InlineData(Approval.Once, 2, 2)]
    [InlineData(Approval.Always, 1, 2)]
    [InlineData(Approval.Deny, 2, 0)]
    public async Task TheUserDecidesAboutSearches(Approval said, int asks, int searches)
    {
        answer = said;

        ToolResult first = await Search("a");
        await Search("b");

        Assert.Equal(said != Approval.Deny, first.Ok);
        Assert.Equal(asks, asked.Count);
        Assert.Equal(searches, search.Searches);
        if (said == Approval.Deny)
            Assert.Equal("Error: The user did not allow searching the web.", first.Text);
    }

    // The permission modes count searching and fetching as reads.
    [Theory]
    [InlineData(PermissionMode.AllowReads)]
    [InlineData(PermissionMode.AllowAll)]
    public async Task TheAllowModesSearchWithoutAsking(PermissionMode mode)
    {
        tools.Policy.Mode = mode;

        ToolResult result = await Search("xunit");

        Assert.True(result.Ok, result.Text);
        Assert.Empty(asked);
        Assert.StartsWith("auto-allowed · ", result.Summary);
    }

    [Fact]
    public async Task AutoAsksTheJudgeAboutASearch()
    {
        var judge = new FakeJudge(new JudgeVerdict(true, "just a search"));
        tools.Policy.Mode = PermissionMode.Auto;
        tools.Policy.Judge = judge;

        await Search("xunit");

        Assert.Empty(asked);
        PermissionRequest request = Assert.Single(judge.Asked);
        Assert.Equal(PermissionKind.Read, request.Kind);
        Assert.Contains("xunit", request.Details);
    }

    [Fact]
    public async Task NoResultsIsNotAnError()
    {
        ToolResult result = await Search("nothing");

        Assert.True(result.Ok);
        Assert.Equal("No results for \"nothing\" (Fake).", result.Text);
    }

    [Fact]
    public async Task WithNobodyToAskNothingIsFetched()
    {
        var silent = ToolBox.Coding(temp.Workspace, search: () => search);

        ToolResult result = await silent.RunAsync(new ToolCall("c1", "web_fetch", "{\"url\":\"https://example.com\"}"));

        Assert.False(result.Ok);
        Assert.Contains("needs the user's OK", result.Text);
    }

    [Fact]
    public async Task OnlyWebAddressesAreFetched()
    {
        ToolResult result = await tools.RunAsync(new ToolCall("c1", "web_fetch", "{\"url\":\"file:///c:/windows/win.ini\"}"));

        Assert.False(result.Ok);
        Assert.Contains("Only http and https", result.Text);
        Assert.Empty(asked);
    }

    [Fact]
    public async Task ASearxngWithoutUrlSaysWhatToDo()
    {
        var tools = ToolBox.Coding(temp.Workspace, search: () => SearchProviders.From(new WebOptions { Search = SearchProvider.SearXNG }));
        tools.AskWeb = (_, _) => Task.FromResult(Approval.Always);

        ToolResult result = await tools.RunAsync(new ToolCall("c1", "web_search", "{\"query\":\"x\"}"));

        Assert.False(result.Ok);
        Assert.Contains("No SearXNG URL is set", result.Text);
    }
}

// A small web server on localhost: each path answers as its handler says.
public sealed class LocalWeb : IDisposable
{
    private readonly HttpListener listener = new();
    private readonly Dictionary<string, Action<HttpListenerResponse>> pages = [];
    public string Url { get; }
    public int Requests;
    public System.Collections.Specialized.NameValueCollection? LastHeaders;

    public LocalWeb()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        Url = $"http://localhost:{port}/";
        listener.Prefixes.Add(Url);
        listener.Start();
        _ = Task.Run(Serve);
    }

    public LocalWeb Page(string path, Action<HttpListenerResponse> answer)
    {
        pages[path] = answer;
        return this;
    }

    public LocalWeb Page(string path, string type, string body) => Page(path, r => Send(r, type, Encoding.UTF8.GetBytes(body)));

    public static void Send(HttpListenerResponse response, string type, byte[] body)
    {
        response.ContentType = type;
        response.ContentLength64 = body.Length;
        response.OutputStream.Write(body);
    }

    private async Task Serve()
    {
        while (listener.IsListening) {
            HttpListenerContext context;
            try {
                context = await listener.GetContextAsync();
            }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) {
                return;
            }
            Interlocked.Increment(ref Requests);
            LastHeaders = context.Request.Headers;
            try {
                if (pages.TryGetValue(context.Request.Url!.AbsolutePath, out var answer))
                    answer(context.Response);
                else
                    context.Response.StatusCode = 404;
                context.Response.Close();
            }
            catch (Exception e) when (e is HttpListenerException or IOException) { }
        }
    }

    public void Dispose() => listener.Close();
}

public sealed class WebIntegrationTests : IDisposable
{
    private readonly LocalWeb web = new();
    private readonly LocalWeb other = new();
    private readonly TempWorkspace temp = new();
    private readonly ToolBox tools;
    private readonly List<WebAsk> asked = [];
    private Approval answer = Approval.Always;

    public WebIntegrationTests()
    {
        string page = "<html><head><title>Local page</title><script>alert(1)</script></head><body>" +
            "<nav><a href='/'>Home</a></nav><h1>Hello</h1><p>Some <a href='/docs'>docs</a>.</p>" +
            "<pre><code>x = 1</code></pre></body></html>";
        web.Page("/page", "text/html; charset=utf-8", page)
            .Page("/moved", r => r.Redirect(web.Url + "page"))
            .Page("/away", r => r.Redirect(other.Url + "there"))
            .Page("/image", r => LocalWeb.Send(r, "image/png", new byte[5000]))
            .Page("/json", "application/json", "{\"a\": 1}")
            .Page("/big", "text/plain", new string('x', 50_000))
            .Page("/ddg/", r => LocalWeb.Send(r, "text/html", File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Samples", "duckduckgo.html"))))
            .Page("/search", "application/json", """{"results":[{"title":"Local","url":"https://local.org","content":"from searxng"}]}""");
        other.Page("/there", "text/plain", "over there");
        tools = ToolBox.Coding(temp.Workspace, search: () => new SearxngSearch(web.Url));
        tools.AskWeb = (ask, _) => {
            asked.Add(ask);
            return Task.FromResult(answer);
        };
    }

    public void Dispose()
    {
        web.Dispose();
        other.Dispose();
        temp.Dispose();
    }

    private Task<ToolResult> Fetch(string url, int? maxChars = null)
    {
        var arguments = new JsonObject { ["url"] = url };
        if (maxChars != null)
            arguments["max_chars"] = maxChars;
        return tools.RunAsync(new ToolCall("c1", "web_fetch", arguments.ToJsonString()));
    }

    [Fact]
    public async Task AnHtmlPageComesAsMarkdown()
    {
        ToolResult result = await Fetch(web.Url + "page");

        Assert.True(result.Ok, result.Text);
        Assert.Equal($"URL: {web.Url}page\nTitle: Local page\n\n# Hello\n\nSome [docs]({web.Url}docs).\n\n```\nx = 1\n```", result.Text);
        Assert.Equal(new WebAsk(false, new Uri(web.Url).Authority, web.Url + "page"), Assert.Single(asked));
    }

    [Theory]
    [InlineData(Approval.Once, 2, true)]
    [InlineData(Approval.Always, 1, true)]
    [InlineData(Approval.Deny, 2, false)]
    public async Task TheUserDecidesPerDomain(Approval said, int asks, bool ok)
    {
        answer = said;

        ToolResult first = await Fetch(web.Url + "page");
        await Fetch(web.Url + "json");

        Assert.Equal(ok, first.Ok);
        Assert.Equal(asks, asked.Count);
        if (!ok) {
            Assert.Equal($"Error: The user did not allow fetching from {new Uri(web.Url).Authority}.", first.Text);
            Assert.Equal(0, web.Requests);
        }
    }

    [Fact]
    public async Task RedirectsAreFollowed()
    {
        ToolResult result = await Fetch(web.Url + "moved");

        Assert.True(result.Ok, result.Text);
        Assert.StartsWith($"URL: {web.Url}page\n", result.Text);
        Assert.Single(asked);
    }

    [Fact]
    public async Task ARedirectToAnotherDomainAsksAboutItToo()
    {
        ToolResult result = await Fetch(web.Url + "away");

        Assert.True(result.Ok, result.Text);
        Assert.EndsWith("over there", result.Text);
        Assert.Equal([new Uri(web.Url).Authority, new Uri(other.Url).Authority], asked.Select(a => a.Target));
    }

    [Fact]
    public async Task OtherFilesOnlySayTypeAndSize()
    {
        ToolResult result = await Fetch(web.Url + "image");

        Assert.True(result.Ok);
        Assert.Equal($"URL: {web.Url}image\nNot text: image/png, 4.9 KB. Its content is not shown.", result.Text);
    }

    [Fact]
    public async Task OtherTextComesAsItIs()
    {
        ToolResult result = await Fetch(web.Url + "json");

        Assert.EndsWith("\n\n{\"a\": 1}", result.Text);
    }

    [Fact]
    public async Task LongTextIsCutAtMaxChars()
    {
        ToolResult result = await Fetch(web.Url + "big", 1000);

        Assert.True(result.Ok);
        Assert.Contains(new string('x', 1000) + "\n\n… cut at 1000 of 50000 characters", result.Text);
        Assert.DoesNotContain(new string('x', 1001), result.Text);
    }

    [Fact]
    public async Task BigPagesAreReadOnlyUpToTheCap()
    {
        var small = new ToolBox([new WebFetchTool(Allowed()) { MaxBytes = 10_000 }]);

        ToolResult result = await small.RunAsync(new ToolCall("c1", "web_fetch", new JsonObject { ["url"] = web.Url + "big" }.ToJsonString()));

        Assert.True(result.Ok, result.Text);
        Assert.Contains(new string('x', 10_000) + "\n\n… the page is bigger than 9.8 KB", result.Text);
        Assert.DoesNotContain(new string('x', 10_001), result.Text);
    }

    private WebAccess Allowed()
    {
        var access = new WebAccess();
        access.Allow(new WebAsk(false, new Uri(web.Url).Authority, ""));
        return access;
    }

    [Fact]
    public async Task AMissingPageIsAnError()
    {
        ToolResult result = await Fetch(web.Url + "missing");

        Assert.False(result.Ok);
        Assert.Contains("404", result.Text);
    }

    [Fact]
    public async Task NobodyListeningIsAnError()
    {
        string url = web.Url;
        web.Dispose();

        ToolResult result = await Fetch(url + "page");

        Assert.False(result.Ok);
        Assert.Contains("Couldn't get", result.Text);
    }

    [Fact]
    public async Task SearxngIsAskedForJson()
    {
        ToolResult result = await tools.RunAsync(new ToolCall("c1", "web_search", "{\"query\":\"local things\"}"));

        Assert.True(result.Ok, result.Text);
        Assert.Equal("1. Local\n   https://local.org\n   from searxng\n", result.Text);
        Assert.Equal(new WebAsk(true, "SearXNG", "local things"), Assert.Single(asked));
    }

    [Fact]
    public void DuckDuckGoPagesAreFetchedAndRead()
    {
        IReadOnlyList<SearchResult> results = new DuckDuckGoSearch(web.Url + "ddg/").Search("xunit theory", CancellationToken.None);

        Assert.Equal(3, results.Count);
        // DuckDuckGo refuses requests that ask for compressed answers.
        Assert.Null(web.LastHeaders!["Accept-Encoding"]);
        Assert.Contains("HxTCode", web.LastHeaders["User-Agent"]);
    }

    // It says who it is, and doesn't pass itself off as a browser.
    [Fact]
    public void TheUserAgentIsHxTCodesOwn()
    {
        new DuckDuckGoSearch(web.Url + "ddg/").Search("x", CancellationToken.None);

        string agent = web.LastHeaders!["User-Agent"]!;
        Assert.StartsWith("HxTCode/", agent);
        Assert.DoesNotContain("Mozilla", agent);
        Assert.DoesNotContain("Chrome", agent);
    }

    [Fact]
    public void ACaptchaPageIsAClearError()
    {
        web.Page("/captcha/", r => {
            r.StatusCode = 202;
            LocalWeb.Send(r, "text/html", Encoding.UTF8.GetBytes("<html><form id=\"challenge-form\" action=\"//duckduckgo.com/anomaly.js\"></form></html>"));
        });

        var e = Assert.Throws<SearchException>(() => new DuckDuckGoSearch(web.Url + "captcha/").Search("x", CancellationToken.None));

        Assert.Contains("captcha", e.Message);
        // The model can go on with another search tool it has (an MCP server's).
        Assert.Contains("another search tool", e.Message);
        Assert.Contains("SearXNG", e.Message);
    }

    [Fact]
    public async Task FetchesMayBeCompressed()
    {
        answer = Approval.Always;

        await Fetch(web.Url + "page");

        Assert.Contains("gzip", web.LastHeaders!["Accept-Encoding"]);
    }

    [Fact]
    public async Task AFailedSearchSaysSo()
    {
        var failing = ToolBox.Coding(temp.Workspace, search: () => new DuckDuckGoSearch(web.Url + "nothing-here/"));
        failing.AskWeb = (_, _) => Task.FromResult(Approval.Always);

        ToolResult result = await failing.RunAsync(new ToolCall("c1", "web_search", "{\"query\":\"x\"}"));

        Assert.False(result.Ok);
        Assert.StartsWith("Error: The search failed (DuckDuckGo):", result.Text);
        Assert.Contains("404", result.Text);
    }
}
