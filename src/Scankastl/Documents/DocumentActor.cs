using System.Globalization;
using System.Threading.Channels;
using Akka.Actor;
using Akka.Reminders;
using Scankastl.Processing;
using Scankastl.Storage;

namespace Scankastl.Documents;

public sealed record DocumentServices(
    StationDatabase Database,
    FileStore Files,
    IPageProcessor Processor,
    ChannelWriter<Page> PageQueue,
    IRemovalSchedule Removals,
    TimeSpan? Retention,
    ILogger Logger);

/// <summary>
/// Continues unfinished work after a start. Must be sent only when the reminders are running: using the reminder client
/// any earlier breaks it until the next restart.
/// </summary>
public sealed record ResumeDocuments
{
    public static readonly ResumeDocuments Instance = new();
}

/// <summary>Creates the actor for each document on demand.</summary>
public sealed class DocumentsActor : ReceiveActor
{
    private readonly DocumentServices _services;

    public DocumentsActor(DocumentServices services)
    {
        _services = services;
        Receive<IDocumentMessage>(message => Child(message.DocumentId).Forward(message));
        Receive<ResumeDocuments>(_ =>
        {
            foreach (var document in services.Database.GetDocuments()) Child(document.Id).Tell(DocumentActor.Resume.Instance);
        });
        Receive<PageResult>(result => Child(result.Page.DocumentId).Forward(result));
        Receive<ReminderEnvelope>(reminder =>
        {
            if (reminder.Message is RemoveExpired expired) Child(expired.DocumentId).Forward(reminder);
        });
    }

    private IActorRef Child(Guid id)
    {
        var name = id.ToString("N");
        var child = Context.Child(name);
        return child.IsNobody() ? Context.ActorOf(Props.Create(() => new DocumentActor(id, _services)), name) : child;
    }
}

/// <summary>
/// Owns the life of one document. The database is the only state, so every step can be repeated after a crash.
/// </summary>
public sealed class DocumentActor : ReceiveActor, IWithTimers
{
    private static readonly TimeSpan RetryScheduling = TimeSpan.FromSeconds(5);

    private readonly Guid _id;
    private readonly DocumentServices _services;
    private readonly CancellationTokenSource _stopping = new();
    private readonly HashSet<Guid> _queued = [];
    private bool _unusablePage;
    private bool _creatingPdf;

    public DocumentActor(Guid id, DocumentServices services)
    {
        (_id, _services) = (id, services);

        Receive<Resume>(_ => OnResume());
        ReceiveAsync<AddSheet>(AddSheetAsync);
        Receive<CloseDocument>(_ =>
        {
            var now = Context.System.Scheduler.Now;
            var removeAt = now + services.Retention;
            if (!services.Database.CloseDocument(id, now, removeAt)) return;
            if (removeAt is { } at) Schedule(at);
            Publish();
            CreatePdfWhenComplete();
        });
        Receive<PageResult>(OnPage);
        Receive<PdfCreated>(_ => OnPdf(null));
        Receive<PdfFailed>(failed => OnPdf(failed.Reason));

        Receive<RenameDocument>(m => Answer(document => services.Database.RenameDocument(document.Id, m.Name)));
        Receive<RetryDocument>(_ => Answer(_ =>
        {
            if (!services.Database.RetryDocument(id)) return false;
            _unusablePage = false;
            QueuePendingPages();
            return true;
        }));
        Receive<DeleteDocument>(_ =>
        {
            if (Find() is null) Sender.Tell(DocumentAnswer.NotFound);
            else
            {
                Remove();
                Sender.Tell(DocumentAnswer.Done);
            }
        });
        Receive<ReminderEnvelope>(OnReminder);
        Receive<BackgroundFailed>(failed => services.Logger.LogWarning(failed.Reason, "Removal reminder of document {Document}", id));
        Receive<SchedulingFailed>(failed =>
        {
            services.Logger.LogWarning(failed.Reason, "Scheduling the removal of document {Document} again soon", id);
            Timers.StartSingleTimer(ScheduleAgain.Instance, ScheduleAgain.Instance, RetryScheduling);
        });
        Receive<ScheduleAgain>(_ =>
        {
            if (Find() is { RemoveAt: { } at }) Schedule(at);
        });
    }

    public ITimerScheduler Timers { get; set; } = null!;

    protected override void PostStop() => _stopping.Cancel();

    private Document? Find() => _services.Database.GetDocument(_id);

    private void OnResume()
    {
        if (Find() is not { } document) return;
        if (document.State == DocumentState.Deleting || IsExpired(document))
        {
            Remove();
            return;
        }

        // Covers a crash between saving the date and scheduling the reminder. Scheduling again replaces an existing one.
        if (document.RemoveAt is { } at) Schedule(at);
        if (document.State is DocumentState.Open or DocumentState.Processing) QueuePendingPages();
        CreatePdfWhenComplete();
    }

