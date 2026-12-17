namespace HxTCode.Tests;

public class ContextColorTests
{
    // Green under half, then yellow, orange from 75%, red from 85%.
    [Theory]
    [InlineData(0, 0x6FE08A)]
    [InlineData(49, 0x6FE08A)]
    [InlineData(50, 0xFFD866)]
    [InlineData(74, 0xFFD866)]
    [InlineData(75, 0xFF9F43)]
    [InlineData(84, 0xFF9F43)]
    [InlineData(85, 0xFF5F5F)]
    [InlineData(100, 0xFF5F5F)]
    public void TheFullerTheWarmer(int percent, int color) =>
        Assert.Equal(color, UiStyles.ContextColor(percent, UiStyles.Dark));
}
