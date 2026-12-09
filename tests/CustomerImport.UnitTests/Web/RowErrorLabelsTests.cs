using CustomerImport.Web.Services;

namespace CustomerImport.UnitTests.Web;

public sealed class RowErrorLabelsTests
{
    // The codes of docs/api.md "Satır hata kodları"; a new backend code must be added to the UI mapping too.
    private static readonly string[] _catalogue =
    [
        "REQUIRED_FIELD_MISSING", "COLUMN_COUNT_MISMATCH", "CUSTOMER_ID_INVALID", "NAME_INVALID", "NATIONAL_ID_INVALID",
        "EMAIL_INVALID", "PHONE_INVALID", "BIRTH_DATE_INVALID", "CREATED_DATE_INVALID", "DUPLICATE_CUSTOMER_ID",
        "DUPLICATE_NATIONAL_ID",
    ];

    [Fact]
    public void Every_catalogue_code_has_a_turkish_label_and_description()
    {
        Assert.All(_catalogue, code =>
        {
            Assert.NotEqual(code, RowErrorLabels.Label(code));
            Assert.False(string.IsNullOrWhiteSpace(RowErrorLabels.Description(code)));
        });
    }

    [Fact]
    public void Labels_are_distinct_so_two_bars_never_read_the_same()
    {
        Assert.Equal(_catalogue.Length, _catalogue.Select(RowErrorLabels.Label).Distinct().Count());
    }

    [Fact]
    public void Unknown_code_shows_the_code_itself_without_a_description()
    {
        Assert.Equal("FUTURE_RULE", RowErrorLabels.Label("FUTURE_RULE"));
        Assert.Null(RowErrorLabels.Description("FUTURE_RULE"));
    }

    [Theory]
    [InlineData("Validation", "Doğrulama")]
    [InlineData("Duplicate", "Mükerrer")]
    [InlineData("Other", "Other")]
    public void Error_types_have_turkish_names(string type, string expected)
    {
        Assert.Equal(expected, RowErrorLabels.TypeLabel(type));
    }

    [Fact]
    public void Error_types_are_told_apart_by_icon_and_key()
    {
        Assert.NotEqual(RowErrorLabels.TypeIcon("Validation"), RowErrorLabels.TypeIcon("Duplicate"));
        Assert.Equal("validation", RowErrorLabels.TypeKey("Validation"));
        Assert.Equal("duplicate", RowErrorLabels.TypeKey("Duplicate"));
        Assert.Equal("unknown", RowErrorLabels.TypeKey("Other"));
    }
}
