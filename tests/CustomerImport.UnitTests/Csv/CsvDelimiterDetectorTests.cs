using CustomerImport.Infrastructure.Importing;

namespace CustomerImport.UnitTests.Csv;

public class CsvDelimiterDetectorTests
{
    [Theory]
    [InlineData("Customer ID,First Name,Last Name", ',')]
    [InlineData("Customer ID;First Name;Last Name", ';')]
    [InlineData("Customer ID;First Name;Last,Name", ';')]
    [InlineData("\"Customer;ID\",\"First;Name\",Last Name", ',')]
    [InlineData("Customer ID,First Name;Last Name", ',')]
    [InlineData("Customer ID", ',')]
    [InlineData("", ',')]
    public void Picks_the_more_frequent_separator_outside_quotes(string headerLine, char expected)
    {
        Assert.Equal(expected, CsvDelimiterDetector.Detect(headerLine));
    }
}
