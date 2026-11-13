using System.IO.Compression;
using System.Text.Json.Nodes;
using HxTCode.Connections;
using HxTCode.Tools;

namespace HxTCode.Tests;

// Images and files pasted from the clipboard: images go to the model as pictures, files as @mentions.
public sealed class ImageMessageTests : IDisposable
{
    private readonly TempWorkspace temp = new TempWorkspace().WithBytes("shot.png", [0x89, (byte)'P', (byte)'N', (byte)'G', 0, 1]);

    public void Dispose() => temp.Dispose();

    private string Shot => Path.Combine(temp.Root, "shot.png");

    [Theory]
    [InlineData("a.png", "image/png")]
    [InlineData("a.JPG", "image/jpeg")]
    [InlineData("a.jpeg", "image/jpeg")]
    [InlineData("a.gif", "image/gif")]
    [InlineData("a.webp", "image/webp")]
    [InlineData("a.txt", null)]
    [InlineData("png", null)]
    public void ImagesAreKnownByTheirExtension(string path, string? type)
    {
        Assert.Equal(type, Images.MediaType(path));
    }

    [Fact]
    public void AMessageWithImagesSendsThemAsParts()
    {
        var message = new ChatMessage(ChatRole.User, "what is this?", Images: [new ChatImage(Shot, "image/png")]);

        JsonNode json = LocalOpenAiConnection.MessageJson(message);

        var parts = Assert.IsType<JsonArray>(json["content"]);
        Assert.Equal("text", parts[0]!["type"]!.GetValue<string>());
        Assert.Equal("what is this?", parts[0]!["text"]!.GetValue<string>());
        Assert.Equal("image_url", parts[1]!["type"]!.GetValue<string>());
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(Shot)),
            parts[1]!["image_url"]!["url"]!.GetValue<string>());
    }

    [Fact]
    public void AMessageWithoutImagesStaysText()
    {
        JsonNode json = LocalOpenAiConnection.MessageJson(new ChatMessage(ChatRole.User, "hi"));

        Assert.Equal("hi", json["content"]!.GetValue<string>());
    }

    [Fact]
    public void AnImageGoneFromDiskBecomesANote()
    {
        string gone = Path.Combine(temp.Root, "gone.png");
        var message = new ChatMessage(ChatRole.User, "see", Images: [new ChatImage(gone, "image/png")]);

        var parts = Assert.IsType<JsonArray>(LocalOpenAiConnection.MessageJson(message)["content"]);

        Assert.Equal(2, parts.Count);
        Assert.Contains("gone.png", parts[1]!["text"]!.GetValue<string>());
    }

    [Fact]
    public async Task ThePromptsImagesReachTheModel()
    {
        var session = new ChatSession();
        var connection = new FakeConnection("ok");

        await foreach (var _ in session.SendAsync(connection, "look", images: [new ChatImage(Shot, "image/png")])) { }

        ChatMessage sent = connection.Calls[0][^1];
        Assert.Equal("look", sent.Content);
        Assert.Equal(Shot, Assert.Single(sent.Images!).Path);
    }

    [Fact]
    public async Task ImagesSurviveJoiningUserMessages()
    {
        var session = new ChatSession();
        session.AddNote("a note");
        var connection = new FakeConnection("ok");

        await foreach (var _ in session.SendAsync(connection, "look", images: [new ChatImage(Shot, "image/png")])) { }

        ChatMessage sent = connection.Calls[0][^1];
        Assert.Equal("a note\n\nlook", sent.Content);
        Assert.Single(sent.Images!);
    }

    [Fact]
    public void ReadFileSaysWhatAnImageIs()
    {
        ToolResult result = new ReadFileTool(temp.Workspace).Run(new JsonObject { ["path"] = "shot.png" }, default);

        Assert.True(result.Ok);
        Assert.StartsWith("image", result.Summary);
        Assert.Contains("image", result.Text);
    }

    [Fact]
    public async Task AMentionedImageIsAttachedAsAPicture()
    {
        Attached attached = await Mentions.AttachAsync("what is @shot.png?", ToolBox.ReadOnly(temp.Workspace), temp.Workspace);

        ChatImage image = Assert.Single(attached.Images);
        Assert.Equal(Shot, image.Path);
        Assert.Equal("image/png", image.MediaType);
        Assert.Contains("<image path=\"shot.png\"", attached.ForModel);
        Assert.Equal("shot.png", Assert.Single(attached.Paths).Path);
        Assert.Equal("shot.png", Assert.Single(Mentions.Summaries(attached.ForModel)).Path);
    }

    [Fact]
    public async Task APathWithSpacesCanBeQuoted()
    {
        temp.With("my notes/a b.txt", "hello\n");

        Attached attached = await Mentions.AttachAsync("read " + Mentions.Quote("my notes/a b.txt") + " now",
            ToolBox.ReadOnly(temp.Workspace), temp.Workspace);

        Assert.Equal("my notes/a b.txt", Assert.Single(attached.Paths).Path);
    }
}

public sealed class QuotedMentionTests
{
    [Fact]
    public void APlainPathNeedsNoQuotes()
    {
        Assert.Equal("@src/App.cs", Mentions.Quote("src/App.cs"));
    }

    [Fact]
    public void APathWithSpacesIsQuoted()
    {
        Assert.Equal("@\"C:\\My Files\\a.png\"", Mentions.Quote("C:\\My Files\\a.png"));
    }

