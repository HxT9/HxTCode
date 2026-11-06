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

    public static string Speed(ChatStats stats) =>
        $"[{Math.Round(stats.PromptPerSecond):0} pp/{Math.Round(stats.OutputPerSecond):0} tgs]";

    public static string Context(int used, int? max) => max is { } m ? $"{Count(used)}/{Count(m)}" : Count(used);

    public static string Tokens(ChatUsage usage) => $"[{Count(usage.In)} in/{Count(usage.Out)} out/{Count(usage.Cached)} cached]";
}
