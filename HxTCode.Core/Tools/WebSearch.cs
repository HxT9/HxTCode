using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace HxTCode.Tools;

public sealed record SearchResult(string Title, string Url, string Snippet);

// A search that failed (not one with no results): the model gets the reason.
public sealed class SearchException(string message) : ToolException(message);

// Somewhere to search the web.
public interface ISearchProvider
{
    string Name { get; }

    IReadOnlyList<SearchResult> Search(string query, CancellationToken cancel);
}

public static class SearchProviders
{
    public static ISearchProvider From(WebOptions options) => options.Search switch {
        SearchProvider.SearXNG => new SearxngSearch(options.SearxngUrl),
        _ => new DuckDuckGoSearch(),
    };
}

// DuckDuckGo's HTML page, which needs no key. `endpoint` is for tests.
public sealed partial class DuckDuckGoSearch(string endpoint = "https://html.duckduckgo.com/html/") : ISearchProvider
{
    private const int MaxBytes = 1_000_000;

    public string Name => "DuckDuckGo";

    public IReadOnlyList<SearchResult> Search(string query, CancellationToken cancel)
    {
        Download page = Http.Get(new Uri(endpoint + "?q=" + Uri.EscapeDataString(query)), MaxBytes, null, cancel, compressed: false);
        string html = page.Text();
        IReadOnlyList<SearchResult> results = Parse(html);
        if (results.Count == 0 && html.Contains("anomaly", StringComparison.OrdinalIgnoreCase))
            throw new SearchException("DuckDuckGo wants a captcha solved (too many searches from here). If you have another search tool (from an MCP server), use it; else try again later. The user can set a SearXNG URL in /settings.");
        return results;
    }

    // The results on a DuckDuckGo HTML page, ads left out. Links go through DuckDuckGo's
    // redirect (/l/?uddg=...): the real address is taken out of it.
    public static IReadOnlyList<SearchResult> Parse(string html)
    {
        var results = new List<SearchResult>();
        string[] blocks = ResultStartRegex().Split(html);
        foreach (string block in blocks.Skip(1)) {
            string classes = block[..Math.Max(0, block.IndexOf('"'))];
            if (classes.Contains("result--ad") || TitleRegex().Match(block) is not { Success: true } title)
                continue;
            string url = RealUrl(WebUtility.HtmlDecode(title.Groups[1].Value));
            // Ads that slip through still point back at DuckDuckGo (y.js).
            if (url.Length == 0 || url.Contains("duckduckgo.com/y.js"))
                continue;
            string snippet = SnippetRegex().Match(block) is { Success: true } s ? Plain(s.Groups[1].Value) : "";
            results.Add(new SearchResult(Plain(title.Groups[2].Value), url, snippet));
        }
        return results;
    }

    internal static string RealUrl(string href)
    {
        if (href.StartsWith("//"))
            href = "https:" + href;
        if (Uri.TryCreate(href, UriKind.Absolute, out Uri? uri) && uri.Host.EndsWith("duckduckgo.com") && uri.AbsolutePath == "/l/") {
            foreach (string part in uri.Query.TrimStart('?').Split('&'))
                if (part.StartsWith("uddg="))
                    return Uri.UnescapeDataString(part[5..]);
        }
        return href;
    }

    private static string Plain(string html) => HtmlText.Convert(html.Replace("<b>", "").Replace("</b>", "")).Text.ReplaceLineEndings(" ");

    // Each result starts with <div class="result ...">; the rest of the class says what kind.
    [GeneratedRegex(@"<div class=""result\s+")]
    private static partial Regex ResultStartRegex();

    [GeneratedRegex(@"class=""result__a""[^>]*href=""([^""]*)""[^>]*>(.*?)</a>", RegexOptions.Singleline)]
    private static partial Regex TitleRegex();

    [GeneratedRegex(@"class=""result__snippet""[^>]*>(.*?)</(?:a|div|td)>", RegexOptions.Singleline)]
    private static partial Regex SnippetRegex();
}

// A SearXNG instance's JSON API (the instance must list "json" in search.formats).
public sealed class SearxngSearch(string url) : ISearchProvider
{
    private const int MaxBytes = 2_000_000;

    public string Name => "SearXNG";

    public IReadOnlyList<SearchResult> Search(string query, CancellationToken cancel)
    {
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out Uri? root))
            throw new SearchException("No SearXNG URL is set. Set one in /settings, Web search.");
        var address = new Uri(root, "search?format=json&q=" + Uri.EscapeDataString(query));
        Download page;
        try {
            page = Http.Get(address, MaxBytes, null, cancel);
        }
        catch (ToolException e) when (e.Message.Contains(" 403 ")) {
            throw new SearchException($"SearXNG at {root} refused JSON results: add json to search.formats in its settings.yml.");
        }
        return Parse(page.Text());
    }

    public static IReadOnlyList<SearchResult> Parse(string json)
    {
        try {
            return (JsonNode.Parse(json)?["results"] as JsonArray ?? [])
                .OfType<JsonObject>()
                .Select(r => new SearchResult(Value(r, "title"), Value(r, "url"), Value(r, "content")))
                .Where(r => r.Url.Length > 0)
                .ToList();
        }
        catch (JsonException e) {
            throw new SearchException($"SearXNG did not answer with JSON results: {e.Message}");
        }
    }

    private static string Value(JsonObject result, string name) =>
        result[name] is JsonValue value && value.TryGetValue(out string? text) ? text.Trim() : "";
}
