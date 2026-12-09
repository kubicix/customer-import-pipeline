using System.Globalization;
using CustomerImport.Domain.Imports;

namespace CustomerImport.UnitTests.Validation;

public class DateRuleTests
{
    [Theory]
    [InlineData("2024-01-05", "2024-01-05T00:00:00Z")]
    [InlineData("05.01.2024", "2024-01-05T00:00:00Z")]
    [InlineData("2024-01-05T10:30:00", "2024-01-05T10:30:00Z")] // no offset means UTC
    [InlineData("2024-01-05T10:30:00Z", "2024-01-05T10:30:00Z")]
    [InlineData("2024-01-05T10:30:00+03:00", "2024-01-05T07:30:00Z")]
    [InlineData("05.01.2024 10:30:00", "2024-01-05T10:30:00Z")]
    public void Created_date_formats_are_converted_to_utc(string input, string expectedUtc)
    {
        var row = ValidationTestSupport.ValidRow() with { CreatedDate = input };

        var result = ValidationTestSupport.CreateValidator().Validate(row);

        Assert.True(result.IsValid);
        Assert.Equal(DateTimeOffset.Parse(expectedUtc, CultureInfo.InvariantCulture), result.Customer!.RegisteredAt);
        Assert.Equal(TimeSpan.Zero, result.Customer.RegisteredAt.Offset);
    }

    [Theory]
    [InlineData("1900-01-01")]
    [InlineData("01.01.1900")]
    [InlineData("2026-12-01")] // today is allowed
    public void Birth_date_inside_bounds_is_accepted(string input)
    {
        var row = ValidationTestSupport.ValidRow() with { BirthDate = input, CreatedDate = "2026-12-01" };

        var result = ValidationTestSupport.CreateValidator().Validate(row);

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("1899-12-31")]
    [InlineData("2026-12-02")]
    [InlineData("1990/04/15")]
    [InlineData("1990-02-30")]
    [InlineData("not a date")]
    public void Birth_date_outside_bounds_or_format_is_rejected(string input)
    {
        var row = ValidationTestSupport.ValidRow() with { BirthDate = input };

        var result = ValidationTestSupport.CreateValidator().Validate(row);

        var error = Assert.Single(result.Errors);
        Assert.Equal(RowErrorCodes.BIRTH_DATE_INVALID, error.Code);
    }

    [Theory]
    [InlineData("2026-12-02T00:00:00")] // exactly now + 1 day is allowed
    [InlineData("2026-12-01T12:00:00")]
    public void Created_date_up_to_one_day_ahead_is_accepted(string input)
    {
        var row = ValidationTestSupport.ValidRow() with { CreatedDate = input };

        var result = ValidationTestSupport.CreateValidator().Validate(row);

        Assert.True(result.IsValid);
    }

    [Theory]
    [InlineData("2026-12-02T00:00:01")]
    [InlineData("2030-01-01")]
    [InlineData("2024-13-01")]
    public void Created_date_too_far_ahead_or_malformed_is_rejected(string input)
    {
        var row = ValidationTestSupport.ValidRow() with { CreatedDate = input };

        var result = ValidationTestSupport.CreateValidator().Validate(row);

        var error = Assert.Single(result.Errors);
        Assert.Equal(RowErrorCodes.CREATED_DATE_INVALID, error.Code);
    }

    [Fact]
    public void Created_date_on_the_birth_day_is_accepted()
    {
        var row = ValidationTestSupport.ValidRow() with { BirthDate = "2024-01-05", CreatedDate = "2024-01-05T09:00:00" };

        var result = ValidationTestSupport.CreateValidator().Validate(row);

        Assert.True(result.IsValid);
    }

    [Fact]
    public void Invalid_birth_date_does_not_add_a_created_date_error()
    {
        var row = ValidationTestSupport.ValidRow() with { BirthDate = "garbage" };

        var result = ValidationTestSupport.CreateValidator().Validate(row);

        var error = Assert.Single(result.Errors);
        Assert.Equal(RowErrorCodes.BIRTH_DATE_INVALID, error.Code);
    }
}
