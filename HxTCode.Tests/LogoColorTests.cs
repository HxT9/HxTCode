namespace HxTCode.Tests;

public class LogoColorTests
{
    [Theory]
    [InlineData(UiStyle.Dark)]
    [InlineData(UiStyle.Starry)]
    public void HxTIsYellow(UiStyle style) =>
        Assert.Equal(0xFFD866, UiStyles.PaletteOf(style).Logo);
}
