using Akka;
using Akka.Streams;
using Akka.Streams.Dsl;

namespace Scankastl.Scanning;

public abstract record ScannerSignal
{
    public sealed record Seen(ScannerStatus Status) : ScannerSignal;

    public sealed record Lost(string Reason) : ScannerSignal;
}

public sealed record PollingTimes(TimeSpan Interval, TimeSpan MinRetryDelay, TimeSpan MaxRetryDelay)
{
    // The longest retry delay plus one request stays well below the 30 seconds allowed for reconnecting.
    public static readonly PollingTimes Default =
        new(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(8));
}

public static class StatusStream
{
    /// <summary>
    /// Emits the scanner's current state and then every change, including losing the connection and getting it back.
    /// Never has more than one request in flight.
    /// </summary>
    public static Source<ScannerSignal, NotUsed> Create(IScannerClient client, PollingTimes times) =>
        RestartSource.WithBackoff(
                () => Source.Tick(TimeSpan.Zero, times.Interval, NotUsed.Instance)
                    .SelectAsync(1, _ => AskAsync(client))
                    // Reports the loss and ends this attempt, so that the next one starts after a delay.
                    .TakeWhile(signal => signal is ScannerSignal.Seen, inclusive: true)
                    .MapMaterializedValue(_ => NotUsed.Instance),
                RestartSettings.Create(times.MinRetryDelay, times.MaxRetryDelay, 0.2))
            .StatefulSelectMany<ScannerSignal, ScannerSignal, NotUsed>(() =>
            {
                ScannerSignal? last = null;
                return signal =>
                {
                    // The reason may differ between attempts, but the scanner is still equally lost.
                    var unchanged = signal == last || (signal is ScannerSignal.Lost && last is ScannerSignal.Lost);
                    last = signal;
                    return unchanged ? [] : [signal];
                };
            });

    private static async Task<ScannerSignal> AskAsync(IScannerClient client)
    {
        try
        {
            return new ScannerSignal.Seen(await client.GetStatusAsync(CancellationToken.None));
        }
        catch (EsclException e)
        {
            return new ScannerSignal.Lost(e.Message);
        }
    }
}
