using NameScreening.Core;

namespace NameScreening.Tests;

public class NameNormalizerTests
{
    [Theory]
    [InlineData("José Luis CARRANZA", "jose luis carranza")]
    [InlineData("  Dr.  Siobhán   O'Callaghan ", "siobhan ocallaghan")]
    [InlineData("Marchetti-Brandt, Elena", "marchetti brandt elena")]
    [InlineData("Mr. Mohammed Al-Rashidi Jr.", "mohammed al rashidi")]
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void Normalize_removes_accents_punctuation_and_titles(string input, string expected)
    {
        Assert.Equal(expected, NameNormalizer.Normalize(input));
    }
}

public class JaroWinklerTests
{
    // Reference values from the original Winkler paper examples.
    [Theory]
    [InlineData("martha", "marhta", 0.961)]
    [InlineData("dwayne", "duane", 0.840)]
    [InlineData("dixon", "dicksonx", 0.813)]
    public void Similarity_matches_published_examples(string a, string b, double expected)
    {
        Assert.Equal(expected, JaroWinkler.Similarity(a, b), precision: 3);
    }

    [Fact]
    public void Similarity_is_one_for_identical_and_zero_for_disjoint_strings()
    {
        Assert.Equal(1.0, JaroWinkler.Similarity("kolesnov", "kolesnov"));
        Assert.Equal(0.0, JaroWinkler.Similarity("abc", "xyz"));
        Assert.Equal(0.0, JaroWinkler.Similarity("abc", ""));
    }

    [Fact]
    public void Similarity_is_symmetric()
    {
        Assert.Equal(
            JaroWinkler.Similarity("venkataraman", "venkatraman"),
            JaroWinkler.Similarity("venkatraman", "venkataraman"),
            precision: 10);
    }
}

public class PhoneticKeyTests
{
    [Theory]
    [InlineData("robert", "R163")]
    [InlineData("rupert", "R163")]
    [InlineData("ashcraft", "A261")]
    [InlineData("tymczak", "T522")]
    [InlineData("mohammed", "M530")]
    [InlineData("muhammad", "M530")]
    public void Soundex_follows_the_standard_rules(string token, string expected)
    {
        Assert.Equal(expected, PhoneticKey.Soundex(token));
    }
}
