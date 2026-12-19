using System.Diagnostics;
using NameScreening.Core;
using NameScreening.Pipeline;

// Synthetic end-to-end benchmark: builds a watchlist, streams requests through the
// pipeline and reports throughput, per-stage latency and how many planted look-alike
// names were caught.
//
// dotnet run -c Release --project bench/NameScreening.Bench -- --watchlist 20000 --requests 200000

var watchlistSize = ArgInt("--watchlist", 20_000);
var requestCount = ArgInt("--requests", 200_000);
var workers = ArgInt("--workers", Environment.ProcessorCount);
var plantedRate = 0.02;
var random = new Random(42);

Console.WriteLine($"Building watchlist of {watchlistSize:N0} entries...");
var buildClock = Stopwatch.StartNew();
var generator = new NameGenerator(random);
var entries = Enumerable.Range(0, watchlistSize).Select(i => generator.Entry(i)).ToList();
var index = new WatchlistIndex(entries);
var matcher = new NameMatcher(index);
Console.WriteLine($"Indexed {index.NameCount:N0} names in {buildClock.ElapsedMilliseconds:N0} ms.");

// Requests: mostly fresh random names, plus a share of disguised watchlist names.
var expected = new Dictionary<string, (string EntryId, string Variant)>();
var requests = new List<ScreeningRequest>(requestCount);
for (var i = 0; i < requestCount; i++)
{
    var id = $"REQ-{i:D7}";
    if (random.NextDouble() < plantedRate)
    {
        var target = entries[random.Next(entries.Count)];
        var (variant, kind) = generator.Disguise(target.PrimaryName);
        expected[id] = (target.Id, kind);
        requests.Add(new ScreeningRequest(id, variant));
    }
    else
    {
        requests.Add(new ScreeningRequest(id, generator.FullName()));
    }
}

var caught = new Dictionary<string, (int Planted, int Caught)>();
long cleanWithHit = 0;

var pipeline = new ScreeningPipeline(matcher, new PipelineOptions { MatchWorkers = workers });
Console.WriteLine($"Screening {requestCount:N0} names with {workers} match workers...");

var report = await pipeline.RunAsync(ToAsync(requests), (batch, _) =>
{
    foreach (var result in batch)
    {
        if (expected.TryGetValue(result.ReferenceId, out var want))
        {
            var found = result.Matches.Any(m => m.EntryId == want.EntryId);
            var current = caught.GetValueOrDefault(want.Variant);
            caught[want.Variant] = (current.Planted + 1, current.Caught + (found ? 1 : 0));
        }
        else if (result.IsPotentialHit)
        {
            cleanWithHit++;
        }
    }

    return ValueTask.CompletedTask;
});

Console.WriteLine();
Console.WriteLine($"Processed:   {report.Processed:N0} names in {report.Elapsed.TotalSeconds:N2} s");
Console.WriteLine($"Throughput:  {report.ItemsPerSecond:N0} names/s  (~{report.ItemsPerSecond * 86_400 / 1_000_000:N0} million names/day)");
Console.WriteLine();
Console.WriteLine("| Stage | Items | p50 (µs) | p95 (µs) | p99 (µs) | max (µs) |");
Console.WriteLine("|---|---:|---:|---:|---:|---:|");
foreach (var s in report.Stages)
{
    Console.WriteLine($"| {s.Stage} | {s.Count:N0} | {s.P50Us:N1} | {s.P95Us:N1} | {s.P99Us:N1} | {s.MaxUs:N1} |");
}

Console.WriteLine();
Console.WriteLine("| Planted variant | Planted | Caught | Recall |");
Console.WriteLine("|---|---:|---:|---:|");
foreach (var (kind, stats) in caught.OrderBy(k => k.Key))
{
    Console.WriteLine($"| {kind} | {stats.Planted:N0} | {stats.Caught:N0} | {100.0 * stats.Caught / stats.Planted:N1}% |");
}

var cleanCount = requestCount - expected.Count;
Console.WriteLine();
Console.WriteLine($"Random (non-planted) names flagged: {cleanWithHit:N0} of {cleanCount:N0} " +
                  $"({100.0 * cleanWithHit / Math.Max(1, cleanCount):N2}%)");

static async IAsyncEnumerable<ScreeningRequest> ToAsync(IEnumerable<ScreeningRequest> items)
{
    foreach (var item in items)
    {
        yield return item;
    }

    await Task.CompletedTask;
}

int ArgInt(string name, int fallback)
{
    var i = Array.IndexOf(args, name);
    return i >= 0 && i + 1 < args.Length && int.TryParse(args[i + 1], out var v) ? v : fallback;
}

/// <summary>Builds pronounceable synthetic names so no real person appears in the data.</summary>
internal sealed class NameGenerator(Random random)
{
    private static readonly string[] Onsets =
        ["b", "d", "f", "g", "h", "k", "l", "m", "n", "p", "r", "s", "t", "v", "z", "br", "dr", "gr", "kr", "st", "sh", "ch", "th"];

    private static readonly string[] Vowels = ["a", "e", "i", "o", "u", "ai", "ei", "ou", "ia"];
    private static readonly string[] Codas = ["", "", "n", "r", "s", "l", "m", "k", "v", "x"];

    public string Word()
    {
        var syllables = random.Next(2, 4);
        var word = string.Concat(Enumerable.Range(0, syllables)
            .Select(_ => Onsets[random.Next(Onsets.Length)] + Vowels[random.Next(Vowels.Length)]));
        word += Codas[random.Next(Codas.Length)];
        return char.ToUpperInvariant(word[0]) + word[1..];
    }

    public string FullName() => random.NextDouble() < 0.4
        ? $"{Word()} {Word()} {Word()}"
        : $"{Word()} {Word()}";

    public WatchlistEntry Entry(int i)
    {
        var name = FullName();
        var aliases = random.NextDouble() < 0.5 ? new[] { Disguise(name).Variant } : Array.Empty<string>();
        return new WatchlistEntry($"WL-{i:D6}", name, aliases, "SYNTHETIC");
    }

    public (string Variant, string Kind) Disguise(string name)
    {
        var tokens = name.Split(' ');
        switch (random.Next(5))
        {
            case 0:
                return (string.Join(' ', tokens.Reverse()), "reordered");
            case 1:
            {
                var t = random.Next(tokens.Length);
                var w = tokens[t];
                if (w.Length > 3)
                {
                    var p = random.Next(1, w.Length - 1);
                    tokens[t] = w[..p] + w[p + 1] + w[p] + w[(p + 2)..];
                }

                return (string.Join(' ', tokens), "typo (swapped letters)");
            }
            case 2:
            {
                var t = random.Next(tokens.Length);
                var w = tokens[t];
                if (w.Length > 3)
                {
                    var p = random.Next(1, w.Length);
                    tokens[t] = w.Remove(p, 1);
                }

                return (string.Join(' ', tokens), "typo (missing letter)");
            }
            case 3:
                return ($"Mr. {name.ToUpperInvariant().Replace('A', 'Á').Replace('E', 'É')}", "accents, caps, title");
            default:
                return tokens.Length > 2
                    ? ($"{tokens[0]} {tokens[^1]}", "middle name dropped")
                    : (string.Join('-', tokens), "hyphenated");
        }
    }
}
