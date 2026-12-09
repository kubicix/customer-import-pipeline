using CustomerImport.Application.Imports;

namespace CustomerImport.UnitTests.Imports;

public sealed class CsvCellSanitizerTests
{
    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("+90", "'+90")]
    [InlineData("-x", "'-x")]
    [InlineData("@a", "'@a")]
    [InlineData("\tx", "'\tx")]
    [InlineData("\rx", "'\rx")]
    [InlineData("abc", "abc")]
    [InlineData("a=1", "a=1")]
    [InlineData("", "")]
    public void Sanitize_prefixes_formula_triggers(string input, string expected)
    {
        Assert.Equal(expected, CsvCellSanitizer.Sanitize(input));
    }

    // Excel splits on the separator of its locale (";" in tr-TR), so a segment inside the raw line can become a cell.
    [Theory]
    [InlineData("C1;=HYPERLINK(\"x\");y", "C1;'=HYPERLINK(\"x\");y")]
    [InlineData("a,+905321234567,b", "a,'+905321234567,b")]
    [InlineData("a;-1;@x", "a;'-1;'@x")]
    [InlineData("=1;=2", "'=1;'=2")]
    [InlineData("a;\t1", "a;'\t1")]
    [InlineData("a;\"=1+1\";b", "a;\"'=1+1\";b")]
    [InlineData("a\n=1", "a\n'=1")]
    [InlineData("a\r\n+1", "a\r\n'+1")]
    [InlineData("a,b;c", "a,b;c")]
    [InlineData("a=1;b-2", "a=1;b-2")]
    [InlineData("", "")]
    public void SanitizeRawData_prefixes_formula_triggers_at_the_start_of_every_segment(string input, string expected)
    {
        Assert.Equal(expected, CsvCellSanitizer.SanitizeRawData(input));
    }

    [Theory]
    [InlineData("=1+1", "'=1+1")]
    [InlineData("abc", "abc")]
    public void SanitizeRawData_keeps_the_first_character_rule(string input, string expected)
    {
        Assert.Equal(expected, CsvCellSanitizer.SanitizeRawData(input));
    }
}
