namespace NameScreening.Core;

/// <summary>
/// Scores a request against the watchlist and returns the candidates above the threshold.
/// Thread-safe: one instance can serve many concurrent workers.
/// </summary>
public sealed class NameMatcher
{
    private readonly WatchlistIndex _index;
    private readonly MatcherOptions _options;
    private readonly ThreadLocal<(Dictionary<int, int> Masks, List<int> Ids)> _buffers =
        new(() => (new Dictionary<int, int>(1024), new List<int>(64)));

    public NameMatcher(WatchlistIndex index, MatcherOptions? options = null)
    {
        _index = index;
        _options = options ?? new MatcherOptions();
    }

    public MatcherOptions Options => _options;

    public ScreeningResult Screen(ScreeningRequest request)
    {
        var normalized = NameNormalizer.Normalize(request.Name);
        return Screen(request, NameNormalizer.Tokenize(normalized));
    }

    /// <summary>Screens a request whose name has already been normalised and tokenised.</summary>
    public ScreeningResult Screen(ScreeningRequest request, string[] queryTokens)
    {
        if (queryTokens.Length == 0)
        {
            return new ScreeningResult(request.ReferenceId, request.Name, Array.Empty<ScreeningMatch>());
        }

        var (masks, candidates) = _buffers.Value;
        _index.CollectCandidates(queryTokens, masks, candidates);

        var querySorted = WatchlistIndex.SortedJoin(queryTokens);
        var bestPerEntry = new Dictionary<int, ScreeningMatch>();

        foreach (var nameId in candidates)
        {
            var candidate = _index.Names[nameId];
            var entry = _index.Entries[candidate.EntryIndex];

            // Score first without building explanations; most candidates are rejected here.
            var score = NameScore(queryTokens, querySorted, candidate.Tokens, candidate.SortedTokens, reasons: null);
            score = ApplyAttributeEvidence(score, request, entry, reasons: null);
            if (score < _options.Threshold)
            {
                continue;
            }

            var reasons = new List<string>(3);
            NameScore(queryTokens, querySorted, candidate.Tokens, candidate.SortedTokens, reasons);
            ApplyAttributeEvidence(score, request, entry, reasons);

            if (!bestPerEntry.TryGetValue(candidate.EntryIndex, out var existing) || existing.Score < score)
            {
                bestPerEntry[candidate.EntryIndex] = new ScreeningMatch(
                    entry.Id, candidate.Original, entry.ListSource, Math.Round(score, 4), reasons);
            }
        }

        var matches = bestPerEntry.Values
            .OrderByDescending(m => m.Score)
            .Take(_options.MaxMatches)
            .ToList();

        return new ScreeningResult(request.ReferenceId, request.Name, matches);
    }

    /// <summary>
    /// Takes the better of two views: the whole name with tokens sorted (handles reordered
    /// names) and a token-by-token best match (handles missing middle names).
    /// </summary>
    internal static double NameScore(
        string[] query, string querySorted, string[] candidate, string candidateSorted, List<string>? reasons)
    {
        var sortedScore = JaroWinkler.Similarity(querySorted, candidateSorted);
        var tokenScore = TokenScore(query, candidate);

        if (tokenScore > sortedScore)
        {
            reasons?.Add($"token match {tokenScore:0.00}");
            return tokenScore;
        }

        reasons?.Add($"full-name match {sortedScore:0.00}");
        return sortedScore;
    }

    private static double TokenScore(string[] query, string[] candidate)
    {
        // Every token of the shorter name must find a good partner in the longer one.
        var (shorter, longer) = query.Length <= candidate.Length ? (query, candidate) : (candidate, query);
        if (shorter.Length < 2)
        {
            // One-word names are too ambiguous to score on tokens alone.
            return 0.0;
        }

        double weighted = 0;
        double totalWeight = 0;
        foreach (var token in shorter)
        {
            var best = 0.0;
            foreach (var other in longer)
            {
                var s = JaroWinkler.Similarity(token, other);
                if (s > best)
                {
                    best = s;
                }
            }

            weighted += best * token.Length;
            totalWeight += token.Length;
        }

        // Small penalty for each unmatched extra token in the longer name.
        var coverage = (double)shorter.Length / longer.Length;
        var penalty = (1 - coverage) * 0.05;
        return weighted / totalWeight - penalty;
    }

    private static double ApplyAttributeEvidence(
        double score, ScreeningRequest request, WatchlistEntry entry, List<string>? reasons)
    {
        if (request.DateOfBirth is { } dob && entry.DateOfBirth is { } listedDob)
        {
            if (dob == listedDob)
            {
                score += 0.05;
                reasons?.Add("date of birth matches");
            }
            else if (dob.Year != listedDob.Year)
            {
                score -= 0.15;
                reasons?.Add("date of birth differs");
            }
        }

        if (!string.IsNullOrEmpty(request.Country) && !string.IsNullOrEmpty(entry.Country))
        {
            if (string.Equals(request.Country, entry.Country, StringComparison.OrdinalIgnoreCase))
            {
                reasons?.Add("country matches");
            }
            else
            {
                score -= 0.05;
                reasons?.Add("country differs");
            }
        }

        return Math.Clamp(score, 0.0, 1.0);
    }
}
