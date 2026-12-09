using CustomerImport.Web.Components.Pages;

namespace CustomerImport.UnitTests.Web;

public sealed class SafeReturnUrlTests
{
    public static TheoryData<string?> Rejected() => new()
    {
        null,
        "",
        "//evil.example",
        "/\\evil.example",
        "/\t/evil.example",
        Uri.UnescapeDataString("/%09/evil.example"),
        "/\n/evil.example",
        "/\r/evil.example",
        "/ /evil.example",
        "/imports\\..\\//evil.example",
        "https://evil.example",
        "javascript:alert(1)",
        "imports",
        // The login page itself would bounce a signed-in user back to login.
        "/login",
        "/login?returnUrl=%2Fimports",
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    public void Unsafe_or_missing_return_url_falls_back_to_home(string? returnUrl)
    {
        Assert.Equal("/", Login.SafeReturnUrl(returnUrl));
    }

    [Theory]
    [InlineData("/")]
    [InlineData("/imports")]
    [InlineData("/imports?id=1")]
    [InlineData("/imports/01a22df9-6b28-77a3-9301-146a07d57482")]
    public void Path_inside_the_app_is_kept(string returnUrl)
    {
        Assert.Equal(returnUrl, Login.SafeReturnUrl(returnUrl));
    }
}
