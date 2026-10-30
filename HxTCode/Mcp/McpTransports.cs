using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HxTCode.Mcp;

// Carries JSON-RPC messages to a server and back.
public interface IMcpTransport : IAsyncDisposable
{
    // Starts listening: each message from the server goes to `received`, and `closed` gets why
    // once the server is gone. Both run on a background thread.
    void Start(Action<JsonObject> received, Action<string> closed);

    Task SendAsync(JsonObject message, CancellationToken cancel);
}

// One JSON message per line, both ways (MCP's stdio transport). Lines that aren't JSON objects
// (a server logging to stdout) are skipped.
public class StreamTransport(Stream fromServer, Stream toServer) : IMcpTransport
{
    private readonly SemaphoreSlim writing = new(1, 1);
    private readonly StreamWriter writer = new(toServer, new UTF8Encoding(false)) { NewLine = "\n" };
    private Task? reading;

    public void Start(Action<JsonObject> received, Action<string> closed) =>
        reading = Task.Run(async () => {
            string why = "The server closed the connection.";
            try {
                using var reader = new StreamReader(fromServer, new UTF8Encoding(false));
                while (await reader.ReadLineAsync() is { } line) {
                    if (Parse(line) is { } message)
                        received(message);
                }
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException) {
                why = e.Message;
            }
            closed(Closed(why));
        });

    // Why the stream ended, said better when the transport knows more (a process's exit code).
    protected virtual string Closed(string why) => why;

    internal static JsonObject? Parse(string line)
    {
        if (!line.TrimStart().StartsWith('{'))
            return null;
        try {
            return JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException) {
            return null;
        }
    }

    public async Task SendAsync(JsonObject message, CancellationToken cancel)
    {
        await writing.WaitAsync(cancel);
        try {
            await writer.WriteLineAsync(message.ToJsonString().AsMemory(), cancel);
            await writer.FlushAsync(cancel);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) {
            throw new McpException("The server is gone: " + e.Message);
        }
        finally {
            writing.Release();
        }
    }

    public virtual async ValueTask DisposeAsync()
    {
        try {
            await writer.DisposeAsync();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException) { }
        if (reading != null)
            await Task.WhenAny(reading, Task.Delay(1000));
    }
}

// A server started as a process, talking over its stdin and stdout. Its stderr is kept (the last
// lines), to say why it stopped.
public sealed class StdioTransport : StreamTransport
{
    private const int KeptLines = 10;
    private readonly Process process;
    private readonly Queue<string> errors = new();

    private StdioTransport(Process process) : base(process.StandardOutput.BaseStream, process.StandardInput.BaseStream)
    {
        this.process = process;
        process.ErrorDataReceived += (_, e) => {
            if (e.Data == null)
                return;
            lock (errors) {
                errors.Enqueue(e.Data);
                if (errors.Count > KeptLines)
                    errors.Dequeue();
            }
        };
        process.BeginErrorReadLine();
    }

    public static StdioTransport Start(McpServerConfig config)
    {
        var info = new ProcessStartInfo {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        var (file, prefix) = CommandLine.Resolve(config.Command);
        info.FileName = file;
        foreach (string arg in prefix.Concat(config.Args))
            info.ArgumentList.Add(arg);
        foreach (var (name, value) in config.Env)
            info.Environment[name] = value;
        try {
            Process process = Process.Start(info) ?? throw new McpException($"Couldn't start {config.Command}.");
            return new StdioTransport(process);
        }
        catch (Win32Exception e) {
            // 2: the file isn't there (not on the PATH).
            throw new McpException($"Couldn't start {config.Command}: {(e.NativeErrorCode == 2 ? "command not found." : e.Message)}");
        }
    }

    protected override string Closed(string why)
    {
        // The output ends a moment before the process does.
        process.WaitForExit(2000);
        string said;
        lock (errors)
            said = string.Join("\n", errors);
        string how = process.HasExited ? $"The server exited (code {process.ExitCode})." : why;
        return said.Length > 0 ? how + "\n" + said : how;
    }

    // Closing its input asks it to stop; it gets a moment, then it's killed.
    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        try {
            if (!process.WaitForExit(1000))
                process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or Win32Exception) { }
        process.Dispose();
    }
}

// Finds what to start for a command. On Windows "npx" is npx.cmd: batch files run through cmd /c.
internal static class CommandLine
{
    public static (string File, string[] Prefix) Resolve(string command)
    {
        if (!OperatingSystem.IsWindows())
            return (command, []);
        string? found = Find(command, Environment.GetEnvironmentVariable("PATH") ?? "",
            Environment.GetEnvironmentVariable("PATHEXT") ?? ".COM;.EXE;.BAT;.CMD");
        if (found == null)
            return (command, []);
        string extension = Path.GetExtension(found).ToLowerInvariant();
        return extension is ".cmd" or ".bat" ? ("cmd.exe", ["/c", found]) : (found, []);
    }

