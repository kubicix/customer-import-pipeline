using CustomerImport.Application.Auth;
using CustomerImport.Application.Imports;
using CustomerImport.Application.Validation;
using CustomerImport.Application.Validation.Rules;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace CustomerImport.Application;

public static class DependencyInjection
{
    public static IServiceCollection AddApplication(this IServiceCollection services)
    {
        // Tests register a FakeTimeProvider first; TryAdd keeps it.
        services.TryAddSingleton(TimeProvider.System);

        // The validator runs the rules in registration order, and the order matters:
        // CreatedDateRule reads the birth date that BirthDateRule parsed, so BirthDateRule must come first.
        services.AddSingleton<ICustomerFieldRule, CustomerNoRule>();
        services.AddSingleton<ICustomerFieldRule>(NameRule.ForFirstName());
        services.AddSingleton<ICustomerFieldRule>(NameRule.ForLastName());
        services.AddSingleton<ICustomerFieldRule, NationalIdRule>();
        services.AddSingleton<ICustomerFieldRule, EmailRule>();
        services.AddSingleton<ICustomerFieldRule, PhoneRule>();
        services.AddSingleton<ICustomerFieldRule, BirthDateRule>();
        services.AddSingleton<ICustomerFieldRule, CreatedDateRule>();
        services.AddSingleton<CustomerRowValidator>();

        services.AddScoped<ImportProcessor>();
        services.AddScoped<AuthService>();

        return services;
    }
}
