using System.Diagnostics;
using System.Threading.Channels;
using NameScreening.Core;

namespace NameScreening.Pipeline;

public sealed record PipelineOptions
{
    /// <summary>Number of concurrent matching workers (the CPU-heavy stage).</summary>
    public int MatchWorkers { get; init; } = Environment.ProcessorCount;

    /// <summary>
    /// Bounded queue size between stages. When a downstream stage falls behind, upstream
    /// stages wait instead of filling memory: this is the back-pressure.
    /// </summary>
    public int ChannelCapacity { get; init; } = 1_000;

    /// <summary>Results are handed to the sink in batches of this size.</summary>
    public int SinkBatchSize { get; init; } = 500;
}

public sealed record PipelineReport(
    long Processed,
    long PotentialHits,
    TimeSpan Elapsed,
    IReadOnlyList<LatencySummary> Stages)
{
    public double ItemsPerSecond => Elapsed.TotalSeconds > 0 ? Processed / Elapsed.TotalSeconds : 0;
}

/// <summary>
/// Three-stage producer/consumer pipeline:
/// normalise (1 worker) -> match (N workers) -> sink (1 writer, batched).
/// Stages are connected by bounded channels, so each one scales and fails independently,
/// the same shape as a Kafka consumer group with a single-writer storage stage.
/// </summary>
public sealed class ScreeningPipeline
{
    private readonly NameMatcher _matcher;
    private readonly PipelineOptions _options;

    public ScreeningPipeline(NameMatcher matcher, PipelineOptions? options = null)
    {
        _matcher = matcher;
        _options = options ?? new PipelineOptions();
        if (_options.MatchWorkers < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(options), "MatchWorkers must be at least 1.");
        }
    }

    /// <param name="source">Incoming names, e.g. read from a queue or file.</param>
    /// <param name="sink">
    /// Receives batches of results. Called from a single task, so it can write to a database
    /// without lock contention or deadlocks.
    /// </param>
    public async Task<PipelineReport> RunAsync(
        IAsyncEnumerable<ScreeningRequest> source,
        Func<IReadOnlyList<ScreeningResult>, CancellationToken, ValueTask> sink,
        CancellationToken cancellationToken = default)
    {
        var normalized = Channel.CreateBounded<NormalizedRequest>(new BoundedChannelOptions(_options.ChannelCapacity)
        {
            SingleWriter = true,
            SingleReader = _options.MatchWorkers == 1,
            FullMode = BoundedChannelFullMode.Wait
        });

        var results = Channel.CreateBounded<ScreeningResult>(new BoundedChannelOptions(_options.ChannelCapacity)
        {
            SingleWriter = _options.MatchWorkers == 1,
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });

        var normalizeRecorder = new LatencyRecorder();
        var matchRecorders = Enumerable.Range(0, _options.MatchWorkers).Select(_ => new LatencyRecorder()).ToArray();
        var sinkRecorder = new LatencyRecorder();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = linked.Token;
        var clock = Stopwatch.StartNew();

        var normalizeTask = Task.Run(() => NormalizeAsync(source, normalized.Writer, normalizeRecorder, token), token);

        var matchTasks = matchRecorders
            .Select(recorder => Task.Run(() => MatchAsync(normalized.Reader, results.Writer, recorder, token), token))
            .ToArray();

        // Close the results channel once every match worker is done (or one has failed).
        var matchersDone = Task.WhenAll(matchTasks).ContinueWith(
            t => results.Writer.TryComplete(t.Exception?.GetBaseException()),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);

        var sinkTask = Task.Run(() => SinkAsync(results.Reader, sink, sinkRecorder, token), token);

        // If any stage fails, cancel the others at once so none of them waits forever on a
        // full or empty channel; the original error is what the caller sees.
        async Task CancelOthersOnFailure(Task stage)
        {
            try
            {
                await stage.ConfigureAwait(false);
            }
            catch
            {
                linked.Cancel();
                throw;
            }
        }

        try
        {
            await Task.WhenAll(
                CancelOthersOnFailure(normalizeTask),
                CancelOthersOnFailure(Task.WhenAll(matchTasks)),
                CancelOthersOnFailure(sinkTask)).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A stage was cancelled because another one failed: report the real failure.
            var failure = new[] { normalizeTask, sinkTask }.Concat(matchTasks)
                .FirstOrDefault(t => t.IsFaulted)?.Exception?.GetBaseException();
            if (failure is not null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
            }

            throw;
        }
        finally
        {
            await matchersDone.ConfigureAwait(false);
        }

        clock.Stop();
        var (processed, hits) = sinkTask.Result;

        return new PipelineReport(
            processed,
            hits,
            clock.Elapsed,
            new[]
            {
                LatencyRecorder.Summarize("normalize", new[] { normalizeRecorder }),
                LatencyRecorder.Summarize("match", matchRecorders),
                LatencyRecorder.Summarize("sink (per batch)", new[] { sinkRecorder })
            });
    }

    private static async Task NormalizeAsync(
        IAsyncEnumerable<ScreeningRequest> source,
        ChannelWriter<NormalizedRequest> writer,
        LatencyRecorder recorder,
        CancellationToken token)
    {
        try
        {
            await foreach (var request in source.WithCancellation(token).ConfigureAwait(false))
            {
                var start = Stopwatch.GetTimestamp();
                var tokens = NameNormalizer.Tokenize(NameNormalizer.Normalize(request.Name));
                recorder.Record(Stopwatch.GetTimestamp() - start);

                await writer.WriteAsync(new NormalizedRequest(request, tokens), token).ConfigureAwait(false);
            }

            writer.TryComplete();
        }
        catch (Exception ex)
        {
            writer.TryComplete(ex);
            throw;
        }
    }

    private async Task MatchAsync(
        ChannelReader<NormalizedRequest> reader,
        ChannelWriter<ScreeningResult> writer,
        LatencyRecorder recorder,
        CancellationToken token)
    {
        await foreach (var item in reader.ReadAllAsync(token).ConfigureAwait(false))
        {
            var start = Stopwatch.GetTimestamp();
            var result = _matcher.Screen(item.Request, item.Tokens);
            recorder.Record(Stopwatch.GetTimestamp() - start);

            await writer.WriteAsync(result, token).ConfigureAwait(false);
        }
    }

    private async Task<(long Processed, long Hits)> SinkAsync(
        ChannelReader<ScreeningResult> reader,
        Func<IReadOnlyList<ScreeningResult>, CancellationToken, ValueTask> sink,
        LatencyRecorder recorder,
        CancellationToken token)
    {
        long processed = 0;
        long hits = 0;
        var batch = new List<ScreeningResult>(_options.SinkBatchSize);

        async ValueTask FlushAsync()
        {
            if (batch.Count == 0)
            {
                return;
            }

            var start = Stopwatch.GetTimestamp();
            await sink(batch.ToArray(), token).ConfigureAwait(false);
            recorder.Record(Stopwatch.GetTimestamp() - start);
            batch.Clear();
        }

        await foreach (var result in reader.ReadAllAsync(token).ConfigureAwait(false))
        {
            processed++;
            if (result.IsPotentialHit)
            {
                hits++;
            }

            batch.Add(result);
            if (batch.Count >= _options.SinkBatchSize)
            {
                await FlushAsync().ConfigureAwait(false);
            }
        }

        await FlushAsync().ConfigureAwait(false);
        return (processed, hits);
    }

    private sealed record NormalizedRequest(ScreeningRequest Request, string[] Tokens);
}
