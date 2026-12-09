using CustomerImport.Domain.Imports;

namespace CustomerImport.UnitTests.Validation;

public class PhoneRuleTests
{
    [Theory]
    [InlineData("+90 532 123 45 67")]
    [InlineData("05321234567")]
    [InlineData("(532) 123-45-67")]
    public void Accepted_formats_normalize_to_e164(string input)
    {
        var row = ValidationTestSupport.ValidRow() with { Phone = input };

        var result = ValidationTestSupport.CreateValidator().Validate(row);

        Assert.True(result.IsValid);
        Assert.Equal("+905321234567", result.Customer!.Phone);
    }

    [Theory]
    [InlineData("02121234567")] // landline
    [InlineData("532123456")] // 9 digits
    [InlineData("+15551234567")] // other country
    public void Rejected(string input)
    {
        var row = ValidationTestSupport.ValidRow() with { Phone = input };

        var result = ValidationTestSupport.CreateValidator().Validate(row);

        var error = Assert.Single(result.Errors);
        Assert.Equal(RowErrorCodes.PHONE_INVALID, error.Code);
        Assert.Equal("Phone", error.Field);
    }
}
