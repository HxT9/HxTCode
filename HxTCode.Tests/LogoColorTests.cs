namespace HxTCode.Tests;

public class LogoColorTests
{
    [Theory]
    [InlineData(UiStyle.Classic, false)]
    [InlineData(UiStyle.Ocean, false)]
    [InlineData(UiStyle.Forest, false)]
    [InlineData(UiStyle.Mono, false)]
    [InlineData(UiStyle.Aurora, false)]
    [InlineData(UiStyle.Daylight, true)]
    [InlineData(UiStyle.Paper, true)]
    public void HxTIsYellowOnDarkAndBlueOnLight(UiStyle style, bool light)
    {
        Palette palette = UiStyles.PaletteOf(style);

        Assert.Equal(light, palette.IsLight);
        Assert.Equal(light ? palette.Agent : 0xFFD75F, palette.Logo);
    }
}
