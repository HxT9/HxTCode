using HxTCode.Agent;
using HxTCode.Ui;

namespace HxTCode.Tests;

// Questions wait while the chat is hidden (in /settings) instead of being answered no, and show one at a time.
public class QuestionQueueTests
{
    private static QuestionAsked Question(int id) => new(id, $"Question {id}", ["Yes", "No"], null, null);

    [Fact]
    public void AQuestionWhileTheChatIsHiddenWaitsUntilItShows()
    {
        var queue = new QuestionQueue();
        Assert.False(queue.Came(Question(1), shown: false));
        Assert.Null(queue.Open);
        Assert.True(queue.IsWaiting(1));

        Assert.Equal(1, queue.Next()?.Id);
        Assert.Equal(1, queue.Open?.Id);
        Assert.Equal(0, queue.Waiting);
    }

    [Fact]
    public void HidingPutsTheOpenOneBackFirstUnanswered()
    {
        var queue = new QuestionQueue();
        Assert.True(queue.Came(Question(1), shown: true));
        queue.Came(Question(2), shown: true);

        Assert.True(queue.Hide());
        Assert.True(queue.IsWaiting(1));
        Assert.Equal(1, queue.Next()?.Id);
        Assert.False(new QuestionQueue().Hide());
    }

    [Fact]
    public void OneAtATimeInOrder()
    {
        var queue = new QuestionQueue();
        queue.Came(Question(1), shown: true);
        Assert.False(queue.Came(Question(2), shown: true));
        Assert.Null(queue.Next());

        queue.Closed(1);
        Assert.Equal(2, queue.Next()?.Id);
    }

    [Fact]
    public void OneAnsweredElsewhereStopsWaiting()
    {
        var queue = new QuestionQueue();
        queue.Came(Question(1), shown: false);
        queue.Came(Question(2), shown: false);
        queue.Closed(1);
        Assert.Equal(2, queue.Next()?.Id);
        Assert.Null(queue.Next());
    }
}
