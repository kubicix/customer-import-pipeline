using CustomerImport.Web.Components;
using CustomerImport.Web.Services;

namespace CustomerImport.UnitTests.Web;

public sealed class ImportProgressTests
{
    [Fact]
    public void Pending_job_waits_in_the_queue()
    {
        var view = ImportProgress.Describe(ImportStatusTests.Job("Pending", totalRows: null));

        Assert.Equal(0, view.Width);
        Assert.False(view.Indeterminate);
        Assert.Equal("Sırada bekliyor", view.Text);
    }

    [Fact]
    public void Processing_job_whose_rows_are_not_counted_yet_has_no_percentage()
    {
        var view = ImportProgress.Describe(ImportStatusTests.Job("Processing", totalRows: null));

        Assert.True(view.Indeterminate);
        Assert.Equal("Satırlar sayılıyor", view.Text);
    }

    [Fact]
    public void Processing_job_shows_percentage_and_rows()
    {
        var view = ImportProgress.Describe(ImportStatusTests.Job("Processing", totalRows: 10_000, processedRows: 4_530, progress: 45.3m));

        Assert.Equal(45.3m, view.Width);
        Assert.Equal("%45,3", view.Text);
        Assert.Equal("4.530 / 10.000 satır", view.Detail);
    }

    [Theory]
    [InlineData("Completed")]
    [InlineData("PartiallyCompleted")]
    public void Finished_job_is_a_full_bar(string status)
    {
        var view = ImportProgress.Describe(ImportStatusTests.Job(status, totalRows: 10_000, processedRows: 10_000, progress: 100));

        Assert.Equal(100, view.Width);
        Assert.Equal("%100", view.Text);
    }

    [Fact]
    public void Failed_job_keeps_the_point_it_stopped_at()
    {
        var view = ImportProgress.Describe(ImportStatusTests.Job("Failed", totalRows: 10_000, processedRows: 2_000, progress: 20));

        Assert.Equal(20, view.Width);
        Assert.Equal("%20", view.Text);
    }

    [Fact]
    public void Failed_job_that_never_counted_rows_shows_a_dash()
    {
        var view = ImportProgress.Describe(ImportStatusTests.Job("Failed", totalRows: null));

        Assert.Equal(DisplayFormat.None, view.Text);
        Assert.False(view.Indeterminate);
    }

    [Fact]
    public void Out_of_range_percentage_is_clamped()
    {
        Assert.Equal(100, ImportProgress.Describe(ImportStatusTests.Job("Processing", progress: 140m)).Width);
        Assert.Equal(0, ImportProgress.Describe(ImportStatusTests.Job("Processing", progress: -3m)).Width);
    }
}
