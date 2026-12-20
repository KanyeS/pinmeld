using System.Net;
using Pinmeld.Tests.Infrastructure;

namespace Pinmeld.Tests.Database;

/// <summary>The query checks see what they should: if they stopped working, nothing else would fail.</summary>
[Collection(ApiTestGroup.Name)]
public sealed class QueryRecorderTests(PinmeldApiFactory factory)
{
    [Fact]
    public async Task A_query_that_reads_a_whole_table_is_noticed_with_the_method_that_ran_it()
    {
        using var admin = await factory.SignInAsAdminAsync();
        await admin.GetAsync(new Uri("/api/admin/users", UriKind.Relative)).ExpectAsync(HttpStatusCode.OK);
        Assert.Contains(QueryRecorder.Scans, s => s is { Table: "Users", Method: "AdminEndpoints.MapAdminEndpoints" });
    }

    [Theory]
    [InlineData("SCAN d", "Docs")]
    [InlineData("SCAN d USING COVERING INDEX IX_Docs_Title", "Docs")]
    [InlineData("SEARCH d USING AUTOMATIC COVERING INDEX (Title=?)", "Docs")]
    [InlineData("SEARCH d USING INDEX IX_Docs_Title (Title=?)", null)]
    [InlineData("SCAN p VIRTUAL TABLE INDEX 1:", null)]
    [InlineData("SCAN CONSTANT ROW", null)]
    [InlineData("SCAN d1", null)] // the subquery
    public void Only_reading_all_of_a_real_table_counts(string step, string? table)
    {
        const string sql = """SELECT 1 FROM (SELECT * FROM "Docs" AS "d") AS "d1" """;
        Assert.Equal(table is null ? [] : [table], QueryRecorder.ScannedTables(sql, [step]));
    }

    [Fact]
    public void A_list_with_nothing_in_it_reads_nothing() =>
        Assert.Empty(QueryRecorder.ScannedTables("""SELECT 1 FROM "Docs" AS "d" WHERE 0""", ["SCAN d"]));

    [Theory]
    [InlineData("Pinmeld.Api.Features.Docs.DocGraph+<GraphAsync>d__1", "MoveNext", "DocGraph.GraphAsync")]
    [InlineData("Pinmeld.Api.AdminEndpoints+<>c+<<MapAdminEndpoints>b__0_1>d", "MoveNext", "AdminEndpoints.MapAdminEndpoints")]
    [InlineData("Pinmeld.Api.Access.VaultReach+<DocsAsync>d__2`1[[System.Guid, System.Private.CoreLib]]", "MoveNext", "VaultReach.DocsAsync")]
    [InlineData("Pinmeld.Api.Access.VaultReach", "VaultsReachingAsync", "VaultReach.VaultsReachingAsync")]
    public void Methods_read_as_they_are_written(string type, string method, string expected) => Assert.Equal(expected, QueryRecorder.MethodName(type, method));
}
