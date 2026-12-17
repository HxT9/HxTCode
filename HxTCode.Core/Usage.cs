using System.Globalization;
using HxTCode.Connections;

namespace HxTCode;

// A session's tokens so far: read new (not from cache), written, read from cache; and how full the
// context was at the last request. Live is the request running, already counted in.
public sealed record ChatUsage(int In, int Out, int Cached, int Context, ChatStats? Live = null)
{
    public static readonly ChatUsage None = new(0, 0, 0, 0);

    public ChatUsage Plus(ChatStats stats, bool live) =>
        new(In + stats.PromptTokens - stats.CachedTokens, Out + stats.OutputTokens, Cached + stats.CachedTokens, stats.PromptTokens + stats.OutputTokens,
            live ? stats : null);
}

// How the numbers read on screen.
public static class UsageText
{
    // 999, 1.2k, 12.3k, 131k, 2.5M.
    public static string Count(int count)
    {
        static string Short(double value, string unit) =>
            (value >= 100 ? Math.Round(value).ToString(CultureInfo.InvariantCulture)
                : Math.Round(value, 1).ToString("0.#", CultureInfo.InvariantCulture)) + unit;
        return count switch {
            < 1000 => count.ToString(CultureInfo.InvariantCulture),
            < 1_000_000 => Short(count / 1000.0, "k"),
            _ => Short(count / 1_000_000.0, "M"),
        };
    }

    // `live`: the writing speed now, when the server says it (else the average so far).
    public static string Speed(ChatStats stats, bool live = false) =>
        $"[{Math.Round(stats.PromptPerSecond):0} pp/{Math.Round(live && stats.OutputPerSecondNow > 0 ? stats.OutputPerSecondNow : stats.OutputPerSecond):0} tgs]";

    // "Reading the prompt 46% · 1.2k/2.6k, 800 cached · 950 tok/s" (the speed when `speed`).
    public static string Reading(ChatStats stats, bool speed)
    {
        PromptRead read = stats.Reading ?? new PromptRead(stats.PromptTokens, stats.PromptTokens);
        int percent = read.Total > 0 ? (int)(100L * read.Processed / read.Total) : 100;
        return $"Reading the prompt {percent}% · {Count(read.Processed)}/{Count(read.Total)}" +
            (stats.CachedTokens > 0 ? $", {Count(stats.CachedTokens)} cached" : "") +
            (speed && stats.PromptPerSecond > 0 ? $" · {Math.Round(stats.PromptPerSecond):0} tok/s" : "");
    }

    public static string Context(int used, int? max) => max is { } m ? $"{Count(used)}/{Count(m)}" : Count(used);

    // How full the context is, 0-100 (rounded down); null without its size.
    public static int? Percent(int used, int? max) => max is > 0 and var m ? Math.Min(100, (int)(used * 100L / m)) : null;

    public static string Tokens(ChatUsage usage) => $"[{Count(usage.In)} in/{Count(usage.Out)} out/{Count(usage.Cached)} cached]";
}
