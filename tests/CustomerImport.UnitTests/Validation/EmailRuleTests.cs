using CustomerImport.Domain.Imports;

namespace CustomerImport.UnitTests.Validation;

public class EmailRuleTests
{
    [Theory]
    [InlineData("a@b.co")]
    [InlineData("first.last+tag@sub.example.com")]
    [InlineData("  Padded@Example.COM  ")]
    public void Well_formed_addresses_are_accepted_and_lowercased(string input)
    {
        var row = ValidationTestSupport.ValidRow() with { Email = input };

        var result = ValidationTestSupport.CreateValidator().Validate(row);

        Assert.True(result.IsValid);
        Assert.Equal(input.Trim().ToLowerInvariant(), result.Customer!.Email);
    }

    [Theory]
    [InlineData("no-at-sign.example.com")]
    [InlineData("two@@example.com")]
    [InlineData("user@example")] // no top-level domain
    [InlineData("user@example.c")] // top-level domain shorter than 2
    [InlineData("us er@example.com")]
    [InlineData("user@-.com.")]
    public void Malformed_addresses_are_rejected(string input)
    {
        var row = ValidationTestSupport.ValidRow() with { Email = input };

        var result = ValidationTestSupport.CreateValidator().Validate(row);

        var error = Assert.Single(result.Errors);
        Assert.Equal(RowErrorCodes.EMAIL_INVALID, error.Code);
        Assert.Equal("Email", error.Field);
    }

    [Fact]
    public void Local_part_of_64_characters_is_accepted_and_65_is_rejected()
    {
        var valid = ValidationTestSupport.ValidRow() with { Email = new string('a', 64) + "@example.com" };
        var tooLong = ValidationTestSupport.ValidRow() with { Email = new string('a', 65) + "@example.com" };
        var validator = ValidationTestSupport.CreateValidator();

        Assert.True(validator.Validate(valid).IsValid);
        Assert.False(validator.Validate(tooLong).IsValid);
    }

    [Fact]
    public void Address_of_254_characters_is_accepted_and_255_is_rejected()
    {
        // 64-character local part + "@" + a domain that brings the total to the target length
        var domain254 = BuildDomain(totalLength: 254 - 65);
        var domain255 = BuildDomain(totalLength: 255 - 65);
        var validator = ValidationTestSupport.CreateValidator();

        var atLimit = ValidationTestSupport.ValidRow() with { Email = new string('a', 64) + "@" + domain254 };
        var overLimit = ValidationTestSupport.ValidRow() with { Email = new string('a', 64) + "@" + domain255 };

        Assert.Equal(254, atLimit.Email!.Length);
        Assert.True(validator.Validate(atLimit).IsValid);
        Assert.False(validator.Validate(overLimit).IsValid);
    }

    // One long label plus ".com", exactly totalLength characters.
    private static string BuildDomain(int totalLength)
    {
        const string suffix = ".com";
        var middle = new string('b', totalLength - suffix.Length);
        return middle + suffix;
    }
}
