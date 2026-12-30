using System.Threading.Channels;
using Akka.Actor;
using Akka.Configuration;
using Akka.Hosting;
using Akka.Reminders;
using Akka.TestKit;
using Microsoft.Extensions.Logging.Abstractions;
using Scankastl.Documents;
using Scankastl.Processing;
using Scankastl.Storage;

namespace Scankastl.Tests;

/// <summary>One document with a real database and files, but without real image processing. Time is virtual.</summary>
public sealed class DocumentActorTests : Akka.Hosting.TestKit.TestKit
{
    private readonly TemporaryFolder _folder = new();
    private readonly FakeProcessor _processor = new();
    private readonly FakeSchedule _schedule = new();
    private readonly Guid _id = Guid.NewGuid();
    private Channel<Page> _pages = null!;
    private StationDatabase _database = null!;
    private FileStore _files = null!;
    private IActorRef _documents = null!;

    protected override Config Config => "akka.scheduler.implementation = \"Akka.TestKit.TestScheduler, Akka.TestKit\"";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private TestScheduler Time => (TestScheduler)Sys.Scheduler;
    private Document Document => _database.GetDocument(_id)!;
    private string Folder => Path.GetDirectoryName(_files.PdfPath(_id))!;

    protected override void ConfigureAkka(AkkaConfigurationBuilder builder, IServiceProvider provider)
    {
    }

    protected override async Task AfterAllAsync()
    {
        await base.AfterAllAsync();
        _folder.Dispose();
    }

    private void Start(int? retentionDays = 30)
    {
        _pages = Channel.CreateUnbounded<Page>();
        _database = new StationDatabase(_folder["station.db"]);
        _files = new FileStore(_folder["documents"]);
        var services = new DocumentServices(_database, _files, _processor, _pages.Writer, _schedule,
            retentionDays is { } days ? TimeSpan.FromDays(days) : null, NullLogger.Instance);
        _documents = Sys.ActorOf(Props.Create(() => new DocumentsActor(services)));
        _documents.Tell(ResumeDocuments.Instance);
    }

    private async Task RestartAsync(int? retentionDays = 30)
    {
        await _documents.GracefulStop(TimeSpan.FromSeconds(3));
        Start(retentionDays);
    }

    private async Task AddSheetsAsync(int count)
    {
        for (var i = 0; i < count; i++)
            await _documents.Ask<SheetStored>(new AddSheet(_id, [1], [2]), TimeSpan.FromSeconds(3), Ct);
    }

    /// <summary>Plays the page stream for the next pages in the queue.</summary>
    private async Task ProcessAsync(int count, PageState? state = PageState.Processed)
    {
        for (var i = 0; i < count; i++)
        {
            var page = await _pages.Reader.ReadAsync(Ct).AsTask().WaitAsync(TimeSpan.FromSeconds(3), Ct);
            _documents.Tell(new PageResult(page, state, null));
        }
    }

    private Task ExpectStateAsync(DocumentState state) => AwaitAssertAsync(() => Assert.Equal(state, Document.State),
        TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(10), Ct);

    private Task<DocumentAnswer> AskAsync(IDocumentMessage message) => _documents.Ask<DocumentAnswer>(message, TimeSpan.FromSeconds(3), Ct);

    private async Task CreateReadyDocumentAsync()
    {
        await AddSheetsAsync(1);
        _documents.Tell(new CloseDocument(_id));
        await ProcessAsync(2);
        await ExpectStateAsync(DocumentState.Ready);
    }

    private void DeliverReminder() => _documents.Tell(new ReminderEnvelope<RemoveExpired>(
        new ReminderEntity("documents", _id.ToString()), new ReminderKey("remove"), Time.Now, default, new RemoveExpired(_id)));

    [Fact]
    public async Task Pages_are_joined_in_scan_order_with_both_sides_of_every_sheet()
    {
        Start();
        await AddSheetsAsync(3);
        Assert.StartsWith("Scan 20", Document.Name);
        _documents.Tell(new CloseDocument(_id));
        await ProcessAsync(6);
        await ExpectStateAsync(DocumentState.Ready);

        Assert.Equal([(1, true), (1, false), (2, true), (2, false), (3, true), (3, false)], _processor.Pdfs.Single().Select(p => (p.Sheet, p.Front)));
        Assert.False(Document.PartlyProcessed);
    }

