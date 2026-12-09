using System.Globalization;
using CustomerImport.Application.Imports;
using CustomerImport.Application.Validation;
using CustomerImport.Domain.Imports;

namespace CustomerImport.UnitTests.Validation;

public class CustomerRowValidatorTests
{
    private static readonly CustomerRowValidator _validator =
        ValidationTestSupport.CreateValidator();

    [Fact]
    public void Valid_row_produces_normalized_customer()
    {
        var row = ValidationTestSupport.ValidRow() with
        {
            CustomerId = " C-1001 ",
            Email = "Ayse.YILMAZ@Example.com",
            Phone = "0532 123 45 67",
            BirthDate = "15.04.1990",
            CreatedDate = "2024-01-05",
        };

        var result = _validator.Validate(row);

        Assert.True(result.IsValid);
        Assert.Empty(result.Errors);
        var customer = result.Customer!;
        Assert.Equal(2, customer.RowNumber);
        Assert.Equal("C-1001", customer.CustomerNo);
        Assert.Equal("Ayşe", customer.FirstName);
        Assert.Equal("Yılmaz", customer.LastName);
        Assert.Equal("10000000146", customer.NationalId);
        Assert.Equal("ayse.yilmaz@example.com", customer.Email);
        Assert.Equal("+905321234567", customer.Phone);
        Assert.Equal(new DateOnly(1990, 4, 15), customer.BirthDate);
        Assert.Equal(new DateTimeOffset(2024, 1, 5, 0, 0, 0, TimeSpan.Zero), customer.RegisteredAt);
        Assert.Equal("raw", customer.RawLine);
    }

    // The reader keeps a NUL in the fields (only the raw line is cleaned), so the rules must be what rejects it.
    [Theory]
    [InlineData(nameof(RawCustomerRow.CustomerId))]
    [InlineData(nameof(RawCustomerRow.FirstName))]
    [InlineData(nameof(RawCustomerRow.LastName))]
    [InlineData(nameof(RawCustomerRow.NationalId))]
    [InlineData(nameof(RawCustomerRow.Email))]
    [InlineData(nameof(RawCustomerRow.Phone))]
    [InlineData(nameof(RawCustomerRow.BirthDate))]
    [InlineData(nameof(RawCustomerRow.CreatedDate))]
    public void Nul_character_in_any_field_rejects_the_row(string field)
    {
        var valid = ValidationTestSupport.ValidRow();
        var row = field switch
        {
            nameof(RawCustomerRow.CustomerId) => valid with { CustomerId = valid.CustomerId + "\0" },
            nameof(RawCustomerRow.FirstName) => valid with { FirstName = valid.FirstName + "\0" },
            nameof(RawCustomerRow.LastName) => valid with { LastName = valid.LastName + "\0" },
            nameof(RawCustomerRow.NationalId) => valid with { NationalId = valid.NationalId + "\0" },
            nameof(RawCustomerRow.Email) => valid with { Email = valid.Email + "\0" },
            nameof(RawCustomerRow.Phone) => valid with { Phone = valid.Phone + "\0" },
            nameof(RawCustomerRow.BirthDate) => valid with { BirthDate = valid.BirthDate + "\0" },
            _ => valid with { CreatedDate = valid.CreatedDate + "\0" },
        };

        Assert.False(_validator.Validate(row).IsValid);
    }

    [Fact]
    public void Row_with_three_bad_fields_reports_three_errors()
    {
        var row = ValidationTestSupport.ValidRow() with
        {
            NationalId = "10000000147",
            Email = "not-an-email",
            Phone = "123",
        };

        var result = _validator.Validate(row);

        Assert.False(result.IsValid);
        Assert.Equal(
            [RowErrorCodes.NATIONAL_ID_INVALID, RowErrorCodes.EMAIL_INVALID, RowErrorCodes.PHONE_INVALID],
            result.Errors.Select(e => e.Code));
    }

