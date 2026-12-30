using Akka.Actor;
using Akka.Configuration;
using Akka.Hosting;
using Akka.TestKit;
using Scankastl.Documents;
using Scankastl.Storage;

namespace Scankastl.Tests;

/// <summary>Runs with virtual time.</summary>
public sealed class IntakeActorTests : Akka.Hosting.TestKit.TestKit
{
    private readonly TemporaryFolder _folder = new();
    private StationDatabase _database = null!;
    private TestProbe _documents = null!;
    private IActorRef _intake = null!;

    protected override Config Config => "akka.scheduler.implementation = \"Akka.TestKit.TestScheduler, Akka.TestKit\"";

    private TestScheduler Time => (TestScheduler)Sys.Scheduler;
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider)
    {
    }

    protected override async Task AfterAllAsync()
    {
        await base.AfterAllAsync();
        _folder.Dispose();
    }

    private void Start()
    {
        _database ??= new StationDatabase(_folder["station.db"]);
        _documents = CreateTestProbe();
        IActorRef documents = _documents;
        _intake = Sys.ActorOf(Props.Create(() => new IntakeActor(_database, documents, TimeSpan.FromSeconds(20))));
        _intake.Tell(FeederClear.Instance);
    }

    /// <summary>A sheet as the scanner actor reports it, answered as the document actor would.</summary>
    private async Task<Guid> ScanAsync()
    {
        _intake.Tell(SheetExpected.Instance);
        _intake.Tell(new SheetScanned([], []));
        _intake.Tell(FeederClear.Instance);
        var id = (await _documents.ExpectMsgAsync<AddSheet>(cancellationToken: Ct)).DocumentId;
        _intake.Tell(new SheetStored(id));
        return id;
    }

    private async Task AdvanceAsync(double seconds)
    {
        await SettledAsync();
        Time.Advance(TimeSpan.FromSeconds(seconds));
    }

    private Task<OpenDocument> SettledAsync() => _intake.Ask<OpenDocument>(GetOpenDocument.Instance, cancellationToken: Ct);

    private async Task ExpectOpenAsync()
    {
        await SettledAsync();
        await _documents.ExpectNoMsgAsync(TimeSpan.Zero, Ct);
    }

    private async Task ExpectClosedAsync(Guid id) =>
        Assert.Equal(id, (await _documents.ExpectMsgAsync<CloseDocument>(cancellationToken: Ct)).DocumentId);

    [Fact]
    public async Task Sheets_within_the_time_share_a_document()
    {
        Start();
        var first = await ScanAsync();
        await AdvanceAsync(10);
        Assert.Equal(first, await ScanAsync());
        await AdvanceAsync(19); // The time started again with the second sheet.
        await ExpectOpenAsync();
        await AdvanceAsync(1.1);
        await ExpectClosedAsync(first);
    }

    [Fact]
    public async Task Later_sheet_starts_a_new_document()
    {
        Start();
        var first = await ScanAsync();
        await AdvanceAsync(30);
        await ExpectClosedAsync(first);
        Assert.NotEqual(first, await ScanAsync());
    }

    [Fact]
    public async Task Sheet_inserted_just_in_time_counts_even_if_scanning_takes_longer()
    {
        Start();
        var first = await ScanAsync();
        await AdvanceAsync(19);
        _intake.Tell(SheetExpected.Instance);
        await AdvanceAsync(30);
        await ExpectOpenAsync();
        Assert.Equal(first, await ScanAsync());
    }

    [Fact]
    public async Task Stuck_sheet_keeps_the_document_open_until_the_feeder_is_clear()
    {
        Start();
        var first = await ScanAsync();
        _intake.Tell(SheetExpected.Instance);
        _intake.Tell(SheetStuck.Instance);
        await AdvanceAsync(600);
        await ExpectOpenAsync();

        _intake.Tell(FeederClear.Instance);
        await AdvanceAsync(19);
        Assert.Equal(first, await ScanAsync());
    }

    [Fact]
    public async Task Finishing_closes_now_and_the_next_sheet_is_a_new_document()
    {
        Start();
        var first = await ScanAsync();
        _intake.Tell(FinishDocument.Instance);
        await ExpectClosedAsync(first);
        Assert.NotEqual(first, await ScanAsync());
    }

    [Fact]
    public async Task Finishing_during_a_scan_includes_that_sheet()
    {
        Start();
        var first = await ScanAsync();
        _intake.Tell(SheetExpected.Instance);
        _intake.Tell(FinishDocument.Instance);
        await ExpectOpenAsync();
        _intake.Tell(new SheetScanned([], []));

        Assert.Equal(first, (await _documents.ExpectMsgAsync<AddSheet>(cancellationToken: Ct)).DocumentId);
        await ExpectClosedAsync(first);
    }

    [Fact]
    public async Task Finishing_during_a_scan_that_fails_closes_without_the_sheet()
    {
        Start();
        var first = await ScanAsync();
        _intake.Tell(SheetExpected.Instance);
        _intake.Tell(FinishDocument.Instance);
        _intake.Tell(SheetStuck.Instance);
        await ExpectClosedAsync(first);
    }

    [Fact]
    public async Task Open_document_continues_after_a_restart()
    {
        _database = new StationDatabase(_folder["station.db"]);
        var open = Guid.NewGuid();
        _database.AddSheet(open, "Scan", DateTimeOffset.UtcNow, Guid.NewGuid(), Guid.NewGuid());

        Start();
        await AdvanceAsync(19);
        Assert.Equal(open, await ScanAsync());
        await AdvanceAsync(21);
        await ExpectClosedAsync(open);
    }

    [Fact]
    public async Task Sheet_that_could_not_be_saved_leaves_no_open_document()
    {
        Start();
        _intake.Tell(SheetExpected.Instance);
        _intake.Tell(new SheetScanned([], []));
        _intake.Tell(FeederClear.Instance);
        var id = (await _documents.ExpectMsgAsync<AddSheet>(cancellationToken: Ct)).DocumentId;
        _intake.Tell(new SheetNotStored(id, ""));

        Assert.Null((await SettledAsync()).Id);
    }
}