    [Fact]
    public async Task Page_with_only_the_original_marks_the_document()
    {
        Start();
        await AddSheetsAsync(1);
        _documents.Tell(new CloseDocument(_id));
        await ProcessAsync(1);
        await ProcessAsync(1, PageState.Original);
        await ExpectStateAsync(DocumentState.Ready);
        Assert.True(Document.PartlyProcessed);
    }

    [Fact]
    public async Task Failed_document_can_be_retried_from_its_images()
    {
        _processor.PdfFails = true;
        Start();
        await AddSheetsAsync(1);
        _documents.Tell(new CloseDocument(_id));
        await ProcessAsync(2);
        await ExpectStateAsync(DocumentState.Failed);
        Assert.Equal(2, Directory.GetFiles(Folder, "*.jpg", SearchOption.AllDirectories).Length);

        _processor.PdfFails = false;
        Assert.Equal(DocumentAnswer.Done, await AskAsync(new RetryDocument(_id)));
        await ProcessAsync(2);
        await ExpectStateAsync(DocumentState.Ready);
        Assert.Equal(DocumentAnswer.NotPossible, await AskAsync(new RetryDocument(_id)));
    }

    [Fact]
    public async Task Unusable_page_fails_the_document()
    {
        Start();
        await AddSheetsAsync(1);
        await ProcessAsync(1, state: null);
        await ProcessAsync(1);
        _documents.Tell(new CloseDocument(_id));
        await ExpectStateAsync(DocumentState.Failed);
    }

    [Fact]
    public async Task Restart_continues_with_the_unfinished_pages_only()
    {
        Start();
        await AddSheetsAsync(3);
        _documents.Tell(new CloseDocument(_id));
        await ProcessAsync(2);
        await AwaitAssertAsync(() => Assert.Equal(2, Document.Pages.Count(p => p.State == PageState.Processed)), cancellationToken: Ct);

        await RestartAsync();
        await ProcessAsync(4);

        await ExpectStateAsync(DocumentState.Ready);
        Assert.Equal(6, _processor.Pdfs.Single().Select(p => p.Id).Distinct().Count());
        Assert.False(_pages.Reader.TryRead(out _));
    }

    [Fact]
    public async Task Restart_after_the_last_page_still_creates_the_pdf()
    {
        Start();
        await AddSheetsAsync(1);
        await ProcessAsync(2);
        await AwaitAssertAsync(() => Assert.DoesNotContain(Document.Pages, p => p.State == PageState.Pending), cancellationToken: Ct);
        _database.CloseDocument(_id, Time.Now, null); // Stopped right after closing.

        await RestartAsync();

        await ExpectStateAsync(DocumentState.Ready);
    }

    [Fact]
    public async Task Expired_document_is_removed_with_its_files()
    {
        Start();
        await CreateReadyDocumentAsync();
        Assert.Equal(Document.ClosedAt!.Value.AddDays(30), _schedule.Dates[_id], TimeSpan.FromSeconds(1));

        Time.Advance(TimeSpan.FromDays(30));
        DeliverReminder();
        await AwaitConditionAsync(() => Task.FromResult(_schedule.Confirmed == 1), cancellationToken: Ct);

        Assert.Null(_database.GetDocument(_id));
        Assert.False(Directory.Exists(Folder));

        DeliverReminder(); // A repeated reminder is only confirmed.
        await AwaitConditionAsync(() => Task.FromResult(_schedule.Confirmed == 2), cancellationToken: Ct);
    }

    [Fact]
    public async Task Failed_document_expires_too()
    {
        _processor.PdfFails = true;
        Start();
        await AddSheetsAsync(1);
        _documents.Tell(new CloseDocument(_id));
        await ProcessAsync(2);
        await ExpectStateAsync(DocumentState.Failed);

        Time.Advance(TimeSpan.FromDays(30));
        DeliverReminder();
        await AwaitConditionAsync(() => Task.FromResult(_database.GetDocument(_id) is null), cancellationToken: Ct);
    }

