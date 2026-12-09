using CustomerImport.Application;
using CustomerImport.Application.Validation;
using CustomerImport.Domain.Imports;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace CustomerImport.UnitTests.Validation;

/// <summary>The validator exactly as the hosts get it from AddApplication.</summary>
public class AddApplicationTests
{
    [Fact]
    public void Registered_validator_runs_every_field_rule()
    {
        using var provider = BuildProvider();
        var validator = provider.GetRequiredService<CustomerRowValidator>();
        var blank = ValidationTestSupport.ValidRow() with
        {
            CustomerId = "",
            FirstName = "",
            LastName = "",
            NationalId = "",
            Email = "",
            Phone = "",
            BirthDate = "",
            CreatedDate = "",
        };

        var result = validator.Validate(blank);

        Assert.True(validator.Validate(ValidationTestSupport.ValidRow()).IsValid);
        Assert.Equal(
            ["Customer ID", "First Name", "Last Name", "National ID", "Email", "Phone", "Birth Date", "Created Date"],
            result.Errors.Select(e => e.Field));
    }

    [Fact]
    public void Registered_validator_checks_birth_date_before_created_date()
    {
        // Only passes when BirthDateRule runs first: CreatedDateRule skips the check while no birth date is parsed.
        var row = ValidationTestSupport.ValidRow() with { BirthDate = "1990-04-15", CreatedDate = "1989-01-01" };

        using var provider = BuildProvider();
        var result = provider.GetRequiredService<CustomerRowValidator>().Validate(row);

        Assert.Equal(RowErrorCodes.CREATED_DATE_INVALID, Assert.Single(result.Errors).Code);
    }

    private static ServiceProvider BuildProvider()
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider(ValidationTestSupport.Now));
        services.AddApplication();
        return services.BuildServiceProvider();
    }
}
