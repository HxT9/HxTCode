namespace HxTCode.Connections;

// Some models write their thinking into the answer as <think>...</think>. This splits a stream of
// text pieces into answer and reasoning chunks, even when a tag is cut across two pieces.
public sealed class ThinkTagSplitter
{
    private const string Open = "<think>";
    private const string Close = "</think>";

    private bool thinking;
    // The end of the last piece when it could be the start of a tag.
    private string held = "";

    public IEnumerable<ChatChunk> Feed(string piece)
    {
        string text = held + piece;
        held = "";
        var chunks = new List<ChatChunk>();
        int start = 0;
        while (start < text.Length) {
            string tag = thinking ? Close : Open;
            int at = text.IndexOf(tag, start, StringComparison.Ordinal);
            if (at >= 0) {
                Emit(chunks, text[start..at]);
                thinking = !thinking;
                start = at + tag.Length;
                continue;
            }
            int keep = PartialTagLength(text, start, tag);
            Emit(chunks, text[start..(text.Length - keep)]);
            held = text[(text.Length - keep)..];
            break;
        }
        return chunks;
    }

    // Whatever was held back because it looked like the start of a tag, now that nothing follows.
    public IEnumerable<ChatChunk> Flush()
    {
        var chunks = new List<ChatChunk>();
        Emit(chunks, held);
        held = "";
        return chunks;
    }

    private void Emit(List<ChatChunk> chunks, string text)
    {
        if (text.Length > 0)
            chunks.Add(new ChatChunk(thinking ? ChunkKind.Reasoning : ChunkKind.Text, text));
    }

    // How many chars at the end of text[start..] are a prefix of `tag`.
    private static int PartialTagLength(string text, int start, string tag)
    {
        for (int length = Math.Min(tag.Length - 1, text.Length - start); length > 0; --length)
            if (string.CompareOrdinal(text, text.Length - length, tag, 0, length) == 0)
                return length;
        return 0;
    }
}
