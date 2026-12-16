using System.Diagnostics;
using Pinmeld.Api.Features.DataSources.Schema;

namespace Pinmeld.Tests.Features;

/// <summary>Boards of big schemas: laid out like the graph, in clusters, not as one column of hundreds of tables.</summary>
public sealed class SchemaBoardLayoutTests
{
    /// <summary>A big database: clusters of ten tables round a hub table, hubs tied in a chain, and some tables on their own.</summary>
    private static SchemaModel Big(int count)
    {
        static SchemaTable T(int i) => new("app", $"t{i}", "table", null, null,
            [.. Enumerable.Range(0, 1 + (i % 9)).Select(c => new SchemaColumn($"c{c}", "int", false, c == 0, null, null))], [], []);
        var tables = Enumerable.Range(0, count).Select(T).ToList();
        var relations = new List<SchemaRelation>();
        for (var i = 1; i < count; i++)
        {
            if (i % 50 == 49)
            {
                continue; // on its own
            }

            relations.Add(new("app", $"t{i}", ["c0"], "app", $"t{i - (i % 10)}", ["c0"], SchemaRelation.Declared));
            if (i % 10 == 0)
            {
                relations.Add(new("app", $"t{i}", ["c0"], "app", $"t{i - 10}", ["c0"], SchemaRelation.Declared));
            }
        }

        return new SchemaModel(tables, relations.Where(r => r.FromTable != r.ToTable).ToList());
    }

    private static List<(string Table, double X, double Y, double W, double H)> Boxes(SchemaModel model)
    {
        var (cards, _) = SchemaBoard.Build(model, model.Tables, Guid.NewGuid());
        return [.. cards.Select(c => (c.Fields!["table"], c.X, c.Y, c.W, c.H))];
    }

    [Fact]
    public void Hundreds_of_tables_spread_out_in_clusters_without_overlapping()
    {
        var boxes = Boxes(Big(500));
        for (var i = 0; i < boxes.Count; i++)
        {
            for (var j = i + 1; j < boxes.Count; j++)
            {
                var (a, b) = (boxes[i], boxes[j]);
                Assert.False(a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H, $"{a.Table} overlaps {b.Table}");
            }
        }

        var wide = boxes.Max(b => b.X + b.W) - boxes.Min(b => b.X);
        var tall = boxes.Max(b => b.Y + b.H) - boxes.Min(b => b.Y);
        Assert.InRange(wide / tall, 0.4, 2.5);
        Assert.Equal(40, boxes.Min(b => b.X));
        Assert.Equal(40, boxes.Min(b => b.Y));
    }

    [Fact]
    public void Related_tables_sit_nearer_each_other_than_others()
    {
        var model = Big(300);
        var at = Boxes(model).ToDictionary(b => b.Table, b => (X: b.X + (b.W / 2), Y: b.Y + (b.H / 2)));
        double Dist(string a, string b) => Math.Sqrt(Math.Pow(at[a].X - at[b].X, 2) + Math.Pow(at[a].Y - at[b].Y, 2));
        var tied = model.Relations.Average(r => Dist($"app.{r.FromTable}", $"app.{r.ToTable}"));
        var apart = Enumerable.Range(0, 300).Average(i => Dist($"app.t{i}", $"app.t{((i * 37) + 101) % 300}"));
        Assert.True(tied < apart * 0.5, $"tied {tied:0}, apart {apart:0}");
    }

    [Fact]
    public void A_thousand_tables_are_laid_out_quickly_and_the_same_way_every_time()
    {
        var model = Big(1000);
        var watch = Stopwatch.StartNew();
        var first = Boxes(model);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"took {watch.Elapsed}");
        Assert.Equal(first, Boxes(model));
    }
}
