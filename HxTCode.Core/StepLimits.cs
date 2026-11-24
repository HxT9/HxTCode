namespace HxTCode;

// The tool step limits /settings offers, 0 being none.
public static class StepLimits
{
    public static readonly int[] Choices = [25, 50, 100, 200, 500, 0];

    // The choice closest to a limit (a number set by hand in settings.json shows as the nearest).
    public static int Choice(int limit)
    {
        if (limit <= 0)
            return Array.IndexOf(Choices, 0);
        int closest = 0;
        for (int i = 1; i < Choices.Length; ++i)
            if (Choices[i] > 0 && Math.Abs(Choices[i] - limit) < Math.Abs(Choices[closest] - limit))
                closest = i;
        return closest;
    }

    public static string[] ChoiceNames() =>
        [.. Choices.Select(c => c == 0 ? "No limit" : $"{c} steps" + (c == ChatSession.DefaultMaxSteps ? " (default)" : ""))];
}
