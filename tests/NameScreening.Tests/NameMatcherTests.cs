using NameScreening.Core;

namespace NameScreening.Tests;

public class NameMatcherTests
{
    private static readonly WatchlistEntry Kolesnov = new(
        "WL-1", "Viktor Andreevich Kolesnov", ["Victor Kolesnov"], "TEST", "RU", new DateOnly(1968, 3, 14));

    private static readonly WatchlistEntry Carranza = new(
        "WL-2", "José Luis Carranza Ortega", ["Pepe Carranza"], "TEST", "MX");

    private static readonly WatchlistEntry Rashidi = new(
        "WL-3", "Mohammed Al-Rashidi", ["Abu Faris"], "TEST", "AE");

    private static NameMatcher CreateMatcher(double threshold = 0.88) =>
        new(new WatchlistIndex([Kolesnov, Carranza, Rashidi]), new MatcherOptions { Threshold = threshold });

    [Theory]
    [InlineData("Viktor Kolesnov")]               // middle name dropped
    [InlineData("Kolesnov Viktor Andreevich")]    // reordered
    [InlineData("Viktor Andreevich Kolesnow")]    // typo
    [InlineData("VIKTOR A. KOLESNOV")]            // caps and initial
    [InlineData("Victor Kolesnov")]               // listed alias
    public void Finds_common_variants_of_a_listed_name(string input)
    {
        var result = CreateMatcher().Screen(new ScreeningRequest("r1", input));

        Assert.True(result.IsPotentialHit, $"Expected a hit for '{input}'.");
        Assert.Equal("WL-1", result.Matches[0].EntryId);
    }

    [Fact]
    public void Matches_names_with_accents_removed()
    {
        var result = CreateMatcher().Screen(new ScreeningRequest("r1", "Jose Luis Carranza Ortega"));

        Assert.Equal("WL-2", Assert.Single(result.Matches).EntryId);
    }

    [Fact]
    public void Matches_transliteration_variants()
    {
        var result = CreateMatcher().Screen(new ScreeningRequest("r1", "Muhammad Al Rashidi"));

        Assert.Equal("WL-3", Assert.Single(result.Matches).EntryId);
    }

    [Theory]
    [InlineData("Maria Fernanda Lopez")]
    [InlineData("Valentina Korolenko")]
    [InlineData("Carlos Ortega")]
    public void Does_not_flag_unrelated_names(string input)
    {
        var result = CreateMatcher().Screen(new ScreeningRequest("r1", input));

        Assert.False(result.IsPotentialHit, $"Did not expect a hit for '{input}'.");
    }

    [Fact]
    public void Different_birth_year_lowers_the_score()
    {
        var matcher = CreateMatcher(threshold: 0.5);

        var sameDob = matcher.Screen(new ScreeningRequest("r1", "Viktor Kolesnov", DateOfBirth: new DateOnly(1968, 3, 14)));
        var otherDob = matcher.Screen(new ScreeningRequest("r2", "Viktor Kolesnov", DateOfBirth: new DateOnly(1995, 1, 1)));

        Assert.True(sameDob.Matches[0].Score > otherDob.Matches[0].Score);
        Assert.Contains("date of birth matches", sameDob.Matches[0].Reasons);
        Assert.Contains("date of birth differs", otherDob.Matches[0].Reasons);
    }

    [Fact]
    public void Returns_one_match_per_entry_even_when_several_aliases_match()
    {
        var result = CreateMatcher().Screen(new ScreeningRequest("r1", "Victor Kolesnov"));

        Assert.Single(result.Matches, m => m.EntryId == "WL-1");
    }

    [Fact]
    public void Empty_name_returns_no_matches()
    {
        var result = CreateMatcher().Screen(new ScreeningRequest("r1", "  "));

        Assert.Empty(result.Matches);
    }
}
