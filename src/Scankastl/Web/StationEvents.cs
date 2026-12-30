using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using Akka;
using Akka.Actor;
using Akka.Hosting;
using Akka.Streams;
using Akka.Streams.Dsl;
using Scankastl.Documents;
using Scankastl.Scanning;

namespace Scankastl.Web;

/// <summary>Sends every change to all open browsers.</summary>
public sealed class StationEvents
{
    private const int BufferPerBrowser = 256;
    private static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);

    private readonly IMaterializer _materializer;
    private readonly Source<SseItem<object>, NotUsed> _events;

    public StationEvents(ActorSystem system)
    {
        _materializer = system.Materializer();
        var (receiver, events) = Source.ActorRef<object>(BufferPerBrowser, OverflowStrategy.DropHead)
            .Select(Convert)
            .ToMaterialized(BroadcastHub.Sink<SseItem<object>>(BufferPerBrowser), Keep.Both)
            .Run(_materializer);
        _events = events;
        // Without any reader the hub would stop taking events.
        events.RunWith(Sink.Ignore<SseItem<object>>(), _materializer);
        foreach (var type in new[] { typeof(StationStatus), typeof(OpenDocument), typeof(DocumentChanged), typeof(DocumentRemoved) })
            system.EventStream.Subscribe(receiver, type);
    }

    /// <summary>
    /// Changes from now on. A browser that is too slow is disconnected instead of silently missing changes. It then
    /// connects again and loads the full state.
    /// </summary>
    public async IAsyncEnumerable<SseItem<object>> WatchAsync([EnumeratorCancellation] CancellationToken ct)
    {
        var events = _events
            .Buffer(BufferPerBrowser, OverflowStrategy.Fail)
            .KeepAlive(Heartbeat, () => new SseItem<object>(new { }, "ping"))
            .Prepend(Source.Single(new SseItem<object>(new { }, "ready")))
            .RunAsAsyncEnumerable(_materializer);
        await using var reader = events.GetAsyncEnumerator(ct);
        while (true)
        {
            try
            {
                if (!await reader.MoveNextAsync()) yield break;
            }
            catch (Exception e) when (e is BufferOverflowException or OperationCanceledException or StreamDetachedException
                or AbruptTerminationException)
            {
                yield break;
            }
            yield return reader.Current;
        }
    }

    private static SseItem<object> Convert(object change) => change switch
    {
        StationStatus status => new(StationView.From(status), "station"),
        // Not "open", because browsers use that name themselves when a connection starts.
        OpenDocument open => new(open, "current"),
        DocumentChanged { Document: var document } => new(DocumentView.From(document), "document"),
        DocumentRemoved removed => new(removed, "removed"),
        _ => throw new ArgumentOutOfRangeException(nameof(change))
    };
}

public static class StationEventsExtensions
{
    public static AkkaConfigurationBuilder WithStationEvents(this AkkaConfigurationBuilder akka) =>
        akka.AddStartup((system, registry) => StationEventsHolder.Create(system));
}

/// <summary>Keeps the events object with its actor system, so that it lives exactly as long.</summary>
public sealed class StationEventsHolder : ExtensionIdProvider<StationEventsHolder.Extension>
{
    public static StationEvents Create(ActorSystem system) => system.WithExtension<Extension, StationEventsHolder>().Events;

    public override Extension CreateExtension(ExtendedActorSystem system) => new(new StationEvents(system));

    public sealed record Extension(StationEvents Events) : IExtension;
}
