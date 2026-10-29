namespace HxTCode;

// What was sent from the prompt, walked with Up/Down like a shell. The text being typed when the
// walk starts is kept as the newest entry, so Down past the end gives it back.
public sealed class InputHistory
{
    private readonly List<string> entries = [];
    // Entry shown now; entries.Count while not walking.
    private int at;
    private string draft = "";

    public IReadOnlyList<string> Entries => entries;

    public void Add(string text)
    {
        if (text.Length > 0 && (entries.Count == 0 || entries[^1] != text))
            entries.Add(text);
        Reset();
    }

    // Stops walking: the next Up starts from the newest entry again.
    public void Reset() => at = entries.Count;

    // The entry before the one shown, null at the oldest.
    public string? Older(string current)
    {
        if (at == 0)
            return null;
        if (at == entries.Count)
            draft = current;
        return entries[--at];
    }

    // The entry after the one shown, the draft past the newest, null when not walking.
    public string? Newer()
    {
        if (at >= entries.Count)
            return null;
        return ++at == entries.Count ? draft : entries[at];
    }
}
