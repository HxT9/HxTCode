using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using Jint;
using Jint.Native;
using Jint.Runtime;

namespace HxTCode.Tools;

// Runs a workflow's JavaScript: agent(), parallel(), pipeline(), phase() and log(). The script runs on
// a thread of its own (the engine isn't thread safe); the agents' answers come back to that thread,
// which resolves their promises. Its result is what the script returns, as text (JSON but for a string).
public static partial class WorkflowScript
{
    // An agent the script asked for: what to do, its label, its kind ("explore" or "general").
    public sealed record Ask(string Prompt, string Label, string Kind);

    public sealed class ScriptException(string message) : Exception(message);

    // Helpers in JS around the engine's own: __agent gives a promise of the agent's answer.
    private const string Prelude = """
        const args = (() => { if (__args == null) return undefined; try { return JSON.parse(__args); } catch { return __args; } })();
        function agent(prompt, options) {
            options = options || {};
            if (options.phase) phase(String(options.phase));
            return __agent(String(prompt), String(options.label || ''), String(options.type || 'general'));
        }
        function parallel(tasks) { return Promise.all(tasks.map(t => typeof t === 'function' ? t() : t)); }
        function pipeline(items, ...stages) {
            return Promise.all(items.map(async item => {
                let value = item;
                for (const stage of stages) value = await stage(value);
                return value;
            }));
        }
        """;

    public static Task<string> RunAsync(string source, string? args, Func<Ask, CancellationToken, Task<string>> agent,
        Action<string> phase, Action<string> log, CancellationToken cancel) =>
        Task.Factory.StartNew(() => Run(source, args, agent, phase, log, cancel), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);

    // "export const meta = { name: 'review', ... }" → "review".
    public static string? Name(string source) => MetaName().Match(source) is { Success: true } m ? m.Groups[1].Value : null;

    private static string Run(string source, string? args, Func<Ask, CancellationToken, Task<string>> agent,
        Action<string> phase, Action<string> log, CancellationToken cancel)
    {
        using var inbox = new BlockingCollection<Action>();
        int pending = 0;
        string? result = null;
        string? error = null;
        bool over = false;
        using var engine = new Engine(o => o.CancellationToken(cancel).LimitRecursion(512));
        engine.SetValue("__args", args);
        engine.SetValue("__agent", new Func<string, string, string, JsValue>((prompt, label, kind) => {
            var promise = engine.Advanced.RegisterPromise();
            ++pending;
            agent(new Ask(prompt, label.Length > 0 ? label : Short(prompt), kind), cancel).ContinueWith(t => inbox.Add(() => {
                --pending;
                if (t.IsCompletedSuccessfully)
                    promise.Resolve(new JsString(t.Result));
                else
                    promise.Reject(new JsString(t.Exception?.InnerException?.Message ?? "the agent was stopped"));
            }), TaskScheduler.Default);
            return promise.Promise;
        }));
        engine.SetValue("__done", new Action<string?>(text => { result = text; over = true; }));
        engine.SetValue("__fail", new Action<string>(text => { error = text; over = true; }));
        engine.SetValue("phase", new Action<string>(title => phase(title)));
        engine.SetValue("log", new Action<JsValue>(text => log(text.ToString())));
        try {
            engine.Execute(Prelude);
            engine.Execute(Wrap(source));
            engine.Advanced.ProcessTasks();
            while (!over) {
                if (pending == 0 && inbox.Count == 0)
                    throw new ScriptException("The script waits for something that never comes (an await with no agent behind it).");
                inbox.Take(cancel)();
                engine.Advanced.ProcessTasks();
            }
        }
        catch (ExecutionCanceledException) {
            throw new OperationCanceledException(cancel);
        }
        catch (JavaScriptException e) {
            throw new ScriptException($"{e.Message} (line {e.Location.Start.Line})");
        }
        catch (Acornima.ParseErrorException e) {
            throw new ScriptException(e.Message);
        }
        return error != null ? throw new ScriptException(error) : result ?? "(the script returned nothing)";
    }

    // In an async function, so the script can await and return at its top; the first line is the
    // script's own (errors say its line numbers).
    private static string Wrap(string source) =>
        "(async function () { " + ExportMeta().Replace(source, "const meta =") + "\n})().then(" +
        "v => __done(v === undefined ? null : typeof v === 'string' ? v : JSON.stringify(v, null, 2)), " +
        "e => __fail(e && e.message ? String(e.message) : String(e)));";

    private static string Short(string text)
    {
        string line = text.ReplaceLineEndings(" ").Trim();
        return line.Length <= 40 ? line : line[..39] + "…";
    }

    [GeneratedRegex(@"^\s*export\s+const\s+meta\s*=", RegexOptions.Multiline)]
    private static partial Regex ExportMeta();

    [GeneratedRegex(@"name\s*:\s*['""]([^'""]+)['""]")]
    private static partial Regex MetaName();
}
