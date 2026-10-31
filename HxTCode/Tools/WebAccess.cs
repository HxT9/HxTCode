namespace HxTCode.Tools;

// What a web tool wants to do, for the user to allow: fetch from a domain (Target, with the URL as
// Detail), or search the web (Target is the search provider, Detail the query).
public sealed record WebAsk(bool Search, string Target, string Detail);

// A web tool hit something the user hasn't allowed yet.
public sealed class WebAskException(WebAsk ask) : ToolException(ask.Search
    ? "Searching the web needs the user's OK, and there is nobody to ask."
    : $"Fetching from {ask.Target} needs the user's OK, and there is nobody to ask.")
{
    public WebAsk Ask { get; } = ask;
}

// The domains the user allowed fetching from, and whether searches are allowed. Lasts until the app closes.
public sealed class WebAccess
{
    private readonly HashSet<string> domains = new(StringComparer.OrdinalIgnoreCase);
    private bool searches;

    // "www.example.com" and "example.com" are one domain to the user.
    public static string Domain(Uri uri)
    {
        string host = uri.IsDefaultPort ? uri.IdnHost : $"{uri.IdnHost}:{uri.Port}";
        return host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? host[4..] : host;
    }

    public void CheckFetch(Uri uri)
    {
        string domain = Domain(uri);
        lock (domains)
            if (!domains.Contains(domain))
                throw new WebAskException(new WebAsk(false, domain, uri.ToString()));
    }

    public void CheckSearch(string provider, string query)
    {
        if (!searches)
            throw new WebAskException(new WebAsk(true, provider, query));
    }

    public void Allow(WebAsk ask) => Set(ask, true);

    public void Forget(WebAsk ask) => Set(ask, false);

    private void Set(WebAsk ask, bool allowed)
    {
        if (ask.Search) {
            searches = allowed;
            return;
        }
        lock (domains)
            if (allowed)
                domains.Add(ask.Target);
            else
                domains.Remove(ask.Target);
    }
}
