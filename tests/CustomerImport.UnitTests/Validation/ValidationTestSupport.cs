using CustomerImport.Application.Imports;
using CustomerImport.Application.Validation;
using CustomerImport.Application.Validation.Rules;
using Microsoft.Extensions.Time.Testing;

namespace CustomerImport.UnitTests.Validation;

/// <summary>Builds the validator the way production registers it, and a row that passes every rule.</summary>
internal static class ValidationTestSupport
{
    public static readonly DateTimeOffset Now = new(2026, 12, 1, 0, 0, 0, TimeSpan.Zero);

    public static CustomerRowValidator CreateValidator()
    {
        var time = new FakeTimeProvider(Now);

        // BirthDateRule must come before CreatedDateRule: the latter reads the parsed birth date.
        return new CustomerRowValidator(
        [
            new CustomerNoRule(),
            NameRule.ForFirstName(),
            NameRule.ForLastName(),
            new NationalIdRule(),
            new EmailRule(),
            new PhoneRule(),
            new BirthDateRule(time),
            new CreatedDateRule(time),
        ]);
    }

    public static RawCustomerRow ValidRow() =>
        new(
            RowNumber: 2,
            CustomerId: "C-1001",
            FirstName: "Ayşe",
            LastName: "Yılmaz",
            NationalId: "10000000146",
            Email: "ayse@example.com",
            Phone: "05321234567",
            BirthDate: "1990-04-15",
            CreatedDate: "2024-01-05",
            RawLine: "raw");
}
