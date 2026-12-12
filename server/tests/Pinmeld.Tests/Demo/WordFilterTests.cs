using Pinmeld.Api.Demo;

namespace Pinmeld.Tests.Demo;

public sealed class WordFilterTests
{
    private static readonly WordFilter Filter = new();

    [Theory]
    [InlineData("this is fucking broken")]
    [InlineData("What a CUNT")]
    [InlineData("sh1t button")]
    [InlineData("$hit")]
    [InlineData("fuuuuck")]
    [InlineData("f u c k this")]
    [InlineData("f.u.c.k")]
    [InlineData("bitches")]
    [InlineData("Fück")]
    public void Finds_blocked_words_however_they_are_written(string text) => Assert.NotNull(Filter.FirstMatch(text));

    [Theory]
    [InlineData("The checkout button doesn't work on Safari")]
    [InlineData("Scunthorpe United")]
    [InlineData("Add a class to the passage")]
    [InlineData("Assign this to the assistant")]
    [InlineData("A cocktail menu")]
    [InlineData("Café crème, naïve façade")]
    [InlineData("What the hell, damn it")] // mild: severity 1
    [InlineData("I'm enby")] // a word for who someone is, allowed by default
    [InlineData("Wow! Great work!!")]
    [InlineData("Version 1.2.3 is out, see https://example.com/a-b_c")]
    [InlineData("")]
    public void Lets_ordinary_text_through(string text) => Assert.Null(Filter.FirstMatch(text));

    [Fact]
    public void Counts_each_occurrence_so_edits_are_judged_by_what_they_add()
    {
        Assert.Equal(0, Filter.Count("hello"));
        Assert.Equal(2, Filter.Count("shit and more shit"));
    }

    [Fact]
    public void Extra_words_are_blocked_and_allowed_ones_let_through()
    {
        var filter = new WordFilter(allowed: ["fuck"], extra: ["nazi"]);
        Assert.Null(filter.FirstMatch("fuck"));
        Assert.NotNull(filter.FirstMatch("neonazis"));
    }

    [Fact]
    public void Severity_threshold_is_respected()
    {
        Assert.NotNull(new WordFilter(minSeverity: 1).FirstMatch("damn"));
        Assert.Null(new WordFilter(minSeverity: 4).FirstMatch("shit"));
    }

    [Fact]
    public void Long_text_is_checked_quickly_even_one_letter_over_and_over()
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var letter in "abcdefghijklmnopqrstuvwxyz")
        {
            Assert.NotEqual(WordFilter.Unchecked, Filter.FirstMatch(new string(letter, 20_000)));
        }

        Assert.Equal(2, Filter.Count(string.Concat(Enumerable.Repeat("a perfectly ordinary sentence about the checkout page. ", 2_000)) + " shit shit"));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5), $"Took {watch.Elapsed}");
    }
}
