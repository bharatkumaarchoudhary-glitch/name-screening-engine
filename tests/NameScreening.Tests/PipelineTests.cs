using NameScreening.Core;
using NameScreening.Pipeline;

namespace NameScreening.Tests;

public class PipelineTests
{
    private static NameMatcher CreateMatcher() => new(new WatchlistIndex(
    [
        new WatchlistEntry("WL-1", "Viktor Andreevich Kolesnov", [], "TEST")
    ]));

    private static async IAsyncEnumerable<ScreeningRequest> Requests(int count, int hitEvery)
    {
        for (var i = 0; i < count; i++)
        {
            var name = i % hitEvery == 0 ? "Viktor Kolesnov" : $"Person Number{i}";
            yield return new ScreeningRequest($"R{i}", name);
            await Task.Yield();
        }
    }

    [Fact]
    public async Task Processes_every_request_exactly_once_with_a_tiny_buffer()
    {
        // Capacity 2 forces the stages to wait on each other constantly (back-pressure).
        var pipeline = new ScreeningPipeline(CreateMatcher(), new PipelineOptions
        {
            MatchWorkers = 4,
            ChannelCapacity = 2,
            SinkBatchSize = 7
        });

        var seen = new List<string>();
        var report = await pipeline.RunAsync(Requests(500, hitEvery: 10), (batch, _) =>
        {
            seen.AddRange(batch.Select(r => r.ReferenceId));
            return ValueTask.CompletedTask;
        });

        Assert.Equal(500, report.Processed);
        Assert.Equal(50, report.PotentialHits);
        Assert.Equal(500, seen.Distinct().Count());
        Assert.Equal(500, seen.Count);
    }

    [Fact]
    public async Task Sink_is_called_in_batches_no_larger_than_configured()
    {
        var pipeline = new ScreeningPipeline(CreateMatcher(), new PipelineOptions { SinkBatchSize = 25 });
        var batchSizes = new List<int>();

        await pipeline.RunAsync(Requests(110, hitEvery: 50), (batch, _) =>
        {
            batchSizes.Add(batch.Count);
            return ValueTask.CompletedTask;
        });

        Assert.All(batchSizes, size => Assert.InRange(size, 1, 25));
        Assert.Equal(110, batchSizes.Sum());
    }

    [Fact]
    public async Task A_failing_sink_stops_the_pipeline_with_the_original_error()
    {
        var pipeline = new ScreeningPipeline(CreateMatcher(), new PipelineOptions
        {
            ChannelCapacity = 4,
            SinkBatchSize = 10
        });

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            pipeline.RunAsync(Requests(1_000, hitEvery: 10), (_, _) =>
                throw new InvalidOperationException("database unavailable")));

        Assert.Equal("database unavailable", error.Message);
    }

    [Fact]
    public async Task Reports_latency_for_every_stage()
    {
        var pipeline = new ScreeningPipeline(CreateMatcher());

        var report = await pipeline.RunAsync(Requests(100, hitEvery: 10), (_, _) => ValueTask.CompletedTask);

        Assert.Equal(["normalize", "match", "sink (per batch)"], report.Stages.Select(s => s.Stage));
        Assert.Equal(100, report.Stages[0].Count);
        Assert.Equal(100, report.Stages[1].Count);
        Assert.True(report.Stages[1].P99Us >= report.Stages[1].P50Us);
    }
}
