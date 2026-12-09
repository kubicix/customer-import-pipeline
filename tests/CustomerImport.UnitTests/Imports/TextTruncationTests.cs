using CustomerImport.Application.Imports;

namespace CustomerImport.UnitTests.Imports;

public sealed class TextTruncationTests
{
    private const string Emoji = "\U0001F600";

    [Fact]
    public void Name_of_300_emoji_units_is_cut_to_at_most_255_without_a_lone_surrogate()
    {
        var name = string.Concat(Enumerable.Repeat(Emoji, 150));

        var cut = TextTruncation.Truncate(name, 255);

        Assert.Equal(300, name.Length);
        Assert.True(cut.Length <= 255);
        Assert.Equal(string.Concat(Enumerable.Repeat(Emoji, 127)), cut);
        Assert.False(char.IsSurrogate(cut[^1]) && !char.IsSurrogatePair(cut[^2], cut[^1]));
    }

    [Theory]
    [InlineData("abc", 5, "abc")]
    [InlineData("abcdef", 3, "abc")]
    [InlineData("ab" + Emoji, 4, "ab" + Emoji)]
    [InlineData("ab" + Emoji, 3, "ab")]
    public void Truncate_keeps_short_text_and_cuts_long_text(string value, int maxLength, string expected)
    {
        Assert.Equal(expected, TextTruncation.Truncate(value, maxLength));
    }
}
