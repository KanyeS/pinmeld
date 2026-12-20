using Pinmeld.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Pinmeld.Infrastructure;

public static class DependencyInjection
{
    public const string DatabaseConnectionName = "Database";

    /// <param name="contentRootPath">A relative SQLite <c>Data Source</c> is resolved against this path, not the process working directory.</param>
    /// <param name="refuseRiskyQueries">
    /// Throw on queries EF Core warns about, so tests and development notice. Off in production, where they're only logged:
    /// a slow answer is better than none.
    /// </param>
    public static IServiceCollection AddPinmeldInfrastructure(
        this IServiceCollection services, IConfiguration configuration, string contentRootPath, bool refuseRiskyQueries)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var connectionString = configuration.GetConnectionString(DatabaseConnectionName);
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                $"Connection string 'ConnectionStrings:{DatabaseConnectionName}' is not configured (e.g. 'Data Source=/data/pinmeld.db').");
        }

        connectionString = ResolveDatabasePath(connectionString, contentRootPath, out var databaseDirectory);

        var dataRoot = configuration["Pinmeld:DataDirectory"] is { Length: > 0 } configuredRoot
            ? Path.GetFullPath(configuredRoot, contentRootPath)
            : databaseDirectory ?? Path.Combine(contentRootPath, ".data");
        var paths = new DataPaths(dataRoot);
        Directory.CreateDirectory(paths.Keys);
        services.AddSingleton(paths);

        services.AddSingleton<ChangeClock>();
        services.AddSingleton<ChangeClockInterceptor>();
        services.AddDbContextPool<PinmeldDbContext>((sp, options) => options
            .UseSqlite(connectionString)
            .ConfigureWarnings(w =>
            {
                if (refuseRiskyQueries)
                {
                    w.Throw(
                        RelationalEventId.MultipleCollectionIncludeWarning, // two lists in one join: every row of one for every row of the other
                        CoreEventId.FirstWithoutOrderByAndFilterWarning); // First() of anything: which one it gets is down to chance
                }
            })
            .AddInterceptors(SqlitePragmaInterceptor.Instance, sp.GetRequiredService<ChangeClockInterceptor>())
            // Interceptors the API adds (the demo's rules), registered as IInterceptor.
            .AddInterceptors(sp.GetServices<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor>())
            .UseOpenIddict());

        services.AddOptions<DatabaseOptions>().Bind(configuration.GetSection(DatabaseOptions.SectionName));
        services.AddHostedService<MigrationHostedService>();

        return services;
    }

    private static string ResolveDatabasePath(string connectionString, string contentRootPath, out string? databaseDirectory)
    {
        databaseDirectory = null;
        var builder = new SqliteConnectionStringBuilder(connectionString);
        if (string.IsNullOrEmpty(builder.DataSource) || builder.DataSource == ":memory:" || builder.Mode == SqliteOpenMode.Memory)
        {
            return connectionString;
        }

        builder.DataSource = Path.GetFullPath(builder.DataSource, contentRootPath);
        databaseDirectory = Path.GetDirectoryName(builder.DataSource)!;
        Directory.CreateDirectory(databaseDirectory);
        return builder.ToString();
    }
}
