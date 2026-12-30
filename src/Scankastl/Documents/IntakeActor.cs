using Akka.Actor;
using Scankastl.Storage;

namespace Scankastl.Documents;

/// <summary>A sheet is loaded and about to be scanned, or being scanned.</summary>
public sealed record SheetExpected
{
    public static readonly SheetExpected Instance = new();
}

/// <summary>A sheet failed and is still in the scanner.</summary>
public sealed record SheetStuck
{
    public static readonly SheetStuck Instance = new();
}

public sealed record FeederClear
{
    public static readonly FeederClear Instance = new();
}

public sealed record SheetScanned(byte[] Front, byte[] Back);

/// <summary>Closes the open document now, or after the sheet that is being scanned.</summary>
public sealed record FinishDocument
{
    public static readonly FinishDocument Instance = new();
}

public sealed record GetOpenDocument
{
    public static readonly GetOpenDocument Instance = new();
}

/// <summary>Answered with Done once every scanned sheet is stored.</summary>
public sealed record WaitUntilStored
{
    public static readonly WaitUntilStored Instance = new();
}

/// <summary>Published on the event stream whenever it changes.</summary>
/// <param name="ClosesAt">Null while the grouping time is suspended.</param>
public sealed record OpenDocument(Guid? Id, DateTimeOffset? ClosesAt);

/// <summary>Decides which sheets belong together. Owns the grouping time and the choice of the open document.</summary>
public sealed class IntakeActor : ReceiveActor, IWithTimers
{
    private readonly IActorRef _documents;
    private readonly TimeSpan _groupingTime;

    private Guid? _open;
    private DateTimeOffset? _closesAt;
    private object _feeder = FeederClear.Instance;
    private bool _finishAfterSheet;
    private int _storing;
    private OpenDocument? _published;
    private IActorRef? _waiting;

    public IntakeActor(StationDatabase database, IActorRef documents, TimeSpan groupingTime)
    {
        (_documents, _groupingTime) = (documents, groupingTime);

        // After a restart, the newest open document continues. More than one cannot happen, but must not stay open forever.
        var open = database.GetDocuments().Where(d => d.State == DocumentState.Open).Select(d => d.Id).ToList();
        _open = open.Count > 0 ? open[0] : null;
        foreach (var id in open.Skip(1)) _documents.Tell(new CloseDocument(id));

        Receive<SheetExpected>(OnFeeder);
        Receive<SheetStuck>(OnFeeder);
        Receive<FeederClear>(OnFeeder);
        Receive<SheetScanned>(sheet =>
        {
            _open ??= Guid.NewGuid();
            _storing++;
            _documents.Tell(new AddSheet(_open.Value, sheet.Front, sheet.Back));
            if (_finishAfterSheet) Close();
        });
        Receive<SheetStored>(_ =>
        {
            _storing--;
            RestartTime();
        });
        Receive<SheetNotStored>(failed =>
        {
            _storing--;
            // The sheet that was meant to start a document did not, so there is nothing open.
            if (failed.DocumentId == _open && database.GetDocument(failed.DocumentId) is null) Forget();
            else RestartTime();
        });
        Receive<FinishDocument>(_ =>
        {
            if (_feeder is SheetExpected) _finishAfterSheet = true;
            else Close();
        });
        Receive<GroupingTimeOver>(_ => Close());
        Receive<DocumentRemoved>(removed =>
        {
            if (removed.Id == _open) Forget();
        });
        Receive<WaitUntilStored>(_ => _waiting = Sender);
        Receive<GetOpenDocument>(_ => Sender.Tell(new OpenDocument(_open, _closesAt)));
    }

    public ITimerScheduler Timers { get; set; } = null!;

    protected override void PreStart()
    {
        Context.System.EventStream.Subscribe(Self, typeof(DocumentRemoved));
        RestartTime();
    }

    protected override bool AroundReceive(Receive receive, object message)
    {
        var handled = base.AroundReceive(receive, message);
        if (_waiting is not null && _storing == 0)
        {
            _waiting.Tell(Akka.Done.Instance);
            _waiting = null;
        }
        var state = new OpenDocument(_open, _closesAt);
        if (state != _published) Context.System.EventStream.Publish(_published = state);
        return handled;
    }

    private void OnFeeder(object state)
    {
        _feeder = state;
        // The sheet that "finish" was waiting for did not arrive.
        if (_finishAfterSheet && state is SheetStuck) Close();
        else RestartTime();
    }

    private void RestartTime()
    {
        Timers.Cancel(GroupingTimeOver.Instance);
        _closesAt = null;
        if (_open is null || _feeder is not FeederClear || _storing > 0) return;
        if (_finishAfterSheet)
        {
            Close();
            return;
        }
        _closesAt = Context.System.Scheduler.Now + _groupingTime;
        Timers.StartSingleTimer(GroupingTimeOver.Instance, GroupingTimeOver.Instance, _groupingTime);
    }

    private void Close()
    {
        if (_open is { } id) _documents.Tell(new CloseDocument(id));
        Forget();
    }

    private void Forget()
    {
        _open = null;
        _closesAt = null;
        _finishAfterSheet = false;
        Timers.Cancel(GroupingTimeOver.Instance);
    }

    private sealed record GroupingTimeOver
    {
        public static readonly GroupingTimeOver Instance = new();
    }
}
