using Akka.Actor;
using Akka.Hosting;
using Akka.TestKit;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Scankastl.Documents;
using Scankastl.Scanning;
using Scankastl.Settings;
using Scankastl.Simulator;
using Scankastl.Storage;

namespace Scankastl.Tests;

/// <summary>The real scanner client and status stream against the simulated scanner.</summary>
public sealed class ScannerActorTests : Akka.Hosting.TestKit.TestKit
{
    private static readonly byte[] Side = [0xFF, 0xD8, 0xFF, 0xD9];
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(300);

    private readonly TemporaryFolder _folder = new();
    private readonly FakeScanner _scanner = new((_, _) => Side);
    private StationDatabase _database = null!;
    private TestProbe _intake = null!;
    private IActorRef _actor = null!;
    private long _freeBytes = long.MaxValue;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected override void ConfigureServices(HostBuilderContext context, IServiceCollection services) => services
        .AddSingleton(Options.Create(new StationOptions { Scanner = { Address = _scanner.Address.ToString() } }))
        .AddScannerClient();

    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider)
    {
    }

    protected override async Task AfterAllAsync()
    {
        await base.AfterAllAsync();
        await _scanner.DisposeAsync();
        _folder.Dispose();
    }

    private void Start(int resolution = 300)
    {
        _database ??= new StationDatabase(_folder["station.db"]);
        _intake = CreateTestProbe();
        var client = Host.Services.GetRequiredService<IScannerClient>();
        var settings = new ScannerActorSettings(new ScanSettings(resolution, ScanColorMode.Color), Settle, 1000,
            new PollingTimes(TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(50), TimeSpan.FromMilliseconds(100)));
        IActorRef intake = _intake;
        Func<long> free = () => _freeBytes;
        _actor = Sys.ActorOf(Props.Create(() => new ScannerActor(client, _database, free, settings, intake, NullLogger.Instance)));
    }

    private Task<StationStatus> StatusAsync() => _actor.Ask<StationStatus>(GetStationStatus.Instance, TimeSpan.FromSeconds(3), Ct);

    private Task WaitForAsync(ScannerMode mode, ScanProblem problem = ScanProblem.None) => AwaitAssertAsync(async () =>
    {
        var status = await StatusAsync();
        Assert.Equal((mode, problem), (status.Mode, status.Problem));
    }, TimeSpan.FromSeconds(5), TimeSpan.FromMilliseconds(20), Ct);

    /// <summary>Long enough for a wrong scan to have started.</summary>
    private static Task GiveItTimeAsync() => Task.Delay(Settle * 2, Ct);

    private async Task ExpectScanAsync() => await _intake.FishForMessageAsync(m => m is SheetScanned, TimeSpan.FromSeconds(5), cancellationToken: Ct);

    [Fact]
    public async Task Inserted_sheets_are_scanned_one_after_the_other()
    {
        Start();
        await WaitForAsync(ScannerMode.Empty);

        _scanner.Paper = Paper.Loaded;
        await ExpectScanAsync();
        _scanner.Paper = Paper.Loaded;
        await ExpectScanAsync();

        Assert.Equal(2, _scanner.JobsStarted);
        Assert.Equal(1, _scanner.MaxParallelRequests);
        await WaitForAsync(ScannerMode.Empty);
    }

    [Fact]
    public async Task Sheet_removed_while_settling_is_not_scanned()
    {
        Start();
        await WaitForAsync(ScannerMode.Empty);
        _scanner.Paper = Paper.Loaded;
        await WaitForAsync(ScannerMode.Settling);
        _scanner.Paper = Paper.Empty;

        await GiveItTimeAsync();

        Assert.Equal(0, _scanner.JobsStarted);
        await WaitForAsync(ScannerMode.Empty);
    }

    [Fact]
    public async Task Sheet_loaded_before_the_start_needs_the_button_or_reinserting()
    {
        _scanner.Paper = Paper.Loaded;
        Start();
        await WaitForAsync(ScannerMode.WaitingForEmpty);
        await GiveItTimeAsync();
        Assert.Equal(0, _scanner.JobsStarted);

        _actor.Tell(ButtonPressed.Instance);

        await ExpectScanAsync();
    }

    [Fact]
    public async Task Paused_station_scans_only_by_button_and_stays_paused_after_a_restart()
    {
        Start();
        await WaitForAsync(ScannerMode.Empty);
        await _actor.Ask<Akka.Done>(new SetPaused(true), TimeSpan.FromSeconds(3), Ct);
        _scanner.Paper = Paper.Loaded;
        await WaitForAsync(ScannerMode.WaitingForEmpty);
        await GiveItTimeAsync();
        Assert.Equal(0, _scanner.JobsStarted);

        _actor.Tell(ButtonPressed.Instance);
        await ExpectScanAsync();
        Assert.True((await StatusAsync()).Paused);

        await _actor.GracefulStop(TimeSpan.FromSeconds(3));
        Start();
        await WaitForAsync(ScannerMode.Empty);
        Assert.True((await StatusAsync()).Paused);
    }

    [Fact]
    public async Task Resuming_does_not_scan_a_sheet_that_is_already_loaded()
    {
        Start();
        await WaitForAsync(ScannerMode.Empty);
        _actor.Tell(new SetPaused(true));
        _scanner.Paper = Paper.Loaded;
        await WaitForAsync(ScannerMode.WaitingForEmpty);
        _actor.Tell(new SetPaused(false));
        await GiveItTimeAsync();
        Assert.Equal(0, _scanner.JobsStarted);

        _scanner.Paper = Paper.Empty;
        await WaitForAsync(ScannerMode.Empty);
        _scanner.Paper = Paper.Loaded;
        await ExpectScanAsync();
    }

    [Fact]
    public async Task Button_pressed_just_before_the_sheet_is_noticed_counts_even_while_paused()
    {
        Start();
        await WaitForAsync(ScannerMode.Empty);
        _actor.Tell(new SetPaused(true));

        _actor.Tell(ButtonPressed.Instance);
        _scanner.Paper = Paper.Loaded;

        await ExpectScanAsync();
    }

    [Fact]
    public async Task Button_during_automatic_scanning_scans_once()
    {
        _scanner.TimePerSide = TimeSpan.FromMilliseconds(200);
        Start();
        await WaitForAsync(ScannerMode.Empty);
        _scanner.Paper = Paper.Loaded;
        await WaitForAsync(ScannerMode.Settling);
        _actor.Tell(ButtonPressed.Instance);
        await WaitForAsync(ScannerMode.Scanning);
        _actor.Tell(ButtonPressed.Instance);

        await ExpectScanAsync();
        await GiveItTimeAsync();

        Assert.Equal(1, _scanner.JobsStarted);
    }

    [Fact]
    public async Task Jam_needs_attention_until_the_feeder_is_empty()
    {
        _scanner.JamAfterSides = 1;
        Start();
        await WaitForAsync(ScannerMode.Empty);
        _scanner.Paper = Paper.Loaded;
        await WaitForAsync(ScannerMode.Attention, ScanProblem.Jam);
        await _intake.FishForMessageAsync(m => m is SheetScanned ? throw new Exception("Incomplete sheet was added") : m is SheetStuck,
            TimeSpan.FromSeconds(3), cancellationToken: Ct);
        Assert.Equal(1, _scanner.DeletedJobs);

        // Neither the paper showing up as loaded nor the button may scan the damaged sheet again.
        _scanner.Paper = Paper.Loaded;
        _actor.Tell(ButtonPressed.Instance);
        await GiveItTimeAsync();
        Assert.Equal(1, _scanner.JobsStarted);

        _scanner.Paper = Paper.Empty;
        await WaitForAsync(ScannerMode.Empty, ScanProblem.SheetFailed); // "Insert the sheet again" stays visible.
        _scanner.Paper = Paper.Loaded;
        await ExpectScanAsync();
        await WaitForAsync(ScannerMode.Empty);
    }

    [Fact]
    public async Task Sheet_with_a_missing_side_is_not_passed_on()
    {
        _scanner.SidesPerSheet = 1;
        Start();
        await WaitForAsync(ScannerMode.Empty);
        _scanner.Paper = Paper.Loaded;

        await WaitForAsync(ScannerMode.Empty, ScanProblem.SheetFailed);

        Assert.DoesNotContain(_intake.ReceiveWhile<object>(TimeSpan.FromMilliseconds(300), m => m, cancellationToken: Ct), m => m is SheetScanned);
    }

    [Fact]
    public async Task Low_storage_prevents_the_scan()
    {
        _freeBytes = 999;
        Start();
        await WaitForAsync(ScannerMode.Empty);
        _scanner.Paper = Paper.Loaded;
        await WaitForAsync(ScannerMode.WaitingForEmpty, ScanProblem.StorageLow);
        Assert.Equal(0, _scanner.JobsStarted);

        _freeBytes = 1000;
        _scanner.Paper = Paper.Empty;
        await WaitForAsync(ScannerMode.Empty);
        _scanner.Paper = Paper.Loaded;
        await ExpectScanAsync();
    }

    [Fact]
    public async Task Unsupported_resolution_is_named()
    {
        Start(resolution: 299);
        await WaitForAsync(ScannerMode.Empty);
        _scanner.Paper = Paper.Loaded;

        await WaitForAsync(ScannerMode.Attention, ScanProblem.UnsupportedSetting);

        Assert.Contains("Resolution 299", (await StatusAsync()).Detail);
        Assert.Equal(0, _scanner.JobsStarted);
    }

    [Fact]
    public async Task Reconnects_by_itself()
    {
        Start();
        await WaitForAsync(ScannerMode.Empty);
        _scanner.Disconnect();
        await WaitForAsync(ScannerMode.Disconnected);

        _scanner.Reconnect();
        await WaitForAsync(ScannerMode.Empty);
        _scanner.Paper = Paper.Loaded;
        await ExpectScanAsync();
    }
}
