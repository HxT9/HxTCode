namespace HxTCode;

// The model box: the server's models, then a free-text row for anything else.
public static class ModelPicker
{
    // Which row starts checked for `current`: its index in `models`, or the free row
    // (index models.Count) holding it as text. Nothing chosen yet picks the first model.
    public static (int Index, string Custom) Place(IReadOnlyList<string> models, string current)
    {
        if (string.IsNullOrWhiteSpace(current))
            return models.Count > 0 ? (0, "") : (models.Count, "");
        for (int i = 0; i < models.Count; ++i)
            if (models[i] == current)
                return (i, "");
        return (models.Count, current);
    }

    // The model the rows say: the checked one, the free text, or `fallback` when nothing usable is checked.
    public static string Pick(IReadOnlyList<string> models, int checkedIndex, string custom, string fallback)
    {
        if (checkedIndex >= 0 && checkedIndex < models.Count)
            return models[checkedIndex];
        if (checkedIndex == models.Count && !string.IsNullOrWhiteSpace(custom))
            return custom.Trim();
        return fallback;
    }
}
