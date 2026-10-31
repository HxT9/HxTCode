using System.Text;
using System.Text.Json.Nodes;
using HxTCode.Connections;

namespace HxTCode.Tools;

// Gets a web page as readable text. The first fetch from each domain asks the user.
public sealed class WebFetchTool(WebAccess access) : IReadOnlyTool
{
    public const int DefaultChars = 20_000;
    public const int MostChars = 100_000;

    // Read at most this much of a page (more is cut).
    internal int MaxBytes { get; init; } = 2_000_000;

    public ToolSpec Spec { get; } = new("web_fetch",
        "Get a web page (http or https) as readable text: HTML becomes markdown with headings, links and " +
        "code blocks. Other text (JSON, plain text) comes as it is; images and other files only say their " +
        "type and size. The user approves each new domain.",
        ToolBox.Schema(["url"],
            ("url", "string", "The address, e.g. https://example.com/page."),
            ("max_chars", "integer", $"Most characters of text to return. Default {DefaultChars}, at most {MostChars}.")));

    public string Title(JsonObject arguments) => "Fetch " + (ToolBox.Text(arguments, "url") ?? "?");

    public ToolResult Run(JsonObject arguments, CancellationToken cancel)
    {
        Uri url = Address(ToolBox.Required(arguments, "url"));
        int maxChars = Math.Clamp(ToolBox.Number(arguments, "max_chars") ?? DefaultChars, 100, MostChars);
        Download page = Http.Get(url, MaxBytes, access.CheckFetch, cancel);

        var text = new StringBuilder($"URL: {page.Url}\n");
        if (!page.IsText) {
            string size = page.Length is { } length ? Http.Size(length) : "size unknown";
            text.Append($"Not text: {page.ContentType}, {size}. Its content is not shown.");
            return new ToolResult(text.ToString(), $"{page.ContentType}, {size}", true);
        }
        HtmlPage content = page.IsHtml ? HtmlText.Convert(page.Text(), page.Url) : new HtmlPage("", page.Text());
        if (content.Title.Length > 0)
            text.Append($"Title: {content.Title}\n");
        text.Append('\n');
        string body = content.Text;
        if (page.Cut)
            body += $"\n\n… the page is bigger than {Http.Size(MaxBytes)}; only that much was read.";
        if (body.Length > maxChars)
            body = body[..maxChars] + $"\n\n… cut at {maxChars} of {body.Length} characters (max_chars).";
        text.Append(body);
        return new ToolResult(text.ToString(), $"{Http.Size(page.Body.Length)} → {content.Text.Length} chars", true);
    }

    // What the model wrote, as a web address: "example.com" means https://example.com.
    internal static Uri Address(string url)
    {
        url = url.Trim();
        if (!url.Contains("://"))
            url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri))
            throw new ToolException($"{url} is not a web address.");
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            throw new ToolException($"Only http and https addresses can be fetched, not {url}.");
        if (uri.Host.Length == 0)
            throw new ToolException($"{url} is not a web address.");
        return uri;
    }
}

// Searches the web with the provider set in /settings. The first search asks the user.
public sealed class WebSearchTool(WebAccess access, Func<ISearchProvider> provider) : IReadOnlyTool
{
    public const int DefaultResults = 8;
    public const int MostResults = 20;

    public ToolSpec Spec { get; } = new("web_search",
        "Search the web. Returns a list of results: title, address and a short snippet. " +
        "Use web_fetch to read a result. The user approves searching.",
        ToolBox.Schema(["query"],
            ("query", "string", "What to search for."),
            ("max_results", "integer", $"Most results to return. Default {DefaultResults}, at most {MostResults}.")));

    public string Title(JsonObject arguments) => "Search " + (ToolBox.Text(arguments, "query") ?? "?");

    public ToolResult Run(JsonObject arguments, CancellationToken cancel)
    {
        string query = ToolBox.Required(arguments, "query").Trim();
        int most = Math.Clamp(ToolBox.Number(arguments, "max_results") ?? DefaultResults, 1, MostResults);
        ISearchProvider search = provider();
        access.CheckSearch(search.Name, query);
        IReadOnlyList<SearchResult> results;
        try {
            results = search.Search(query, cancel);
        }
        catch (ToolException e) when (e is not SearchException) {
            throw new SearchException($"The search failed ({search.Name}): {e.Message}");
        }
        if (results.Count == 0)
            return new ToolResult($"No results for \"{query}\" ({search.Name}).", "no results", true);
        return new ToolResult(Format(results.Take(most)), $"{Math.Min(most, results.Count)} results · {search.Name}", true);
    }

    public static string Format(IEnumerable<SearchResult> results)
    {
        var text = new StringBuilder();
        int n = 0;
        foreach (SearchResult r in results) {
            text.Append($"{++n}. {r.Title}\n   {r.Url}\n");
            if (r.Snippet.Length > 0)
                text.Append($"   {r.Snippet}\n");
        }
        return text.ToString();
    }
}
