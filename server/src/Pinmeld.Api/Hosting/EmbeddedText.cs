using System.Text.RegularExpressions;

namespace Pinmeld.Api.Hosting;

/// <summary>Text kept in files of its own (docs, prompts, instructions) and built into the server: see the csproj for the names.</summary>
internal static partial class EmbeddedText
{
    /// <summary>The file's text, with \n line endings and without the line break that ends the file.</summary>
    public static string Read(string name)
    {
        using var stream = typeof(EmbeddedText).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} isn't embedded: is its file in Pinmeld.Api.csproj?");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().ReplaceLineEndings("\n").TrimEnd('\n');
    }

    /// <summary>
    /// <see cref="Read"/>, with each <c>${name}</c> replaced by its value. The file and the values have to match, so a
    /// mistyped name fails (the tests build every one) rather than being shown to people.
    /// </summary>
    public static string Read(string name, params (string Name, string Value)[] values) => Fill(Read(name), values);

    internal static string Fill(string text, params (string Name, string Value)[] values)
    {
        var unused = values.Select(v => v.Name).ToHashSet(StringComparer.Ordinal);
        var filled = Placeholder().Replace(text, m =>
        {
            var name = m.Groups["name"].Value;
            unused.Remove(name);
            return values.FirstOrDefault(v => v.Name == name).Value ?? throw new InvalidOperationException($"The text has {m.Value}, but there's no value for it.");
        });
        return unused.Count == 0 ? filled : throw new InvalidOperationException($"The text doesn't have ${{{string.Join("}, ${", unused)}}}.");
    }

    [GeneratedRegex(@"\$\{(?<name>\w+)\}")]
    private static partial Regex Placeholder();
}
