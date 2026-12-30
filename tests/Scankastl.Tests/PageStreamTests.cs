using System.Collections.Concurrent;
using System.Threading.Channels;
using Akka.Hosting;
using Akka.Streams;
using Akka.Streams.Dsl;
using Microsoft.Extensions.Logging.Abstractions;
using Scankastl.Processing;
using Scankastl.Storage;

namespace Scankastl.Tests;

public class PageStreamTests : Akka.Hosting.TestKit.TestKit
{
    private static readonly Page[] Pages =
        Enumerable.Range(1, 5).Select(i => new Page(Guid.NewGuid(), Guid.Empty, i, true, PageState.Pending)).ToArray();

    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider)
    {
    }

    private async Task<List<PageResult>> RunAsync(FakeProcessor processor, int parallelism)
    {
        var channel = Channel.CreateUnbounded<Page>();
        foreach (var page in Pages) channel.Writer.TryWrite(page);
        channel.Writer.Complete();
        var results = await PageStream.Create(channel.Reader, processor, parallelism, NullLogger.Instance, TestContext.Current.CancellationToken)
            .RunWith(Sink.Seq<PageResult>(), Sys.Materializer());
        return results.OrderBy(r => r.Page.Sheet).ToList();
    }

    [Fact]
    public async Task Failing_page_falls_back_and_the_others_continue()
    {
        var processor = new FakeProcessor { Failures = { [2] = 1, [3] = 99 } };

        var results = await RunAsync(processor, 1);

        Assert.Equal([PageState.Processed, PageState.Processed, PageState.Original, PageState.Processed, PageState.Processed],
            results.Select(r => r.State!.Value));
        Assert.Equal(2, processor.Attempts[3]);
    }

    [Fact]
    public async Task Unusable_page_is_reported_with_its_reason()
    {
        var results = await RunAsync(new FakeProcessor { Failures = { [1] = 99 }, OriginalFails = true }, 1);

        Assert.Null(results[0].State);
        Assert.Equal("disk full", results[0].Error);
        Assert.All(results.Skip(1), r => Assert.Equal(PageState.Processed, r.State));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    public async Task Parallelism_is_limited(int parallelism)
    {
        var processor = new FakeProcessor();
        await RunAsync(processor, parallelism);
        Assert.Equal(parallelism, processor.MaxParallel);
    }

    private sealed class FakeProcessor : IPageProcessor
    {
        private int _parallel;

        public Dictionary<int, int> Failures { get; } = [];
        public bool OriginalFails { get; init; }
        public ConcurrentDictionary<int, int> Attempts { get; } = [];
        public int MaxParallel { get; private set; }

        public async Task ProcessAsync(Page page, CancellationToken ct)
        {
            lock (this) MaxParallel = Math.Max(MaxParallel, ++_parallel);
            await Task.Delay(50, ct);
            lock (this) _parallel--;
            var attempt = Attempts.AddOrUpdate(page.Sheet, 1, (_, n) => n + 1);
            if (attempt <= Failures.GetValueOrDefault(page.Sheet)) throw new ToolException("broken");
        }

        public Task UseOriginalAsync(Page page, CancellationToken ct) =>
            OriginalFails ? throw new IOException("disk full") : Task.CompletedTask;

        public Task CreatePdfAsync(Guid documentId, IReadOnlyList<Page> pages, CancellationToken ct) => Task.CompletedTask;
    }
}
