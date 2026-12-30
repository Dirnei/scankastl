using System.Threading.Channels;
using Akka;
using Akka.Streams.Dsl;
using Scankastl.Storage;

namespace Scankastl.Processing;

/// <param name="State">Null when not even the original image could be used.</param>
public sealed record PageResult(Page Page, PageState? State, string? Error);

public static class PageStream
{
    /// <summary>
    /// Processes pages with limited parallelism. Only ids wait in the channel, images are loaded when their turn comes.
    /// A page that fails twice falls back to its original image, and no page can stop the stream. Only the station
    /// stopping ends it, without a result for the current pages, so that they are processed after the next start.
    /// </summary>
    public static Source<PageResult, NotUsed> Create(ChannelReader<Page> pages, IPageProcessor processor, int parallelism,
        ILogger logger, CancellationToken ct) =>
        ChannelSource.FromReader(pages).SelectAsyncUnordered(parallelism, page => Task.Run(() => ProcessAsync(page, processor, logger, ct)));

    private static async Task<PageResult> ProcessAsync(Page page, IPageProcessor processor, ILogger logger, CancellationToken ct)
    {
        const int attempts = 2;
        for (var attempt = 1; attempt <= attempts; attempt++)
        {
            try
            {
                await processor.ProcessAsync(page, ct);
                return new PageResult(page, PageState.Processed, null);
            }
            catch (Exception e) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(e, "Processing page {Page} failed (attempt {Attempt} of {Attempts})", page.Id, attempt, attempts);
            }
        }

        try
        {
            await processor.UseOriginalAsync(page, ct);
            return new PageResult(page, PageState.Original, null);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            logger.LogError(e, "Page {Page} could not be used at all", page.Id);
            return new PageResult(page, null, e.Message);
        }
    }
}
