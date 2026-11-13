using System.Text.RegularExpressions;

namespace HxTCode;

// A long paste shows in the prompt as "[Pasted Text #N]", so the prompt stays small; sending puts
// each text back in its place. A pasted picture shows as "[Image #N]" and goes as its @mention.
public sealed partial class PastedTexts
{
    // Pastes with more lines than this are folded.
    public const int FoldOver = 4;

    private readonly List<string> texts = [];
    private readonly List<string> images = [];

    // True when `text` has more than FoldOver lines (a last newline making none).
    public static bool Folds(string text)
    {
        string body = text.ReplaceLineEndings("\n");
        if (body.EndsWith('\n'))
            body = body[..^1];
        return body.Count(c => c == '\n') + 1 > FoldOver;
    }

    // The marker that stands for `text` in the prompt.
    public string Add(string text)
    {
        texts.Add(text);
        return $"[Pasted Text #{texts.Count}]";
    }

    // The marker that stands for the picture saved at `path`.
    public string AddImage(string path)
    {
        images.Add(path);
        return $"[Image #{images.Count}]";
    }

    // `prompt` with every marker replaced by its text; one with nothing behind it stays.
    public string Expand(string prompt) =>
        Marker().Replace(prompt, m => {
            List<string> list = m.Groups[1].Value == "Image" ? images : texts;
            if (!int.TryParse(m.Groups[2].Value, out int n) || n < 1 || n > list.Count)
                return m.Value;
            return list == images ? Mentions.Quote(images[n - 1]) : texts[n - 1];
        });

    [GeneratedRegex(@"\[(Pasted Text|Image) #(\d+)\]")]
    private static partial Regex Marker();
}
