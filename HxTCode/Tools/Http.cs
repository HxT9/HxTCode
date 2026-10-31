using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace HxTCode.Tools;

// What came back from a GET. Body is empty when the content isn't text (then only the type and
// size are known); Cut: the body was longer than allowed and was cut.
public sealed record Download(Uri Url, int Status, string ContentType, long? Length, byte[] Body, bool Cut, string? Charset)
{
    public bool IsText => Http.IsText(ContentType);

    public bool IsHtml => ContentType is "text/html" or "application/xhtml+xml";

    // The body as text, in the charset the server (or the page) says, UTF-8 when it says none.
    public string Text()
    {
        string? charset = Charset;
        if (charset == null && IsHtml)
            charset = Http.MetaCharset(Encoding.ASCII.GetString(Body, 0, Math.Min(Body.Length, 2048)));
        Encoding encoding = Encoding.UTF8;
        try {
            if (charset != null)
                encoding = Encoding.GetEncoding(charset.Trim('"', '\''));
        }
        catch (ArgumentException) { }
        return encoding.GetString(Body);
    }
}

// Plain GETs for the web tools: a user agent, a timeout, redirects followed by hand (so every hop
// can be checked), and a cap on how much is read.
public static partial class Http
{
    // A browser-like agent (many sites refuse unknown ones) that still says who's asking.
    public const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Safari/537.36 HxTCode/1.0";

    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);
    private const int MaxRedirects = 5;

    private static readonly HttpClient Client = NewClient(DecompressionMethods.All);
    // Without Accept-Encoding: DuckDuckGo refuses requests that have it (403).
    private static readonly HttpClient Plain = NewClient(DecompressionMethods.None);

    private static HttpClient NewClient(DecompressionMethods decompression) => new(new SocketsHttpHandler {
        AllowAutoRedirect = false,
        AutomaticDecompression = decompression,
        ConnectTimeout = TimeSpan.FromSeconds(10),
    }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    // `check` sees every URL before it's asked for, redirects too, and throws to stop. `compressed`:
    // the server may send the body compressed.
    public static Download Get(Uri url, int maxBytes, Action<Uri>? check, CancellationToken cancel, bool compressed = true)
    {
        HttpClient client = compressed ? Client : Plain;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
        timeout.CancelAfter(Timeout);
        try {
            for (int hops = 0; ; ++hops) {
                if (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps)
                    throw new ToolException($"Only http and https addresses can be fetched, not {url}.");
                check?.Invoke(url);
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd(UserAgent);
                request.Headers.Accept.ParseAdd("text/html,application/xhtml+xml,text/plain;q=0.9,*/*;q=0.8");
                using HttpResponseMessage response = client.Send(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
                int status = (int)response.StatusCode;
                if (status is >= 300 and < 400 && response.Headers.Location is { } location) {
                    if (hops >= MaxRedirects)
                        throw new ToolException($"Too many redirects, stopped at {url}.");
                    url = new Uri(url, location);
                    continue;
                }
                if (!response.IsSuccessStatusCode)
                    throw new ToolException($"{url} answered {status} {response.ReasonPhrase}.");
                return Read(url, response, maxBytes, timeout.Token);
            }
        }
        catch (OperationCanceledException) when (!cancel.IsCancellationRequested) {
            throw new ToolException($"{url} took longer than {Timeout.TotalSeconds:0} seconds.");
        }
        catch (HttpRequestException e) {
            throw new ToolException($"Couldn't get {url}: {e.Message}");
        }
    }

    private static Download Read(Uri url, HttpResponseMessage response, int maxBytes, CancellationToken cancel)
    {
        MediaTypeHeaderValue? type = response.Content.Headers.ContentType;
        string contentType = type?.MediaType?.ToLowerInvariant() ?? "";
        long? length = response.Content.Headers.ContentLength;
        if (!IsText(contentType))
            return new Download(url, (int)response.StatusCode, contentType, length, [], false, null);

        using Stream stream = response.Content.ReadAsStream(cancel);
        // A slow trickle still stops at the timeout.
        using CancellationTokenRegistration stop = cancel.Register(response.Dispose);
        var body = new MemoryStream();
        byte[] buffer = new byte[16384];
        bool cut = false;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0) {
            int room = maxBytes - (int)body.Length;
            body.Write(buffer, 0, Math.Min(read, room));
            if (read > room) {
                cut = true;
                break;
            }
        }
        cancel.ThrowIfCancellationRequested();
        return new Download(url, (int)response.StatusCode, contentType, length ?? (cut ? null : body.Length), body.ToArray(), cut, type?.CharSet);
    }

    // Text the model can read; no type at all counts as text.
    public static bool IsText(string contentType) =>
        contentType.Length == 0 || contentType.StartsWith("text/") || contentType.EndsWith("+xml") || contentType.EndsWith("+json")
        || contentType is "application/json" or "application/xml" or "application/javascript" or "application/x-javascript";

    internal static string? MetaCharset(string head) =>
        MetaCharsetRegex().Match(head) is { Success: true } m ? m.Groups[1].Value : null;

    // "12 KB", "3.4 MB".
    public static string Size(long bytes) => bytes switch {
        < 1024 => $"{bytes} bytes",
        < 1024 * 1024 => FormattableString.Invariant($"{bytes / 1024.0:0.#} KB"),
        _ => FormattableString.Invariant($"{bytes / (1024.0 * 1024):0.#} MB"),
    };

    [GeneratedRegex(@"<meta[^>]+charset\s*=\s*[""']?([\w-]+)", RegexOptions.IgnoreCase)]
    private static partial Regex MetaCharsetRegex();
}