    [Fact]
    public void AQuotedMentionIsReadWhole()
    {
        var found = Mentions.Parse("see @\"my notes/a b.txt\", and @c.txt");

        Assert.Equal(["my notes/a b.txt", "c.txt"], found.Select(m => m.Path));
    }

    [Fact]
    public void AnUnclosedQuoteReadsToTheSpace()
    {
        Assert.Equal(["\"a"], Mentions.Parse("@\"a b").Select(m => m.Path));
    }
}

public sealed class PastedImageTests
{
    [Theory]
    [InlineData("a\nb\nc\nd", false)]
    [InlineData("a\r\nb\r\nc\r\nd\r\n", false)]
    [InlineData("a\nb\nc\nd\ne", true)]
    public void MoreThanFourLinesFold(string text, bool folds)
    {
        Assert.Equal(folds, PastedTexts.Folds(text));
    }

    [Fact]
    public void AnImageGetsItsOwnNumbersAndBecomesAMention()
    {
        var pastes = new PastedTexts();
        pastes.Add("a\nb\nc\nd\ne");

        string marker = pastes.AddImage("C:\\tmp\\a b.png");

        Assert.Equal("[Image #1]", marker);
        Assert.Equal("see @\"C:\\tmp\\a b.png\" and [Image #2]", pastes.Expand("see [Image #1] and [Image #2]"));
    }
}

public sealed class PngTests
{
    // A bottom-up DIB: its header, then rows from the bottom, each padded to 4 bytes.
    private static byte[] Dib(int width, int height, int bits, byte[][] rowsBottomUp)
    {
        var dib = new List<byte>();
        void Int(int v) => dib.AddRange(BitConverter.GetBytes(v));
        void Short(short v) => dib.AddRange(BitConverter.GetBytes(v));
        Int(40); Int(width); Int(height); Short(1); Short((short)bits); Int(0); Int(0); Int(0); Int(0); Int(0); Int(0);
        foreach (byte[] row in rowsBottomUp) {
            dib.AddRange(row);
            for (int pad = row.Length; pad % 4 != 0; ++pad)
                dib.Add(0);
        }
        return dib.ToArray();
    }

    // The PNG's size and its RGBA rows, top first.
    private static (int Width, int Height, byte[][] Rows) Decode(byte[] png)
    {
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
        int Int(int at) => (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
        int width = Int(16), height = Int(20);
        Assert.Equal(8, png[24]);
        Assert.Equal(6, png[25]);
        var data = new MemoryStream();
        for (int at = 8; at < png.Length;) {
            int length = Int(at);
            string type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            if (type == "IDAT")
                data.Write(png, at + 8, length);
            at += 12 + length;
        }
        data.Position = 0;
        var raw = new MemoryStream();
        using (var z = new ZLibStream(data, CompressionMode.Decompress))
            z.CopyTo(raw);
        byte[] bytes = raw.ToArray();
        var rows = new byte[height][];
        for (int y = 0; y < height; ++y) {
            Assert.Equal(0, bytes[y * (width * 4 + 1)]);
            rows[y] = bytes.AsSpan(y * (width * 4 + 1) + 1, width * 4).ToArray();
        }
        return (width, height, rows);
    }

    [Fact]
    public void A24BitDibBecomesAnOpaquePngTopFirst()
    {
        // Bottom row: blue, green; top row: red, white (BGR order).
        byte[] dib = Dib(2, 2, 24, [[255, 0, 0, 0, 255, 0], [0, 0, 255, 255, 255, 255]]);

        var (width, height, rows) = Decode(Png.FromDib(dib));

        Assert.Equal((2, 2), (width, height));
        Assert.Equal(new byte[] { 255, 0, 0, 255, 255, 255, 255, 255 }, rows[0]);
        Assert.Equal(new byte[] { 0, 0, 255, 255, 0, 255, 0, 255 }, rows[1]);
    }

    [Fact]
    public void A32BitDibWithNoAlphaIsOpaque()
    {
        byte[] dib = Dib(1, 1, 32, [[10, 20, 30, 0]]);

        Assert.Equal(new byte[] { 30, 20, 10, 255 }, Decode(Png.FromDib(dib)).Rows[0]);
    }

    [Fact]
    public void A32BitDibKeepsItsAlpha()
    {
        byte[] dib = Dib(2, 1, 32, [[10, 20, 30, 128, 1, 2, 3, 0]]);

        Assert.Equal(new byte[] { 30, 20, 10, 128, 3, 2, 1, 0 }, Decode(Png.FromDib(dib)).Rows[0]);
    }

    [Fact]
    public void ATopDownDibStaysInOrder()
    {
        byte[] dib = Dib(1, -2, 24, [[0, 0, 255], [255, 0, 0]]);

        var rows = Decode(Png.FromDib(dib)).Rows;

        Assert.Equal(new byte[] { 255, 0, 0, 255 }, rows[0]);
        Assert.Equal(new byte[] { 0, 0, 255, 255 }, rows[1]);
    }

    [Fact]
    public void AnUnknownDibIsRefused()
    {
        Assert.Null(Png.TryFromDib(Dib(1, 1, 8, [[0]])));
        Assert.Null(Png.TryFromDib([1, 2, 3]));
    }
}
