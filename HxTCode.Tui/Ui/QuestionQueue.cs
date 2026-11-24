using HxTCode.Agent;

namespace HxTCode.Ui;

// The session's questions, one on screen at a time, in the order they came. While the chat is hidden
// (in /settings) they wait, unanswered, and show once it's back.
internal sealed class QuestionQueue
{
    private readonly List<QuestionAsked> waiting = [];

    // The one on screen.
    public QuestionAsked? Open { get; private set; }

    public int Waiting => waiting.Count;

    // A question came: true when it shows now (the chat is shown and none is open), else it waits.
    public bool Came(QuestionAsked question, bool shown)
    {
        if (shown && Open == null) {
            Open = question;
            return true;
        }
        waiting.Add(question);
        return false;
    }

    // Answered (here or elsewhere): it's gone, open or waiting.
    public void Closed(int id)
    {
        waiting.RemoveAll(q => q.Id == id);
        if (Open?.Id == id)
            Open = null;
    }

    public bool IsWaiting(int id) => waiting.Any(q => q.Id == id);

    // The chat hides: the open one goes back to the front, unanswered. False when none was open.
    public bool Hide()
    {
        if (Open == null)
            return false;
        waiting.Insert(0, Open);
        Open = null;
        return true;
    }

    // The next one to show, when none is open.
    public QuestionAsked? Next()
    {
        if (Open != null || waiting.Count == 0)
            return null;
        Open = waiting[0];
        waiting.RemoveAt(0);
        return Open;
    }
}