    [Fact]
    public void Blank_fields_report_required_not_format_errors()
    {
        var row = new RawCustomerRow(
            2, "", " ", null, "", "  ", null, "", " ", "raw");

        var result = _validator.Validate(row);

        Assert.Equal(8, result.Errors.Count);
        Assert.All(result.Errors, e => Assert.Equal(RowErrorCodes.REQUIRED_FIELD_MISSING, e.Code));
        Assert.Equal(
            ["Customer ID", "First Name", "Last Name", "National ID", "Email", "Phone", "Birth Date", "Created Date"],
            result.Errors.Select(e => e.Field));
    }

    [Fact]
    public void Structural_error_short_circuits_rules()
    {
        var row = ValidationTestSupport.ValidRow() with
        {
            NationalId = "bad",
            StructuralErrorCode = RowErrorCodes.COLUMN_COUNT_MISMATCH,
        };

        var result = _validator.Validate(row);

        var error = Assert.Single(result.Errors);
        Assert.Equal(RowErrorCodes.COLUMN_COUNT_MISMATCH, error.Code);
        Assert.False(result.IsValid);
    }

    [Fact]
    public void Uppercase_I_email_is_lowercased_invariantly_under_tr_culture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("tr-TR");
            var row = ValidationTestSupport.ValidRow() with { Email = "INFO@SITE.COM" };

            var result = _validator.Validate(row);

            Assert.Equal("info@site.com", result.Customer!.Email);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Created_date_before_birth_date_is_rejected()
    {
        var row = ValidationTestSupport.ValidRow() with { BirthDate = "2000-01-01", CreatedDate = "1999-12-31" };

        var result = _validator.Validate(row);

        var error = Assert.Single(result.Errors);
        Assert.Equal(RowErrorCodes.CREATED_DATE_INVALID, error.Code);
        Assert.Equal("Created Date", error.Field);
    }

    [Fact]
    public void Birth_date_in_future_is_rejected()
    {
        var row = ValidationTestSupport.ValidRow() with { BirthDate = "2027-01-01" };

        var result = _validator.Validate(row);

        var error = Assert.Single(result.Errors);
        Assert.Equal(RowErrorCodes.BIRTH_DATE_INVALID, error.Code);
    }

    [Theory]
    [InlineData("C 1")]
    [InlineData("C-ğ")]
    [InlineData("0123456789012345678901234567890123456789012345678901")] // 51 characters
    public void Invalid_customer_id_is_rejected(string customerId)
    {
        var row = ValidationTestSupport.ValidRow() with { CustomerId = customerId };

        var result = _validator.Validate(row);

        var error = Assert.Single(result.Errors);
        Assert.Equal(RowErrorCodes.CUSTOMER_ID_INVALID, error.Code);
    }

    [Theory]
    [InlineData("Jean-Luc")]
    [InlineData("O'Brien")]
    [InlineData("Ömer Çağrı")]
    [InlineData("İsmail")]
    public void Names_with_letters_spaces_and_punctuation_are_accepted(string name)
    {
        var row = ValidationTestSupport.ValidRow() with { FirstName = name, LastName = name };

        Assert.True(_validator.Validate(row).IsValid);
    }

    [Theory]
    [InlineData("R2D2")]
    [InlineData("Ali@")]
    public void Names_with_digits_or_symbols_are_rejected_per_column(string name)
    {
        var row = ValidationTestSupport.ValidRow() with { LastName = name };

        var result = _validator.Validate(row);

        var error = Assert.Single(result.Errors);
        Assert.Equal(RowErrorCodes.NAME_INVALID, error.Code);
        Assert.Equal("Last Name", error.Field);
    }

    [Fact]
    public void Error_messages_are_turkish_and_name_the_field()
    {
        var row = ValidationTestSupport.ValidRow() with { NationalId = "10000000147", Email = "" };

        var result = _validator.Validate(row);

        Assert.Contains(result.Errors, e => e.Message == "National ID geçerli bir T.C. kimlik numarası değil.");
        Assert.Contains(result.Errors, e => e.Message == "Email zorunludur.");
    }
}
