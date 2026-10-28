using HxTCode.Connections;

namespace HxTCode.Tests;

public class ThinkTagSplitterTests
{
    private static List<ChatChunk> Split(params string[] pieces)
    {
        var splitter = new ThinkTagSplitter();
        var chunks = pieces.SelectMany(splitter.Feed).ToList();
        chunks.AddRange(splitter.Flush());
        return chunks;
    }

    private static string Of(List<ChatChunk> chunks, ChunkKind kind) =>
        string.Concat(chunks.Where(c => c.Kind == kind).Select(c => c.Text));

    [Fact]
    public void PlainTextIsAllAnswer()
    {
        var chunks = Split("hello ", "world");

        Assert.Equal("hello world", Of(chunks, ChunkKind.Text));
        Assert.Empty(Of(chunks, ChunkKind.Reasoning));
    }

    [Fact]
    public void ThinkBlockIsReasoning()
    {
        var chunks = Split("<think>let me see</think>The answer");

        Assert.Equal("let me see", Of(chunks, ChunkKind.Reasoning));
        Assert.Equal("The answer", Of(chunks, ChunkKind.Text));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    public void TagsCutAcrossPiecesStillSplit(int size)
    {
        string text = "<think>a b</think>c d";
        var pieces = Enumerable.Range(0, (text.Length + size - 1) / size)
            .Select(i => text.Substring(i * size, Math.Min(size, text.Length - i * size))).ToArray();

        var chunks = Split(pieces);

        Assert.Equal("a b", Of(chunks, ChunkKind.Reasoning));
        Assert.Equal("c d", Of(chunks, ChunkKind.Text));
    }

    [Fact]
    public void ChunksComeInOrder()
    {
        var chunks = Split("x<think>y</think>z");

        Assert.Equal([ChatChunk.Answer("x"), ChatChunk.Thought("y"), ChatChunk.Answer("z")], chunks);
    }

    [Fact]
    public void LessThanThatIsNoTagStaysAnswer()
    {
        var chunks = Split("a < b", " <th", "ing>");

        Assert.Equal("a < b <thing>", Of(chunks, ChunkKind.Text));
    }

    [Fact]
    public void UnclosedThinkingAtTheEndIsReasoning()
    {
        var chunks = Split("<think>still going </thi");

        Assert.Equal("still going </thi", Of(chunks, ChunkKind.Reasoning));
        Assert.Empty(Of(chunks, ChunkKind.Text));
    }
}
