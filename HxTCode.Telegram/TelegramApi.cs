using Telegram.Bot;
using Telegram.Bot.Types;
using Telegram.Bot.Types.Enums;
using Telegram.Bot.Types.ReplyMarkups;

namespace HxTCode.Telegram;

// Telegram itself, through Telegram.Bot. It asks for new messages (long polling): no public address
// is needed, it works from behind a router.
public sealed class TelegramApi(string token) : ITelegram
{
    private readonly TelegramBotClient client = new(token);

    public async Task<int> SendAsync(long chat, string text, IReadOnlyList<Button>? buttons = null, CancellationToken cancel = default)
    {
        Message sent = await client.SendMessage(chat, text, replyMarkup: Keyboard(buttons), cancellationToken: cancel);
        return sent.MessageId;
    }

    public Task EditAsync(long chat, int message, string text, IReadOnlyList<Button>? buttons = null, CancellationToken cancel = default) =>
        client.EditMessageText(chat, message, text, replyMarkup: Keyboard(buttons), cancellationToken: cancel);

    public Task PressedAsync(string pressId, string? text = null, CancellationToken cancel = default) =>
        client.AnswerCallbackQuery(pressId, text, cancellationToken: cancel);

    public Task SetCommandsAsync(IReadOnlyList<(string Name, string Does)> commands, CancellationToken cancel = default) =>
        client.SetMyCommands(commands.Select(c => new BotCommand { Command = c.Name, Description = c.Does }), cancellationToken: cancel);

    private static InlineKeyboardMarkup? Keyboard(IReadOnlyList<Button>? buttons) =>
        buttons is { Count: > 0 } ? new InlineKeyboardMarkup(buttons.Select(b => new[] { InlineKeyboardButton.WithCallbackData(b.Text, b.Data) })) : null;

    // Hands what comes in to `on` until `cancel`; a failed poll waits a bit and tries again.
    public async Task RunAsync(Func<Incoming, Task> on, Action<string> log, CancellationToken cancel)
    {
        int offset = 0;
        while (!cancel.IsCancellationRequested) {
            Update[] updates;
            try {
                updates = await client.GetUpdates(offset, timeout: 50, allowedUpdates: [UpdateType.Message, UpdateType.CallbackQuery],
                    cancellationToken: cancel);
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) {
                return;
            }
            catch (Exception e) {
                log($"Telegram: {e.Message}");
                try {
                    await Task.Delay(TimeSpan.FromSeconds(5), cancel);
                }
                catch (OperationCanceledException) {
                    return;
                }
                continue;
            }
            foreach (Update update in updates) {
                offset = update.Id + 1;
                Incoming? incoming = update switch {
                    { Message: { Text: { } text, From: { } from } message } => new Incoming(message.Chat.Id, from.Id, text),
                    { CallbackQuery: { Message: { } message } press } => new Incoming(message.Chat.Id, press.From.Id, null, press.Id, press.Data, message.MessageId),
                    _ => null,
                };
                if (incoming == null)
                    continue;
                try {
                    await on(incoming);
                }
                catch (Exception e) {
                    log($"Telegram: {e.Message}");
                }
            }
        }
    }
}
