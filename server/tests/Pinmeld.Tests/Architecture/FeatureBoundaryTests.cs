using System.Runtime.CompilerServices;
using ArchUnitNET.Domain;
using ArchUnitNET.Domain.Dependencies;
using ArchUnitNET.Loader;
using Pinmeld.Infrastructure.Persistence;

namespace Pinmeld.Tests.Architecture;

/// <summary>
/// Keeps the server's features apart, so one can be changed without the others. Read from the compiled code, so it sees a
/// reference however it's written (a <c>nameof</c> or a constant leaves no trace there, and isn't seen). What broke these
/// rules already is in <see cref="KnownViolations"/>, so only new code fails.
/// </summary>
public sealed class FeatureBoundaryTests
{
    private const string Root = "Pinmeld.Api.";

    /// <summary>One class using another, by the names of the outermost classes, and the methods it calls there.</summary>
    private sealed record Use(string FromArea, string From, string ToArea, string To, string? Method);

    private static readonly Lazy<List<Use>> Uses = new(() =>
    [
        .. new ArchLoader().LoadAssemblies(typeof(Program).Assembly).Build().Types
            .Where(type => type.FullName.StartsWith(Root, StringComparison.Ordinal))
            .SelectMany(type => type.Dependencies, (type, dependency) => new Use(
                Area(type), Outermost(type), Area(dependency.Target), Outermost(dependency.Target),
                dependency is MethodCallDependency call ? call.TargetMember.Name : null))
            .Distinct(),
    ]);

    /// <summary>"Features.Docs" for anything in that feature, else the first folder ("Auth"); empty outside the API.</summary>
    private static string Area(IType type)
    {
        if (!type.FullName.StartsWith(Root, StringComparison.Ordinal))
        {
            return "";
        }

        var parts = type.Namespace.FullName[Root.Length..].Split('.');
        return parts[0] == "Features" ? $"Features.{parts[1]}" : parts[0];
    }

    private static string Outermost(IType type) => type.FullName.Split('+', '/')[0].Split('.')[^1];

    private static bool IsEndpoints(string type) => type.EndsWith("Endpoints", StringComparison.Ordinal);

    private static HashSet<string> FeatureDependencies() =>
    [
        .. Uses.Value.Where(u => u.FromArea != u.ToArea && u.FromArea.StartsWith("Features.", StringComparison.Ordinal) && u.ToArea.StartsWith("Features.", StringComparison.Ordinal))
            .Select(u => $"{u.FromArea["Features.".Length..]} -> {u.ToArea["Features.".Length..]}"),
    ];

    [Fact]
    public void Features_have_no_cycles()
    {
        var dependencies = FeatureDependencies();
        Assert.True(dependencies.Count > 50, $"Only {dependencies.Count} dependencies found: is this still looking in the right place?");

        // One new dependency can close many: the shortest say it best.
        var cycles = Layers.Cycles([.. dependencies.Except(KnownViolations.WrongWay)]).OrderBy(cycle => cycle.Split(" -> ").Length).Take(3).Select(cycle =>
        {
            var parts = cycle.Split(" -> ");
            return cycle + string.Concat(parts.Zip(parts.Skip(1), (from, to) => $"\n  {from} -> {to}: " + string.Join("; ", Uses.Value
                .Where(u => u.FromArea == $"Features.{from}" && u.ToArea == $"Features.{to}").Select(u => $"{u.From} uses {u.To}").Distinct().Take(3))));
        }).ToList();
        Assert.True(cycles.Count == 0,
            "These features need each other, so neither can change alone. Move what both need out of them, or have one tell the other through an interface:\n" + string.Join('\n', cycles));

        OnlyKnown(nameof(KnownViolations.WrongWay), Layers.NoLongerNeeded(dependencies, KnownViolations.WrongWay));
    }

