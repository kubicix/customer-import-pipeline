using CustomerImport.Domain.Users;
using CustomerImport.Infrastructure;
using CustomerImport.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

// Applies the EF migrations, seeds the two demo users, then exits (0 = success, 1 = failure).
// Settings come from environment variables: ConnectionStrings__Postgres, Seed__AdminPassword, Seed__OperatorPassword.
var builder = Host.CreateApplicationBuilder(args);
try
{
    builder.Services.AddInfrastructure(builder.Configuration);
}
catch (InvalidOperationException exception)
{
    // Missing configuration (e.g. no connection string). There is no host and no logger yet, so stderr it is.
    await Console.Error.WriteLineAsync(exception.Message);
    return 1;
}

using var host = builder.Build();

var logger = host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("CustomerImport.Migrator");

try
{
    await using var scope = host.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

    await db.Database.MigrateAsync();
    logger.MigrationsApplied();

    await SeedUserAsync(db, builder.Configuration, logger, "admin", Roles.Admin, "Seed:AdminPassword");
    await SeedUserAsync(db, builder.Configuration, logger, "operator", Roles.Operator, "Seed:OperatorPassword");
    return 0;
}
catch (Exception exception)
{
    logger.MigrationFailed(exception);
    return 1;
}

static async Task SeedUserAsync(
    AppDbContext db, IConfiguration configuration, ILogger logger, string userName, string role, string passwordKey)
{
    if (await db.Users.AnyAsync(u => u.UserName == userName))
    {
        logger.UserAlreadyExists(userName);
        return;
    }

    var password = configuration[passwordKey];
    if (string.IsNullOrWhiteSpace(password))
    {
        logger.SeedPasswordMissing(passwordKey, userName);
        return;
    }

    // PasswordHasher needs a User instance, so a draft without a hash is created first.
    var now = TimeProvider.System.GetUtcNow();
    var draft = User.Create(Guid.CreateVersion7(), userName, string.Empty, role, now);
    var passwordHash = new PasswordHasher<User>().HashPassword(draft, password);

    db.Users.Add(User.Create(draft.Id, userName, passwordHash, role, now));
    await db.SaveChangesAsync();
    logger.UserCreated(userName, role);
}

// LoggerMessage source generator: the message template is parsed once at compile time. Passwords are never logged.
internal static partial class MigratorLog
{
    [LoggerMessage(Level = LogLevel.Information, Message = "Database migrations applied.")]
    public static partial void MigrationsApplied(this ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Migration failed.")]
    public static partial void MigrationFailed(this ILogger logger, Exception exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserName} already exists; seed skipped.")]
    public static partial void UserAlreadyExists(this ILogger logger, string userName);

    [LoggerMessage(Level = LogLevel.Warning, Message = "{PasswordKey} is not set; user {UserName} was not created.")]
    public static partial void SeedPasswordMissing(this ILogger logger, string passwordKey, string userName);

    [LoggerMessage(Level = LogLevel.Information, Message = "User {UserName} created with role {Role}.")]
    public static partial void UserCreated(this ILogger logger, string userName, string role);
}
