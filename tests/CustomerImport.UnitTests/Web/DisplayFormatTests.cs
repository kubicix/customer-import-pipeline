using System.Globalization;
using CustomerImport.Web.Services;

namespace CustomerImport.UnitTests.Web;

public sealed class DisplayFormatTests
{
    [Theory]
    [InlineData(0, "0")]
    [InlineData(950, "950")]
    [InlineData(10_000, "10.000")]
    [InlineData(1_000_000, "1.000.000")]
    public void Counts_use_turkish_thousands_separators(long value, string expected)
    {
        Assert.Equal(expected, DisplayFormat.Count(value));
    }

    [Fact]
    public void Missing_count_is_a_dash()
    {
        Assert.Equal("—", DisplayFormat.Count((long?)null));
    }

    [Theory]
    [InlineData(0, "%0")]
    [InlineData(45.3, "%45,3")]
    [InlineData(100, "%100")]
    public void Percentages_put_the_sign_first_and_use_a_decimal_comma(double value, string expected)
    {
        Assert.Equal(expected, DisplayFormat.Percent((decimal)value));
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1023, "1.023 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(1_021_361, "997,4 KB")]
    [InlineData(524_288_000, "500 MB")]
    [InlineData(5_368_709_120, "5 GB")]
    public void File_sizes_use_binary_units(long bytes, string expected)
    {
        Assert.Equal(expected, DisplayFormat.FileSize(bytes));
    }

    [Theory]
    [InlineData(0.0, "0 sn")]
    [InlineData(0.412382, "0,41 sn")]
    [InlineData(12.34, "12,3 sn")]
    [InlineData(59.96, "1 dk 0 sn")]
    [InlineData(125.0, "2 dk 5 sn")]
    [InlineData(3725.0, "1 sa 2 dk")]
    public void Durations_read_in_the_largest_fitting_unit(double seconds, string expected)
    {
        Assert.Equal(expected, DisplayFormat.Duration(seconds));
    }

    [Fact]
    public void Missing_or_nonsense_duration_is_a_dash()
    {
        Assert.Equal("—", DisplayFormat.Duration(null));
        Assert.Equal("—", DisplayFormat.Duration(-1));
        Assert.Equal("—", DisplayFormat.Duration(double.NaN));
    }

    [Theory]
    [InlineData(24249.361029336877, "24.249 satır/sn")]
    [InlineData(0.4, "0 satır/sn")]
    public void Speed_is_whole_rows_per_second(double rate, string expected)
    {
        Assert.Equal(expected, DisplayFormat.Rate(rate));
    }

    [Fact]
    public void Missing_speed_is_a_dash()
    {
        Assert.Equal("—", DisplayFormat.Rate(null));
    }

    [Fact]
    public void Formatting_does_not_depend_on_the_thread_culture()
    {
        var original = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
            Assert.Equal("%45,3", DisplayFormat.Percent(45.3m));
            Assert.Equal("10.000", DisplayFormat.Count(10_000));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Fallback_time_names_its_zone()
    {
        var value = new DateTimeOffset(2026, 12, 1, 17, 32, 0, TimeSpan.FromHours(3));

        Assert.Equal("2026-12-01 14:32 UTC", BrowserTime.Utc(value));
    }
}
