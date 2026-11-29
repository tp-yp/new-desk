using Xunit;

namespace NewDesk.Core.Tests;

public class KeyboardLayoutTests
{
    [Theory]
    [InlineData("שדג", "asd")]
    [InlineData("מםאקפשג", "notepad")]
    [InlineData("ןמאקרמקא קגעק", "internet edge")]
    [InlineData("akuo", "שלום")]
    [InlineData("NJACUI", "מחשבון")]
    [InlineData("vtk", "האל")]
    [InlineData("'ם/", "woq")]
    public void Keys_are_read_on_the_other_layout(string typed, string meant) =>
        Assert.Equal(meant, KeyboardLayouts.OtherLayout(typed));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("123")]
    [InlineData("word מילה")]
    public void Nothing_to_convert(string typed) => Assert.Null(KeyboardLayouts.OtherLayout(typed));

    [Fact]
    public void Converting_twice_gives_back_the_text() =>
        Assert.Equal("notepad", KeyboardLayouts.OtherLayout(KeyboardLayouts.OtherLayout("notepad")!));
}