    private async Task AddSheetAsync(AddSheet sheet)
    {
        var sender = Sender;
        Guid front = Guid.NewGuid(), back = Guid.NewGuid();
        try
        {
            // The rows come last: files without a row are removed at the next start, rows without files would be broken.
            await _services.Files.WriteAsync(_services.Files.PagePath(_id, front, PageFile.Original), sheet.Front, _stopping.Token);
            await _services.Files.WriteAsync(_services.Files.PagePath(_id, back, PageFile.Original), sheet.Back, _stopping.Token);
            var now = Context.System.Scheduler.Now;
            var name = "Scan " + now.ToLocalTime().ToString("yyyy-MM-dd HH.mm", CultureInfo.InvariantCulture);
            _services.Database.AddSheet(_id, name, now, front, back);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _services.Logger.LogError(e, "Storing a sheet failed");
            sender.Tell(new SheetNotStored(_id, "The sheet could not be saved."));
            Context.System.EventStream.Publish(new SheetNotStored(_id, "The sheet could not be saved."));
            return;
        }
        QueuePendingPages();
        sender.Tell(new SheetStored(_id));
        Publish();
    }

    private void OnPage(PageResult result)
    {
        _queued.Remove(result.Page.Id);
        if (Find() is not { } document)
        {
            // Removed while the page was being processed, which may have written its files again.
            _services.Files.DeleteDocument(_id);
            Context.Stop(Self);
            return;
        }
        if (document.State == DocumentState.Deleting) return;
        if (result.State is { } state) _services.Database.SetPageState(result.Page.Id, state);
        else _unusablePage = true;
        Publish();
        CreatePdfWhenComplete();
    }

    private void QueuePendingPages()
    {
        foreach (var page in Find()?.Pages.Where(p => p.State == PageState.Pending) ?? [])
            if (_queued.Add(page.Id)) _services.PageQueue.TryWrite(page);
    }

    private void CreatePdfWhenComplete()
    {
        if (_creatingPdf || _queued.Count > 0 || Find() is not { State: DocumentState.Processing } document) return;
        if (_unusablePage || document.Pages.Any(p => p.State == PageState.Pending))
        {
            _services.Database.FailDocument(_id);
            Publish();
            return;
        }

        _creatingPdf = true;
        _services.Processor.CreatePdfAsync(_id, document.Pages, _stopping.Token)
            .PipeTo(Self, success: () => new PdfCreated(), failure: reason => new PdfFailed(reason));
    }

    private void OnPdf(Exception? failure)
    {
        _creatingPdf = false;
        if (Find() is not { } document)
        {
            _services.Files.DeleteDocument(_id);
            Context.Stop(Self);
            return;
        }
        if (failure is null)
            _services.Database.FinishDocument(_id, document.Pages.Any(p => p.State == PageState.Original));
        else
        {
            _services.Logger.LogError(failure, "Creating the PDF of document {Document} failed", _id);
            _services.Database.FailDocument(_id);
        }
        Publish();
    }

    private void OnReminder(ReminderEnvelope reminder)
    {
        // The database decides. An outdated or repeated reminder is confirmed without doing anything.
        if (Find() is { } document && IsExpired(document)) Remove();
        InBackground(_services.Removals.ConfirmAsync(reminder));
    }

    private void Remove()
    {
        _services.Database.MarkDeleting(_id);
        _services.Files.DeleteDocument(_id);
        _services.Database.DeleteDocument(_id);
        InBackground(_services.Removals.CancelAsync(_id));
        Context.System.EventStream.Publish(new DocumentRemoved(_id));
    }

    private void Answer(Func<Document, bool> change)
    {
        if (Find() is not { } document || document.State == DocumentState.Deleting)
        {
            Sender.Tell(DocumentAnswer.NotFound);
            return;
        }
        var changed = change(document);
        if (changed) Publish();
        Sender.Tell(changed ? DocumentAnswer.Done : DocumentAnswer.NotPossible);
    }

    private void Publish()
    {
        if (Find() is { } document) Context.System.EventStream.Publish(new DocumentChanged(document));
    }

    private static bool IsExpired(Document document) =>
        document is { RemoveAt: { } at } && at <= Context.System.Scheduler.Now + TimeSpan.FromMinutes(1);

    private void Schedule(DateTimeOffset at) => InBackground(_services.Removals.ScheduleAsync(_id, at), e => new SchedulingFailed(e));

    /// <summary>A failure is only logged. A leftover reminder does nothing, because the database decides.</summary>
    private void InBackground(Task work) => InBackground(work, e => new BackgroundFailed(e));

    private void InBackground(Task work, Func<Exception, object> onFailure)
    {
        _ = ReportAsync(Self);
        return;

        async Task ReportAsync(IActorRef self)
        {
            try
            {
                await work.ConfigureAwait(false);
            }
            catch (Exception e)
            {
                self.Tell(onFailure(e));
            }
        }
    }

    public sealed record Resume
    {
        public static readonly Resume Instance = new();
    }

    private sealed record PdfCreated;

    private sealed record PdfFailed(Exception Reason);

    private sealed record BackgroundFailed(Exception Reason);

    private sealed record SchedulingFailed(Exception Reason);

    private sealed record ScheduleAgain
    {
        public static readonly ScheduleAgain Instance = new();
    }
}
