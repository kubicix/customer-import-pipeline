using CustomerImport.Web.Components;

namespace CustomerImport.UnitTests.Web;

public sealed class SummaryCardsTests
{
    [Fact]
    public void Rate_is_a_number_with_a_unit()
    {
        var parts = SummaryCards.ValueParts("12.562 satır/sn");

        Assert.Equal([("12.562", false), ("satır/sn", true)], parts);
    }

    [Fact]
    public void Compound_duration_marks_every_unit()
    {
        var parts = SummaryCards.ValueParts("2 dk 5 sn");

        Assert.Equal([false, true, false, true], parts.Select(p => p.IsUnit));
    }

    [Fact]
    public void A_dash_is_not_a_unit()
    {
        Assert.Equal([("—", false)], SummaryCards.ValueParts("—"));
    }
}
