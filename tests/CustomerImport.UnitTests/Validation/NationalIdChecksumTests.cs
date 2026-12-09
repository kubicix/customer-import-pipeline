using CustomerImport.Application.Validation;

namespace CustomerImport.UnitTests.Validation;

public class NationalIdChecksumTests
{
    [Theory]
    [InlineData("10000000146")]
    [InlineData("11111111110")]
    public void Valid_numbers_pass(string value)
    {
        Assert.True(NationalIdChecksum.IsValid(value));
    }

    [Theory]
    [InlineData("10000000147")] // wrong 11th digit
    [InlineData("10000000156")] // wrong 10th digit
    [InlineData("00000000000")] // first digit 0
    [InlineData("1000000014")] // 10 digits
    [InlineData("1000000014a")] // not a digit
    [InlineData("")]
    public void Invalid_numbers_fail(string value)
    {
        Assert.False(NationalIdChecksum.IsValid(value));
    }
}