    // The file `command` names, looked for like the shell does: as given, or in each PATH folder,
    // with each PATHEXT ending when it has none of its own.
    internal static string? Find(string command, string path, string pathExt)
    {
        string[] endings = Path.HasExtension(command) ? [""] : pathExt.Split(';', StringSplitOptions.RemoveEmptyEntries);
        IEnumerable<string> folders = Path.IsPathRooted(command) || command.Contains('/') || command.Contains('\\')
            ? [""] : path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
        foreach (string folder in folders)
            foreach (string ending in endings) {
                string candidate = Path.Combine(folder, command + ending);
                if (File.Exists(candidate))
                    return Path.GetFullPath(candidate);
            }
        return null;
    }
}

// MCP's streamable HTTP transport: each message is POSTed; the answer comes as JSON or as an SSE
// stream. The server's Mcp-Session-Id goes with every later request.
public sealed class HttpTransport(string url, IReadOnlyDictionary<string, string> headers, HttpMessageHandler? handler = null) : IMcpTransport
{
    private readonly HttpClient http = new(handler ?? new HttpClientHandler(), disposeHandler: true) { Timeout = Timeout.InfiniteTimeSpan };
    private readonly CancellationTokenSource stopping = new();
    private Action<JsonObject> received = _ => { };
    private string? sessionId;
    private string? protocolVersion;

    public string? SessionId => sessionId;

    public void Start(Action<JsonObject> received, Action<string> closed) => this.received = message => {
        // The version the server agreed to goes along with the later requests.
        if (message["result"]?["protocolVersion"] is JsonValue v && v.TryGetValue(out string? version))
            protocolVersion = version;
        received(message);
    };

    public async Task SendAsync(JsonObject message, CancellationToken cancel)
    {
        using var request = Request(HttpMethod.Post);
        request.Content = new StringContent(message.ToJsonString(), Encoding.UTF8, "application/json");
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        HttpResponseMessage response;
        try {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
        }
        catch (HttpRequestException e) {
            throw new McpException(e.Message);
        }
        if (response.Headers.TryGetValues("Mcp-Session-Id", out var ids))
            sessionId = ids.FirstOrDefault() ?? sessionId;
        if (!response.IsSuccessStatusCode) {
            string body = await response.Content.ReadAsStringAsync(cancel);
            response.Dispose();
            throw new McpException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}" +
                (body.Trim().Length > 0 ? ": " + McpProtocol.Shorten(body.Trim(), 200) : ""));
        }
        string type = response.Content.Headers.ContentType?.MediaType ?? "";
        if (type == "text/event-stream") {
            // Read on the side: the answer may come later, after other messages.
            _ = Task.Run(() => ReadEvents(response));
            return;
        }
        using (response) {
            string body = await response.Content.ReadAsStringAsync(cancel);
            if (body.Trim().Length > 0)
                Deliver(body);
        }
    }

    private async Task ReadEvents(HttpResponseMessage response)
    {
        using (response) {
            try {
                using var reader = new StreamReader(await response.Content.ReadAsStreamAsync(stopping.Token));
                await foreach (string data in Sse.Events(reader, stopping.Token))
                    Deliver(data);
            }
            catch (Exception e) when (e is IOException or OperationCanceledException or HttpRequestException or ObjectDisposedException) { }
        }
    }

    // A message, or a batch of them.
    private void Deliver(string json)
    {
        JsonNode? node;
        try {
            node = JsonNode.Parse(json);
        }
        catch (JsonException) {
            return;
        }
        if (node is JsonObject message)
            received(message);
        else if (node is JsonArray batch)
            foreach (JsonNode? item in batch)
                if (item is JsonObject one)
                    received(one);
    }

    private HttpRequestMessage Request(HttpMethod method)
    {
        var request = new HttpRequestMessage(method, url);
        foreach (var (name, value) in headers)
            request.Headers.TryAddWithoutValidation(name, value);
        if (sessionId != null)
            request.Headers.TryAddWithoutValidation("Mcp-Session-Id", sessionId);
        if (protocolVersion != null)
            request.Headers.TryAddWithoutValidation("MCP-Protocol-Version", protocolVersion);
        return request;
    }

    // Ends the session on the server (when it has one), best effort.
    public async ValueTask DisposeAsync()
    {
        stopping.Cancel();
        if (sessionId != null)
            try {
                using var request = Request(HttpMethod.Delete);
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                (await http.SendAsync(request, timeout.Token)).Dispose();
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException) { }
        http.Dispose();
        stopping.Dispose();
    }
}

// Server-sent events: "data:" lines up to a blank line make one event.
public static class Sse
{
    public static async IAsyncEnumerable<string> Events(TextReader reader,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancel = default)
    {
        var data = new StringBuilder();
        bool any = false;
        while (await reader.ReadLineAsync(cancel) is { } line) {
            if (line.Length == 0) {
                if (any)
                    yield return data.ToString();
                data.Clear();
                any = false;
                continue;
            }
            if (!line.StartsWith("data:"))
                continue;
            string value = line[5..];
            if (value.StartsWith(' '))
                value = value[1..];
            if (any)
                data.Append('\n');
            data.Append(value);
            any = true;
        }
        if (any)
            yield return data.ToString();
    }
}