    /// <summary>Calling another's Map… method, to put its routes inside one's own, is what they're for.</summary>
    [Fact]
    public void Endpoints_are_not_used_as_services()
    {
        var found = Uses.Value
            .Where(u => IsEndpoints(u.To) && u.FromArea != u.ToArea && u.Method?.StartsWith("Map", StringComparison.Ordinal) != true)
            .Select(u => $"{u.From} -> {u.To}").ToHashSet();
        Check(found, KnownViolations.EndpointsUsedElsewhere, nameof(KnownViolations.EndpointsUsedElsewhere),
            "Endpoints classes are for HTTP. Move what both need to a service in that feature, and call it from both");
    }

    [Fact]
    public void New_endpoints_leave_the_database_to_services()
    {
        var found = Uses.Value.Where(u => IsEndpoints(u.From) && u.To == nameof(PinmeldDbContext)).Select(u => u.From).ToHashSet();
        Check(found, KnownViolations.EndpointsUsingTheDatabase, nameof(KnownViolations.EndpointsUsingTheDatabase),
            "Have the endpoints call a service that uses PinmeldDbContext, so that other features and the AI tools can call it too");
    }

    /// <summary>Not proof that something is wrong: a prompt to ask whether the file still does one job.</summary>
    [Fact]
    public void Files_past_600_lines_are_worth_a_look()
    {
        const int worthALook = 600;
        const int step = 50; // room for small changes to a file that's already long
        var source = Path.GetFullPath(Path.Combine(ThisFolder(), "..", "..", "..", "src"));
        var lines = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Select(file => (Path: Path.GetRelativePath(source, file).Replace('\\', '/'), Full: file))
            .Where(f => !f.Path.Split('/').Any(part => part is "bin" or "obj" or "Migrations"))
            .ToDictionary(f => f.Path, f => File.ReadLines(f.Full).Count());
        Assert.True(lines.Count > 200, $"Only {lines.Count} files found in {source}: is this still looking in the right place?");

        var problems = new List<string>();
        foreach (var (file, count) in lines)
        {
            var known = KnownViolations.LongFiles.TryGetValue(file, out var limit);
            var lower = (count + step - 1) / step * step;
            if (count > (known ? limit : worthALook))
            {
                problems.Add($"{file}: {count} lines. Does it do more than one job? Split it");
            }
            else if (known && count <= worthALook)
            {
                problems.Add($"{file}: {count} lines now. Take it off {nameof(KnownViolations.LongFiles)}");
            }
            else if (known && limit - lower > step)
            {
                problems.Add($"{file}: {count} lines now. Lower it to {lower} in {nameof(KnownViolations.LongFiles)}");
            }
        }

        problems.AddRange(KnownViolations.LongFiles.Keys.Where(file => !lines.ContainsKey(file)).Select(file => $"{file}: gone. Take it off {nameof(KnownViolations.LongFiles)}"));
        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public void A_cycle_is_found_and_a_fixed_one_comes_off_the_list()
    {
        Assert.Empty(Layers.Cycles(["a -> b", "b -> c"]));
        Assert.Equal(["a -> b -> c -> a"], Layers.Cycles(["a -> b", "b -> c", "c -> a", "d -> a"]));

        Assert.Empty(Layers.NoLongerNeeded(["a -> b", "b -> a"], ["b -> a"]));
        Assert.Equal(["b -> a"], Layers.NoLongerNeeded(["a -> b"], ["b -> a"]));
        Assert.Equal(["b -> a"], Layers.NoLongerNeeded(["b -> a"], ["b -> a"]));
        // Either one can go, but not both.
        Assert.Equal(["a -> b"], Layers.NoLongerNeeded(["a -> b", "b -> a"], ["a -> b", "b -> a"]));
    }

    private static void Check(HashSet<string> found, string[] known, string list, string advice)
    {
        Assert.True(found.Count > 0, "Nothing found: is this still looking in the right place?");
        var added = found.Except(known).Order(StringComparer.Ordinal).ToList();
        Assert.True(added.Count == 0, $"{advice}:\n{string.Join('\n', added)}");
        OnlyKnown(list, [.. known.Except(found)]);
    }

    private static void OnlyKnown(string list, List<string> @fixed) =>
        Assert.True(@fixed.Count == 0, $"Fixed: take these off {nameof(KnownViolations)}.{list}:\n{string.Join('\n', @fixed)}");

    private static string ThisFolder([CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