    [Fact]
    public async Task Reminder_before_the_date_does_not_remove_the_document()
    {
        Start();
        await CreateReadyDocumentAsync();

        Time.Advance(TimeSpan.FromDays(29));
        DeliverReminder();
        await AwaitConditionAsync(() => Task.FromResult(_schedule.Confirmed == 1), cancellationToken: Ct);

        Assert.Equal(DocumentState.Ready, Document.State);
    }

    [Fact]
    public async Task Changed_period_applies_to_new_documents_only()
    {
        Start(retentionDays: 30);
        await CreateReadyDocumentAsync();
        var date = Document.RemoveAt;
        _schedule.Dates.Clear(); // As if the station stopped before the reminder was scheduled.

        await RestartAsync(retentionDays: 7);

        await AwaitAssertAsync(() => Assert.Equal(date, _schedule.Dates.GetValueOrDefault(_id)), cancellationToken: Ct);
        Assert.Equal(date, Document.RemoveAt);
    }

    [Fact]
    public async Task Without_automatic_removal_there_is_no_date()
    {
        Start(retentionDays: null);
        await CreateReadyDocumentAsync();
        Assert.Null(Document.RemoveAt);
        Assert.Empty(_schedule.Dates);
    }

    [Fact]
    public async Task Interrupted_removal_is_finished_at_the_next_start()
    {
        Start();
        await CreateReadyDocumentAsync();
        _database.MarkDeleting(_id);
        File.Delete(_files.PagePath(Document.Pages[0], PageFile.Original));

        await RestartAsync();

        await AwaitConditionAsync(() => Task.FromResult(_database.GetDocument(_id) is null), cancellationToken: Ct);
        Assert.False(Directory.Exists(Folder));
    }

    [Fact]
    public async Task Deleting_during_processing_leaves_no_files_behind()
    {
        Start();
        await AddSheetsAsync(1);
        var page = await _pages.Reader.ReadAsync(Ct);
        Assert.Equal(DocumentAnswer.Done, await AskAsync(new DeleteDocument(_id)));

        await _files.WriteAsync(_files.PagePath(page, PageFile.Processed), new byte[] { 1 }, Ct); // The processor was not done yet.
        _documents.Tell(new PageResult(page, PageState.Processed, null));

        await AwaitConditionAsync(() => Task.FromResult(!Directory.Exists(Folder)), cancellationToken: Ct);
        Assert.Equal(DocumentAnswer.NotFound, await AskAsync(new RenameDocument(_id, "Neu")));
    }

    private sealed class FakeProcessor : IPageProcessor
    {
        public List<IReadOnlyList<Page>> Pdfs { get; } = [];
        public bool PdfFails { get; set; }

        public Task ProcessAsync(Page page, CancellationToken ct) => throw new NotSupportedException();
        public Task UseOriginalAsync(Page page, CancellationToken ct) => throw new NotSupportedException();

        public Task CreatePdfAsync(Guid documentId, IReadOnlyList<Page> pages, CancellationToken ct)
        {
            if (PdfFails) return Task.FromException(new ToolException("qpdf failed"));
            Pdfs.Add(pages);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeSchedule : IRemovalSchedule
    {
        private int _confirmed;

        public System.Collections.Concurrent.ConcurrentDictionary<Guid, DateTimeOffset> Dates { get; } = [];
        public int Confirmed => _confirmed;

        public Task ScheduleAsync(Guid documentId, DateTimeOffset at)
        {
            Dates[documentId] = at;
            return Task.CompletedTask;
        }

        public Task CancelAsync(Guid documentId)
        {
            Dates.TryRemove(documentId, out _);
            return Task.CompletedTask;
        }

        public Task ConfirmAsync(ReminderEnvelope reminder)
        {
            Interlocked.Increment(ref _confirmed);
            return Task.CompletedTask;
        }
    }
}
