using CustomerImport.Web.Contracts;
using CustomerImport.Web.Services;

namespace CustomerImport.UnitTests.Web;

public sealed class ErrorListingTests
{
    [Fact]
    public void A_new_listing_asks_for_the_first_page_of_every_type()
    {
        var listing = new ErrorListing();

        Assert.Null(listing.Type);
        Assert.Null(listing.NextCursor);
        Assert.Empty(listing.Rows);
        Assert.False(listing.HasMore);
        Assert.False(listing.IsLoaded);
    }

    [Fact]
    public void Pages_are_appended_in_order_and_the_cursor_moves_on()
    {
        var listing = new ErrorListing();

        Assert.True(listing.TryAppend(listing.Version, Page(nextCursor: 3, 2, 3)));
        Assert.True(listing.TryAppend(listing.Version, Page(nextCursor: null, 7)));

        Assert.Equal([2, 3, 7], listing.Rows.Select(r => r.RowNumber));
        Assert.Null(listing.NextCursor);
        Assert.False(listing.HasMore);
        Assert.True(listing.IsLoaded);
    }

    [Fact]
    public void A_page_with_a_cursor_means_more_rows_wait()
    {
        var listing = new ErrorListing();

        listing.TryAppend(listing.Version, Page(nextCursor: 50, 1));

        Assert.True(listing.HasMore);
        Assert.Equal(50, listing.NextCursor);
    }

    [Fact]
    public void Changing_the_filter_clears_rows_and_cursor()
    {
        var listing = new ErrorListing();
        listing.TryAppend(listing.Version, Page(nextCursor: 50, 1, 2));

        listing.Reset("Duplicate");

        Assert.Equal("Duplicate", listing.Type);
        Assert.Empty(listing.Rows);
        Assert.Null(listing.NextCursor);
        Assert.False(listing.IsLoaded);
    }

    [Fact]
    public void An_answer_that_was_asked_before_the_filter_changed_is_dropped()
    {
        var listing = new ErrorListing();
        var staleVersion = listing.Version;
        listing.Reset("Validation");

        var accepted = listing.TryAppend(staleVersion, Page(nextCursor: 9, 1, 2));

        Assert.False(accepted);
        Assert.Empty(listing.Rows);
        Assert.Null(listing.NextCursor);
    }

    [Fact]
    public void The_page_size_never_exceeds_what_the_browser_may_receive_at_once()
    {
        Assert.Equal(50, ErrorListing.PageSize);
    }

    private static ErrorPage Page(int? nextCursor, params int[] rowNumbers) =>
        new([.. rowNumbers.Select(n => new ImportRowErrorDto(n, "Validation", ["EMAIL_INVALID"], "x", "raw"))], nextCursor);
}
