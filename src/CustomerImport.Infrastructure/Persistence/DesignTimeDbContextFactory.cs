using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace CustomerImport.Infrastructure.Persistence;

/// <summary>
/// Used only by the dotnet-ef tool (migrations add / script). Those commands build the model
/// and never open a connection, so no connection string is needed here.
/// </summary>
internal sealed class DesignTimeDbContextFactory : IDesignTimeDbContextFactory<AppDbContext>
{
    public AppDbContext CreateDbContext(string[] args)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql()
            .UseSnakeCaseNamingConvention()
            .Options;

        return new AppDbContext(options);
    }
}
