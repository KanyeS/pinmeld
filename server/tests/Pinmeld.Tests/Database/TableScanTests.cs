using Pinmeld.Tests.Infrastructure;
using Xunit.Abstractions;

[assembly: TestCollectionOrderer("Pinmeld.Tests.Database." + nameof(Pinmeld.Tests.Database.TableScansLast), "Pinmeld.Tests")]

namespace Pinmeld.Tests.Database;

/// <summary>
/// No query reads a whole table, but for <see cref="KnownScans"/>. It runs after every other test and looks at the queries
/// they ran, so it only tells you something when they run too: not on its own.
/// </summary>
[Collection(Group)]
public sealed class TableScanTests
{
    public const string Group = "table scans";

    [Fact]
    public void No_other_query_reads_a_whole_table()
    {
        var others = QueryRecorder.Scans.Where(s => !KnownScans.Has(s)).OrderBy(s => s.Method, StringComparer.Ordinal).ToList();
        Assert.True(others.Count == 0,
            "These queries read a whole table. Add an index for what they look for (HasIndex, then a migration), or look for something that "
            + "has one. If reading everything is the point, say so in KnownScans.OnPurpose.\n\n"
            + string.Join("\n\n", others.Select(s => $"{s.Table}: {s.Method}\n{s.Sql}")));
    }
}

/// <summary>Groups that don't run in parallel run after those that do.</summary>
[CollectionDefinition(TableScanTests.Group, DisableParallelization = true)]
public sealed class TableScanGroup;

/// <summary>Puts <see cref="TableScanTests"/> after the other groups that don't run in parallel.</summary>
public sealed class TableScansLast : ITestCollectionOrderer
{
    public IEnumerable<ITestCollection> OrderTestCollections(IEnumerable<ITestCollection> testCollections) =>
        testCollections.OrderBy(c => c.DisplayName == TableScanTests.Group);
}
