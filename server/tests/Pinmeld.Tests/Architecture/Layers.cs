namespace Pinmeld.Tests.Architecture;

/// <summary>Finds cycles among dependencies written "from -> to", and tells when a known one is gone.</summary>
internal static class Layers
{
    private static (string From, string To) Parse(string edge)
    {
        var parts = edge.Split(" -> ");
        return (parts[0], parts[1]);
    }

    /// <summary>The shortest way from one to the other, both ends included, or null.</summary>
    private static string[]? Path(IEnumerable<string> edges, string from, string to)
    {
        var next = edges.Select(Parse).ToLookup(e => e.From, e => e.To);
        var paths = new Queue<string[]>([[from]]);
        var seen = new HashSet<string> { from };
        while (paths.TryDequeue(out var path))
        {
            if (path[^1] == to)
            {
                return path;
            }

            foreach (var part in next[path[^1]].Where(seen.Add))
            {
                paths.Enqueue([.. path, part]);
            }
        }

        return null;
    }

    /// <summary>The shortest cycle through each dependency that's in one, each cycle once: "a -> b -> a".</summary>
    public static List<string> Cycles(IReadOnlyCollection<string> edges) =>
    [
        .. edges.Order(StringComparer.Ordinal).Select(Parse)
            .Select(e => (e.From, Back: Path(edges, e.To, e.From)))
            .Where(x => x.Back is not null)
            .DistinctBy(x => string.Join(',', x.Back!.Order(StringComparer.Ordinal)))
            .Select(x => string.Join(" -> ", x.Back!.Prepend(x.From))),
    ];

    /// <summary>The known wrong-way dependencies that are gone, or that no longer close a cycle.</summary>
    public static List<string> NoLongerNeeded(IReadOnlyCollection<string> edges, IReadOnlyCollection<string> known)
    {
        var kept = edges.Except(known).ToHashSet();
        var unneeded = new List<string>();
        foreach (var edge in known)
        {
            var (from, to) = Parse(edge);
            if (!edges.Contains(edge))
            {
                unneeded.Add(edge);
            }
            else if (Path(kept, to, from) is null)
            {
                unneeded.Add(edge);
                kept.Add(edge);
            }
        }

        return unneeded;
    }
}
