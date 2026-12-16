using System.Text.Json;
using Pinmeld.Api.Features.DataSources;
using Pinmeld.Api.Features.DataSources.Adapters;

namespace Pinmeld.Tests.Features;

/// <summary>ChurnZero's REST API: OData requests, and rows counted or added up by Pinmeld.</summary>
public sealed class ChurnZeroTests
{
    private static readonly ChurnZeroAdapter Adapter = new();

    private static JsonElement Query(string json) => JsonDocument.Parse(json).RootElement;

    [Fact]
    public void Asks_for_an_entity_a_page_at_a_time_with_the_filter_escaped()
    {
        var context = new SourceContext(Guid.NewGuid(), new Dictionary<string, string> { ["url"] = "https://acme.us1app.churnzero.net" },
            new Dictionary<string, string>(), new HttpClient());
        var uri = ChurnZeroAdapter.Address(context, "Account", "IsActive eq true", 1000, 2000);

        Assert.Equal("https://acme.us1app.churnzero.net/public/v1/Account", uri.GetLeftPart(UriPartial.Path));
        Assert.Contains("$top=1000&$skip=2000", uri.Query, StringComparison.Ordinal);
        Assert.Contains("$filter=IsActive%20eq%20true", uri.Query, StringComparison.Ordinal);
    }

    [Fact]
    public void Reads_rows_from_an_odata_answer_or_a_plain_list()
    {
        Assert.Equal(2, ChurnZeroAdapter.Rows(Query("""{"@odata.context":"x","value":[{"Name":"A"},{"Name":"B"}]}""")).Count);
        Assert.Single(ChurnZeroAdapter.Rows(Query("""[{"Name":"A"}]""")));
        Assert.Empty(ChurnZeroAdapter.Rows(Query("""{"error":{"message":"no"}}""")));
    }

    [Fact]
    public void Checks_queries()
    {
        Assert.Null(Adapter.ValidateQuery(Query("""{"entity":"Account"}""")));
        Assert.Null(Adapter.ValidateQuery(Query("""{"entity":"Account","measure":"sum","field":"TotalContractAmount","groupBy":"Owner"}""")));
        Assert.NotNull(Adapter.ValidateQuery(Query("""{"entity":"Account/../x"}""")));
        Assert.NotNull(Adapter.ValidateQuery(Query("""{"entity":"Account","measure":"sum"}""")));
        Assert.NotNull(Adapter.ValidateQuery(Query("""{"entity":"Account","over":"time"}""")));
        Assert.NotNull(Adapter.ValidateQuery(Query("""{"entity":"Account","groupBy":"a b"}""")));
        Assert.Contains("https", Adapter.Validate(new Dictionary<string, string> { ["url"] = "http://x", ["username"] = "u" })["url"], StringComparison.Ordinal);
    }

    [Fact]
    public void Adds_up_rows_per_group_biggest_first()
    {
        List<(string?, long?, double?)> rows = [("Ann", null, 100), ("Bob", null, 50), ("Ann", null, 25), (null, null, 10)];
        var result = ChurnZeroAdapter.Shape(rows, "sum", "Amount", "Owner", overTime: false, limit: 10);

        Assert.Equal(["Owner", "sum of Amount"], result.Columns.Select(c => c.Name));
        Assert.Equal(["Ann", "Bob", "(not set)"], result.Rows.Select(r => (string?)r[0]));
        Assert.Equal(125d, result.Rows[0][1]);
    }

    [Fact]
    public void Counts_rows_over_time()
    {
        var day = new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero).ToUnixTimeMilliseconds();
        List<(string?, long?, double?)> rows = [(null, day, 1), (null, day, 1), (null, day + 86_400_000, 1), (null, null, 1)];
        var result = ChurnZeroAdapter.Shape(rows, "count", null, null, overTime: true, limit: 5);

        Assert.Equal(ColumnType.Time, result.Columns[0].Type);
        Assert.Equal([2d, 1d], result.Rows.Select(r => (double?)r[1]));
    }

    [Fact]
    public void Counts_nothing_as_zero()
    {
        var result = ChurnZeroAdapter.Shape([], "count", null, null, overTime: false, limit: 10);
        Assert.Equal(0d, Assert.Single(result.Rows)[0]);
    }
}
