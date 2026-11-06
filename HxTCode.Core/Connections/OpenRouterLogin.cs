using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace HxTCode.Connections;

// "Log in with OpenRouter" (OAuth with PKCE): the browser goes to OpenRouter, the user says yes,
// OpenRouter sends the browser back here with a code, and the code is traded for an API key.
// The verifier never leaves this process, so a code caught by someone else is no use to them.
public static class OpenRouterLogin
{
    public const string AuthUrl = "https://openrouter.ai/auth";
    public const string KeysUrl = "https://openrouter.ai/api/v1/auth/keys";

    private static readonly HttpClient SharedClient = new() { Timeout = TimeSpan.FromSeconds(30) };

    // A random verifier, and its SHA-256 in base64url (what OpenRouter sees first).
    public static (string Verifier, string Challenge) Pkce()
    {
        string verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
        return (verifier, Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }

    public static string AuthorizeUrl(string callback, string challenge, string state) =>
        $"{AuthUrl}?callback_url={Uri.EscapeDataString(callback)}&code_challenge={challenge}&code_challenge_method=S256&state={state}";

    // Waits on a localhost port for the browser to come back (`open` gets the page to send it to),
    // then returns the key. Throws ConnectionException when the user says no or OpenRouter refuses.
    public static async Task<string> LoginAsync(Action<string> open, HttpClient? client = null, CancellationToken cancel = default)
    {
        var (verifier, challenge) = Pkce();
        string state = Base64Url(RandomNumberGenerator.GetBytes(16));
        string callback = $"http://localhost:{FreePort()}/";

        using var listener = new HttpListener();
        listener.Prefixes.Add(callback);
        listener.Start();
        using CancellationTokenRegistration stop = cancel.Register(listener.Stop);
        open(AuthorizeUrl(callback, challenge, state));

        HttpListenerContext context;
        try {
            context = await listener.GetContextAsync();
        }
        catch (Exception e) when (cancel.IsCancellationRequested && e is HttpListenerException or ObjectDisposedException) {
            throw new OperationCanceledException(cancel);
        }

        var query = System.Web.HttpUtility.ParseQueryString(context.Request.Url?.Query ?? "");
        string? code = query["code"];
        string? problem = query["state"] != state ? "the answer didn't come from this login"
            : code is not { Length: > 0 } ? $"OpenRouter said no ({query["error"] ?? "no code"})"
            : null;
        await Answer(context.Response, problem == null
            ? "Logged in to OpenRouter. You can close this tab and go back to HxTCode."
            : $"Login failed: {problem}.");
        if (problem != null)
            throw new ConnectionException($"Login failed: {problem}.");

        return await TradeAsync(client ?? SharedClient, code!, verifier, cancel);
    }

    private static async Task<string> TradeAsync(HttpClient client, string code, string verifier, CancellationToken cancel)
    {
        var body = new JsonObject { ["code"] = code, ["code_verifier"] = verifier, ["code_challenge_method"] = "S256" };
        using var content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try {
            response = await client.PostAsync(KeysUrl, content, cancel);
        }
        catch (HttpRequestException e) {
            throw new ConnectionException($"Can't reach OpenRouter: {e.Message}", e);
        }
        using (response) {
            string text = await response.Content.ReadAsStringAsync(cancel);
            JsonNode? json = null;
            try {
                json = JsonNode.Parse(text);
            }
            catch (System.Text.Json.JsonException) { }
            if (response.IsSuccessStatusCode && json?["key"]?.GetValue<string>() is { Length: > 0 } key)
                return key;
            string detail = json?["error"]?["message"]?.ToString() ?? json?["error"]?.ToString() ?? text;
            throw new ConnectionException($"OpenRouter didn't give a key: {(int)response.StatusCode} {detail}".TrimEnd());
        }
    }

    private static async Task Answer(HttpListenerResponse response, string message)
    {
        byte[] page = Encoding.UTF8.GetBytes($"<!doctype html><meta charset=utf-8><title>HxTCode</title><p style=\"font:16px sans-serif\">{WebUtility.HtmlEncode(message)}</p>");
        response.ContentType = "text/html; charset=utf-8";
        response.ContentLength64 = page.Length;
        await response.OutputStream.WriteAsync(page);
        response.Close();
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
