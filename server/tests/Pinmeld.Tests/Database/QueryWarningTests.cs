using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Pinmeld.Api.Hosting.Performance;
using Pinmeld.Infrastructure;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Tests.Database;

/// <summary>What happens to risky and slow queries: refused where it's noticed, logged where people would be let down.</summary>
public sealed class QueryWarningTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("pinmeld-queries").FullName;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Risky_queries_fail_in_tests_and_still_answer_in_production(bool refuse)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["ConnectionStrings:Database"] = "Data Source=risky.db;Pooling=False" }).Build();
        await using var services = new ServiceCollection().AddLogging().AddPinmeldInfrastructure(configuration, _directory, refuse).BuildServiceProvider();
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<PinmeldDbContext>();
        await db.Database.EnsureCreatedAsync();

        Func<Task>[] risky =
        [
            () => db.Users.FirstOrDefaultAsync(),
            () => db.KanbanTasks.Include(t => t.Assignees).Include(t => t.Tags).ToListAsync(),
        ];
        foreach (var query in risky)
        {
            var refused = await Record.ExceptionAsync(query);
            Assert.Equal(refuse, refused is InvalidOperationException);
            Assert.True(refuse || refused is null, refused?.ToString());
        }
    }

    [Fact]
    public async Task Slow_queries_are_logged_once_without_their_values()
    {
        var log = new Lines();
        await using var db = Connect(log, slowMs: 20);

        // SQLite gives the first row at once, and takes its time over the rest: only counting the first would miss it.
        for (var i = 0; i < 2; i++)
        {
            await CountToAsync(db, 200_000, "a secret");
        }

        var line = Assert.Single(log.Written);
        Assert.Contains("about 20000", line, StringComparison.Ordinal);
        Assert.Contains("WITH RECURSIVE", line, StringComparison.Ordinal);
        Assert.DoesNotContain("a secret", line, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(60_000, 1000)] // quick enough
    [InlineData(0, 200_000)] // turned off
    public async Task Other_queries_are_not(int slowMs, int rows)
    {
        var log = new Lines();
        await using var db = Connect(log, slowMs);
        await CountToAsync(db, rows, "");
        Assert.Empty(log.Written);
    }

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private static Task<List<long>> CountToAsync(PinmeldDbContext db, int rows, string value) => db.Database.SqlQuery<long>(
        $"WITH RECURSIVE n(x) AS (SELECT 1 UNION ALL SELECT x + 1 FROM n WHERE x < {rows}) SELECT x AS Value FROM n WHERE {value} IS NOT NULL").ToListAsync();

    private static PinmeldDbContext Connect(Lines log, int slowMs)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Pinmeld:Logging:SlowQueryMs"] = $"{slowMs}" }).Build();
        return new PinmeldDbContext(new DbContextOptionsBuilder<PinmeldDbContext>().UseSqlite("Data Source=:memory:").UseOpenIddict()
            .AddInterceptors(new SlowQueryLog(configuration, TimeProvider.System, log)).Options);
    }

    private sealed class Lines : ILogger<SlowQueryLog>
    {
        public List<string> Written { get; } = [];

        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Written.Add(formatter(state, exception));
    }
}
