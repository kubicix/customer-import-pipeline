using CustomerImport.Web.Services;

namespace CustomerImport.UnitTests.Web;

public sealed class ErrorReportTests
{
    [Fact]
    public void File_name_is_chosen_browser_side_from_the_job_number()
    {
        Assert.Equal("hatalar-IMP-20261201-000007.csv", ErrorReport.FileName("IMP-20261201-000007"));
    }

    [Theory]
    [InlineData("IMP/../x", "hatalar-IMP_.._x.csv")]
    [InlineData("a b\"c", "hatalar-a_b_c.csv")]
    [InlineData("", "hatalar-rapor.csv")]
    public void File_name_never_carries_path_or_quote_characters(string jobNumber, string expected)
    {
        Assert.Equal(expected, ErrorReport.FileName(jobNumber));
    }

    [Fact]
    public void Semicolon_is_the_default_because_turkish_excel_splits_on_it()
    {
        Assert.Equal("semicolon", ErrorReport.DefaultDelimiter);
        Assert.Equal(["semicolon", "comma"], ErrorReport.Delimiters.Select(d => d.Value));
        Assert.All(ErrorReport.Delimiters, d => Assert.False(string.IsNullOrWhiteSpace(d.Label)));
    }

    [Fact]
    public void Failed_job_without_error_rows_does_not_read_like_a_clean_result()
    {
        var failed = ErrorReport.NoErrors("Failed");

        Assert.Equal("Dosya işlenemediği için satır hatası kaydedilmedi.", failed.Text);
        Assert.DoesNotContain("yok", failed.Title, StringComparison.Ordinal);
        Assert.DoesNotContain("bulunmuyor", failed.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("olmadığı için", failed.ReportHint, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Completed")]
    [InlineData("PartiallyCompleted")]
    public void Finished_job_without_error_rows_says_so_plainly(string status)
    {
        var none = ErrorReport.NoErrors(status);

        Assert.Equal("Hatalı satır yok", none.Title);
        Assert.Contains("bulunmuyor", none.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Expired_token_ends_the_session()
    {
        var failure = ErrorReport.FailureFor(401);

        Assert.True(failure.SessionExpired);
        Assert.Equal(ApiErrorMessages.SessionExpired, failure.Message);
    }

    [Theory]
    [InlineData(0, "Sunucuya ulaşılamadı. Bağlantınızı kontrol edip tekrar deneyin.")]
    [InlineData(404, "İş bulunamadı.")]
    [InlineData(429, "Çok fazla istek gönderildi. Lütfen bir dakika sonra tekrar deneyin.")]
    [InlineData(500, "Sunucuda beklenmeyen bir hata oluştu. Lütfen tekrar deneyin.")]
    [InlineData(400, "İşlem tamamlanamadı. Lütfen tekrar deneyin.")]
    public void Other_failures_get_a_turkish_text_by_status(int status, string expected)
    {
        var failure = ErrorReport.FailureFor(status);

        Assert.False(failure.SessionExpired);
        Assert.Equal(expected, failure.Message);
    }
}
