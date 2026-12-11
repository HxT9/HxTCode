using HxTCode.Native;

namespace HxTCode.Tests;

public class LongTurnsTests
{
    private DateTime clock = new(2026, 10, 31, 12, 0, 0, DateTimeKind.Utc);
    private readonly LongTurns turns;
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(10);

    public LongTurnsTests() => turns = new LongTurns(() => clock);

    private LongTurn? After(int seconds, NotifyMode mode = NotifyMode.Bell)
    {
        turns.Start();
        clock += TimeSpan.FromSeconds(seconds);
        return turns.End(mode, Threshold);
    }

    [Fact]
    public void AShortTurnIsNotWorthANotice() => Assert.Null(After(9));

    [Fact]
    public void ALongTurnIsAndAlertsWhenFocusIsUnknown() =>
        Assert.Equal(new LongTurn(TimeSpan.FromSeconds(10), Alert: true), After(10));

    [Fact]
    public void OffMeansNothing() => Assert.Null(After(60, NotifyMode.Off));

    [Fact]
    public void WhileTheWindowIsFocusedOnlyTheNoteShows()
    {
        turns.Focus(true);

        Assert.Equal(new LongTurn(TimeSpan.FromSeconds(30), Alert: false), After(30));
    }

    [Fact]
    public void AWindowThatLostTheFocusIsAlerted()
    {
        turns.Focus(true);
        turns.Focus(false);

        Assert.True(After(30)!.Alert);
    }

    [Fact]
    public void ATurnEndsOnce()
    {
        After(30);
        clock += TimeSpan.FromSeconds(30);

        Assert.Null(turns.End(NotifyMode.Bell, Threshold));
    }

    [Fact]
    public void AnsweringAQuestionStartsTheClockAgain()
    {
        // Long until the question, then quick after the user answered it.
        Assert.NotNull(After(20));
        Assert.Null(After(5));
    }

    [Fact]
    public void AZeroThresholdNotifiesEveryTurn()
    {
        turns.Start();

        Assert.NotNull(turns.End(NotifyMode.Bell, TimeSpan.Zero));
    }

    [Theory]
    [InlineData(TurnEnd.Answered, 42, "Answer done in 42s")]
    [InlineData(TurnEnd.Failed, 12, "Answer failed in 12s")]
    [InlineData(TurnEnd.Asking, 75, "A question waits for you (after 1m 15s)")]
    [InlineData(TurnEnd.CommandDone, 600, "Command done in 10m 0s")]
    public void TheNoteSaysWhatAndHowLong(TurnEnd end, int seconds, string text) =>
        Assert.Equal(text, LongTurns.Text(end, TimeSpan.FromSeconds(seconds)));

    // The line under each answer: how long it took and when it was done.
    [Theory]
    [InlineData(91, "Worked for 1m 31s - done 14:18")]
    [InlineData(7, "Worked for 7s - done 14:18")]
    [InlineData(3725, "Worked for 1h 2m 5s - done 14:18")]
    public void UnderEachAnswerHowLongAndWhen(int seconds, string text) =>
        Assert.Equal(text, LongTurns.Worked(TimeSpan.FromSeconds(seconds), new DateTime(2026, 12, 11, 14, 18, 40)));

    [Theory]
    [InlineData("15", 15)]
    [InlineData(" 30s ", 30)]
    [InlineData("0", 0)]
    [InlineData("soon", 10)]
    [InlineData("-5", 10)]
    public void SecondsAreReadFromTheSettings(string text, int seconds) =>
        Assert.Equal(seconds, NotifyModes.Seconds(text, 10));

    [Fact]
    public void EveryModeHasAName() => Assert.Equal(Enum.GetValues<NotifyMode>().Length, NotifyModes.Names.Length);

    [Fact]
    public void TheFlagsMatchTheNativeOnes()
    {
        Assert.Equal(1, (int)NotifyFlags.Bell);
        Assert.Equal(2, (int)NotifyFlags.System);
        Assert.Equal(14, (int)EventType.Focus);
    }
}

public class NotifySettingsTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "hxtcode-notify-" + Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(folder, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(folder))
            Directory.Delete(folder, true);
    }

    [Fact]
    public void DefaultsToBellAndSystemAfterTenSeconds()
    {
        var ui = new UiOptions();

        Assert.Equal(NotifyMode.BellAndSystem, ui.Notify);
        Assert.Equal(10, ui.NotifyAfterSeconds);
    }

    [Fact]
    public void IsSavedByName()
    {
        new Settings { Ui = { Notify = NotifyMode.Bell, NotifyAfterSeconds = 25 } }.Save(FilePath);

        Assert.Contains("\"Bell\"", File.ReadAllText(FilePath));
        Settings loaded = Settings.Load(FilePath);
        Assert.Equal(NotifyMode.Bell, loaded.Ui.Notify);
        Assert.Equal(25, loaded.Ui.NotifyAfterSeconds);
    }

    [Fact]
    public void AnOldFileGetsTheDefaults()
    {
        Directory.CreateDirectory(folder);
        // ShowFolder is gone (the folder is in the box at the top): it's just skipped.
        File.WriteAllText(FilePath, "{\"Ui\":{\"ShowFolder\":false,\"ShowSpeed\":false}}");

        Settings loaded = Settings.Load(FilePath);

        Assert.False(loaded.Ui.ShowSpeed);
        Assert.Equal(NotifyMode.BellAndSystem, loaded.Ui.Notify);
        Assert.Equal(10, loaded.Ui.NotifyAfterSeconds);
    }
}
