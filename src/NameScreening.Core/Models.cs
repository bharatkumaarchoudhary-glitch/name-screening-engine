namespace NameScreening.Core;

/// <summary>One person or organisation on a watchlist, with all known spellings.</summary>
public sealed record WatchlistEntry(
    string Id,
    string PrimaryName,
    IReadOnlyList<string> Aliases,
    string ListSource,
    string? Country = null,
    DateOnly? DateOfBirth = null);

/// <summary>A name to check, e.g. a new customer or a person named in a news article.</summary>
public sealed record ScreeningRequest(
    string ReferenceId,
    string Name,
    string? Country = null,
    DateOnly? DateOfBirth = null);

public sealed record ScreeningMatch(
    string EntryId,
    string MatchedName,
    string ListSource,
    double Score,
    IReadOnlyList<string> Reasons);

public sealed record ScreeningResult(
    string ReferenceId,
    string InputName,
    IReadOnlyList<ScreeningMatch> Matches)
{
    public bool IsPotentialHit => Matches.Count > 0;
}

public sealed record MatcherOptions
{
    /// <summary>Minimum score (0..1) for a candidate to be reported.</summary>
    public double Threshold { get; init; } = 0.88;

    /// <summary>Upper bound on matches returned per request.</summary>
    public int MaxMatches { get; init; } = 5;
}
