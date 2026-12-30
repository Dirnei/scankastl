using Akka.Actor;
using Akka.Hosting;
using Akka.Streams;
using Akka.Streams.Dsl;
using ScanStation.Scanning;

namespace ScanStation.Tests;

public class StatusStreamTests : Akka.Hosting.TestKit.TestKit
{
    private static readonly PollingTimes Fast =
        new(TimeSpan.FromMilliseconds(10), TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100));

    private readonly FakeClient _client = new();

    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider)
    {
    }

    private void Watch()
    {
        var target = TestActor;
        StatusStream.Create(_client, Fast).RunForeach(signal => target.Tell(signal), Sys.Materializer());
    }

    [Fact]
    public async Task Emits_the_current_state_and_then_only_changes()
    {
        Watch();
        await ExpectMsgAsync(Seen(FeederState.Empty), cancellationToken: Ct);
        await ExpectNoMsgAsync(TimeSpan.FromMilliseconds(200), Ct);
        Assert.True(_client.Requests > 3);

        _client.Feeder = FeederState.Loaded;
        await ExpectMsgAsync(Seen(FeederState.Loaded), cancellationToken: Ct);
    }

    [Fact]
    public async Task Never_has_two_requests_in_flight()
    {
        _client.Delay = TimeSpan.FromMilliseconds(60); // Six times the polling interval.
        Watch();

        await AwaitAssertAsync(() => Assert.True(_client.Requests > 5), TimeSpan.FromSeconds(5), cancellationToken: Ct);

        Assert.Equal(1, _client.MaxParallel);
    }

    [Fact]
    public async Task Reports_a_lost_scanner_once_and_recovers()
    {
        Watch();
        await ExpectMsgAsync(Seen(FeederState.Empty), cancellationToken: Ct);

        _client.Broken = true;
        await ExpectMsgAsync<ScannerSignal.Lost>(cancellationToken: Ct);
        await ExpectNoMsgAsync(TimeSpan.FromMilliseconds(400), Ct);

        _client.Broken = false;
        await ExpectMsgAsync(Seen(FeederState.Empty), cancellationToken: Ct);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static ScannerSignal.Seen Seen(FeederState feeder) => new(new ScannerStatus(feeder, true));

    private sealed class FakeClient : IScannerClient
    {
        private int _requests;
        private int _parallel;

        public volatile bool Broken;
        public FeederState Feeder { get; set; } = FeederState.Empty;
        public TimeSpan Delay { get; set; }
        public int Requests => _requests;
        public int MaxParallel { get; private set; }

        public async Task<ScannerStatus> GetStatusAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _requests);
            MaxParallel = Math.Max(MaxParallel, Interlocked.Increment(ref _parallel));
            await Task.Delay(Delay, ct);
            Interlocked.Decrement(ref _parallel);
            // The reason differs every time, as it does with real network errors.
            return Broken ? throw new EsclException($"Attempt {_requests}") : new ScannerStatus(Feeder, true);
        }

        public Task<ScannerCapabilities> GetCapabilitiesAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<Uri> CreateJobAsync(ScanSettings settings, CancellationToken ct) => throw new NotSupportedException();
        public Task<byte[]?> GetNextDocumentAsync(Uri job, CancellationToken ct) => throw new NotSupportedException();
        public Task DeleteJobAsync(Uri job, CancellationToken ct) => throw new NotSupportedException();
    }
}
