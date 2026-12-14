namespace HxTCode.Telegram;

// A button under a message: its label, and what a press on it sends back.
public sealed record Button(string Text, string Data);

// What came from Telegram: a message's text, or a press on a button (PressId, Data, and the message it's under).
public sealed record Incoming(long Chat, long User, string? Text, string? PressId = null, string? Data = null, int? Message = null);

// The few things the bot does on Telegram (the real one is TelegramApi). Buttons go one per row.
public interface ITelegram
{
    // The new message's id.
    Task<int> SendAsync(long chat, string text, IReadOnlyList<Button>? buttons = null, CancellationToken cancel = default);
    // Its text again, and its buttons (none: they're gone).
    Task EditAsync(long chat, int message, string text, IReadOnlyList<Button>? buttons = null, CancellationToken cancel = default);
    // A button press was seen (`text` shows on top of the chat for a moment).
    Task PressedAsync(string pressId, string? text = null, CancellationToken cancel = default);
    // The "/" menu: each command's name (no "/") and what it does.
    Task SetCommandsAsync(IReadOnlyList<(string Name, string Does)> commands, CancellationToken cancel = default);
}
