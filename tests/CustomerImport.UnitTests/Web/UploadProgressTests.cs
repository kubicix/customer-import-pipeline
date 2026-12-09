using CustomerImport.Web.Services;

namespace CustomerImport.UnitTests.Web;

public sealed class UploadProgressTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(42)]
    [InlineData(99)]
    public void Cancel_is_offered_while_bytes_are_still_being_sent(int percent)
    {
        Assert.True(UploadProgress.CanCancel(percent));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(101)]
    public void Cancel_is_not_offered_once_the_last_byte_is_sent(int percent)
    {
        Assert.False(UploadProgress.CanCancel(percent));
    }
}
