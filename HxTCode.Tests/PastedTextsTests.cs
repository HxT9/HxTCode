namespace HxTCode.Tests;

// A long paste shows in the prompt as "[Pasted Text #N]"; sending puts the text back in its place.
public class PastedTextsTests
{
    [Fact]
    public void EachPasteGetsTheNextNumber()
    {
        var pastes = new PastedTexts();

        Assert.Equal("[Pasted Text #1]", pastes.Add("a\nb\nc\nd\ne"));
        Assert.Equal("[Pasted Text #2]", pastes.Add("f\ng\nh\ni\nj"));
    }

    [Fact]
    public void SendingPutsTheTextsBack()
    {
        var pastes = new PastedTexts();
        string first = pastes.Add("one\ntwo");
        string second = pastes.Add("three");

        Assert.Equal("look: one\ntwo and three!", pastes.Expand($"look: {first} and {second}!"));
    }

    [Fact]
    public void AMarkerWithNoPasteStaysAsTyped()
    {
        var pastes = new PastedTexts();
        pastes.Add("x");

        Assert.Equal("[Pasted Text #7] x", pastes.Expand("[Pasted Text #7] [Pasted Text #1]"));
    }

    [Fact]
    public void ThePasteTextIsNotReadAsAMarker()
    {
        var pastes = new PastedTexts();
        pastes.Add("[Pasted Text #2]");
        string inner = pastes.Add("y");

        Assert.Equal("[Pasted Text #2]", pastes.Expand("[Pasted Text #1]"));
        Assert.Equal("y", pastes.Expand(inner));
    }
}
