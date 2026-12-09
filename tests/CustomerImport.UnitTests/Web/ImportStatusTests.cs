using CustomerImport.Web.Contracts;
using CustomerImport.Web.Services;

namespace CustomerImport.UnitTests.Web;

public sealed class ImportStatusTests
{
    [Theory]
    [InlineData("Pending", "Bekliyor")]
    [InlineData("Processing", "İşleniyor")]
    [InlineData("Completed", "Tamamlandı")]
    [InlineData("PartiallyCompleted", "Kısmen tamamlandı")]
    [InlineData("Failed", "Başarısız")]
    public void Every_status_has_its_turkish_label(string status, string label)
    {
        Assert.Equal(label, ImportStatus.Label(status));
    }

    [Fact]
    public void Unknown_status_shows_as_sent_and_is_not_active()
    {
        Assert.Equal("Archived", ImportStatus.Label("Archived"));
        Assert.Equal("unknown", ImportStatus.Key("Archived"));
        Assert.False(ImportStatus.IsActive("Archived"));
    }

    [Fact]
    public void Statuses_are_told_apart_by_icon_and_key_not_only_by_colour()
    {
        Assert.Equal(ImportStatus.All.Count, ImportStatus.All.Select(ImportStatus.Icon).Distinct().Count());
        Assert.Equal(ImportStatus.All.Count, ImportStatus.All.Select(ImportStatus.Key).Distinct().Count());
        Assert.All(ImportStatus.All, status => Assert.False(string.IsNullOrWhiteSpace(ImportStatus.Icon(status))));
    }

    [Fact]
    public void Only_pending_and_processing_are_active()
    {
        var active = ImportStatus.All.Where(ImportStatus.IsActive).ToArray();
        Assert.Equal(["Pending", "Processing"], active);
    }

    [Fact]
    public void Status_match_is_ordinal()
    {
        Assert.False(ImportStatus.IsActive("pending"));
    }

    [Fact]
    public void Polling_is_fast_while_a_job_is_active_and_slow_otherwise()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), ImportPolling.IntervalFor([Job("Completed"), Job("Pending")]));
        Assert.Equal(TimeSpan.FromSeconds(2), ImportPolling.IntervalFor([Job("Processing")]));
        Assert.Equal(TimeSpan.FromSeconds(15), ImportPolling.IntervalFor([Job("Completed"), Job("Failed"), Job("PartiallyCompleted")]));
        Assert.Equal(TimeSpan.FromSeconds(15), ImportPolling.IntervalFor([]));
    }

    internal static ImportJobDto Job(string status, int? totalRows = 100, int processedRows = 0, decimal progress = 0) =>
        new(
            Guid.NewGuid(), "IMP-20261201-000001", "musteriler.csv", 1_021_361, status, totalRows, processedRows,
            0, 0, 0, progress, null, null, DateTimeOffset.UnixEpoch, null, null);
}
