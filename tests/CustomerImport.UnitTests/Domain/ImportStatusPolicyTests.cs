using CustomerImport.Domain.Imports;

namespace CustomerImport.UnitTests.Domain;

public class ImportStatusPolicyTests
{
    [Theory]
    [InlineData(10, 0, 0, ImportStatus.Completed)]
    [InlineData(8, 2, 0, ImportStatus.PartiallyCompleted)]
    [InlineData(8, 0, 2, ImportStatus.PartiallyCompleted)]
    [InlineData(0, 5, 5, ImportStatus.PartiallyCompleted)]
    [InlineData(0, 0, 10, ImportStatus.PartiallyCompleted)] // same file uploaded a second time
    public void ResolveFinal_maps_counters_to_status(int success, int failed, int duplicate, ImportStatus expected)
    {
        Assert.Equal(expected, ImportStatusPolicy.ResolveFinal(success, failed, duplicate));
    }
}
