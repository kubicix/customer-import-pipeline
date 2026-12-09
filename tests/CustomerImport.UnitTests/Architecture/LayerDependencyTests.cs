using System.Reflection;
using NetArchTest.Rules;

namespace CustomerImport.UnitTests.Architecture;

public class LayerDependencyTests
{

    [Fact]
    public void Domain_has_no_dependency_on_other_layers()
    {
        AssertNoDependencies(
            typeof(CustomerImport.Domain.AssemblyMarker).Assembly,
            "CustomerImport.Application",
            "CustomerImport.Infrastructure",
            "CustomerImport.Api",
            "CustomerImport.Worker",
            "Microsoft.EntityFrameworkCore",
            "Npgsql");
    }

    [Fact]
    public void Application_does_not_depend_on_Infrastructure_or_hosts()
    {
        AssertNoDependencies(
            typeof(CustomerImport.Application.AssemblyMarker).Assembly,
            "CustomerImport.Infrastructure",
            "CustomerImport.Api",
            "CustomerImport.Worker",
            "CustomerImport.Migrator",
            "Microsoft.EntityFrameworkCore",
            "Npgsql",
            "CsvHelper",
            "Microsoft.AspNetCore");
    }

    [Fact]
    public void Infrastructure_does_not_depend_on_hosts()
    {
        AssertNoDependencies(
            typeof(CustomerImport.Infrastructure.AssemblyMarker).Assembly,
            "CustomerImport.Api",
            "CustomerImport.Worker",
            "CustomerImport.Migrator");
    }

    [Fact]
    public void Web_talks_to_the_Api_over_http_only()
    {
        // The UI depends on the HTTP contract (its own DTO records), never on backend code.
        AssertNoDependencies(
            typeof(CustomerImport.Web.Services.ImportApiClient).Assembly,
            "CustomerImport.Domain",
            "CustomerImport.Application",
            "CustomerImport.Infrastructure",
            "CustomerImport.Api");
    }

    private static void AssertNoDependencies(Assembly assembly, params string[] forbidden)
    {
        var result = Types.InAssembly(assembly)
            .ShouldNot()
            .HaveDependencyOnAny(forbidden)
            .GetResult();

        Assert.True(
            result.IsSuccessful,
            $"Forbidden dependencies found in: {string.Join(", ", result.FailingTypeNames ?? [])}");
    }
}
