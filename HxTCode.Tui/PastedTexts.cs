using System.Text.RegularExpressions;

namespace HxTCode;

// A long paste shows in the prompt as "[Pasted Text #N]", so the prompt stays small; sending puts
// each text back in its place.
public sealed partial class PastedTexts
{
    // Pastes with more lines than this are folded.
    public const int FoldOver = 4;

    private readonly List<string> texts = [];

    // The marker that stands for `text` in the prompt.
    public string Add(string text)
    {
        texts.Add(text);
        return $"[Pasted Text #{texts.Count}]";
    }

    // `prompt` with every marker replaced by its text; one with no paste behind it stays.
    public string Expand(string prompt) =>
        Marker().Replace(prompt, m => int.TryParse(m.Groups[1].Value, out int n) && n >= 1 && n <= texts.Count ? texts[n - 1] : m.Value);

    [GeneratedRegex(@"\[Pasted Text #(\d+)\]")]
    private static partial Regex Marker();
}
