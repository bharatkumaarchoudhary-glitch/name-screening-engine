namespace NameScreening.Core;

/// <summary>
/// Pre-processed, read-only view of a watchlist. Every alias is normalised once at load
/// time and indexed by "blocking keys" (2-letter token prefix and Soundex code), so a
/// lookup only scores a few hundred plausible candidates instead of the whole list.
/// Safe to share between threads.
/// </summary>
public sealed class WatchlistIndex
{
    private readonly Dictionary<string, int[]> _blocks;

    public WatchlistIndex(IEnumerable<WatchlistEntry> entries)
    {
        var entryList = entries.ToList();
        Entries = entryList;

        var names = new List<IndexedName>();
        var blocks = new Dictionary<string, List<int>>(StringComparer.Ordinal);

        for (var e = 0; e < entryList.Count; e++)
        {
            var entry = entryList[e];
            foreach (var raw in entry.Aliases.Prepend(entry.PrimaryName).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var normalized = NameNormalizer.Normalize(raw);
                if (normalized.Length == 0)
                {
                    continue;
                }

                var tokens = NameNormalizer.Tokenize(normalized);
                var nameIndex = names.Count;
                names.Add(new IndexedName(e, raw, tokens, SortedJoin(tokens)));

                foreach (var key in BlockingKeys(tokens))
                {
                    if (!blocks.TryGetValue(key, out var list))
                    {
                        blocks[key] = list = new List<int>();
                    }

                    if (list.Count == 0 || list[^1] != nameIndex)
                    {
                        list.Add(nameIndex);
                    }
                }
            }
        }

        Names = names;
        _blocks = blocks.ToDictionary(kv => kv.Key, kv => kv.Value.ToArray(), StringComparer.Ordinal);
    }

    public IReadOnlyList<WatchlistEntry> Entries { get; }

    internal IReadOnlyList<IndexedName> Names { get; }

    public int NameCount => Names.Count;

    /// <summary>
    /// Finds names that share blocking keys with the query. A candidate must be hit by at
    /// least two different query words (or one, for one-word queries): that keeps typos,
    /// reordered and shortened names, but drops the thousands of names that merely share
    /// a common first name or surname.
    /// </summary>
    internal void CollectCandidates(string[] queryTokens, Dictionary<int, int> hitMasks, List<int> into)
    {
        hitMasks.Clear();
        into.Clear();

        var usableTokens = 0;
        for (var t = 0; t < queryTokens.Length && t < 31; t++)
        {
            var token = queryTokens[t];
            if (token.Length < 2)
            {
                continue;
            }

            usableTokens++;
            var bit = 1 << t;
            foreach (var key in KeysFor(token))
            {
                if (!_blocks.TryGetValue(key, out var ids))
                {
                    continue;
                }

                foreach (var id in ids)
                {
                    hitMasks[id] = hitMasks.GetValueOrDefault(id) | bit;
                }
            }
        }

        var required = Math.Min(2, usableTokens);
        foreach (var (id, mask) in hitMasks)
        {
            if (System.Numerics.BitOperations.PopCount((uint)mask) >= required)
            {
                into.Add(id);
            }
        }
    }

    internal static string SortedJoin(string[] tokens)
    {
        var copy = (string[])tokens.Clone();
        Array.Sort(copy, StringComparer.Ordinal);
        return string.Join(' ', copy);
    }

    private static IEnumerable<string> BlockingKeys(string[] tokens)
    {
        foreach (var token in tokens)
        {
            // Single letters (initials) are too common to be useful blocks.
            if (token.Length < 2)
            {
                continue;
            }

            foreach (var key in KeysFor(token))
            {
                yield return key;
            }
        }
    }

    private static IEnumerable<string> KeysFor(string token)
    {
        yield return "p:" + token[..Math.Min(3, token.Length)];

        var soundex = PhoneticKey.Soundex(token);
        if (soundex.Length > 0)
        {
            yield return "s:" + soundex;
        }
    }

    internal sealed record IndexedName(int EntryIndex, string Original, string[] Tokens, string SortedTokens);
}
