using Microsoft.Data.Sqlite;
using ScanStation.Storage;

namespace ScanStation.Tests;

public sealed class StationDatabaseTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 30, 15, 0, 0, TimeSpan.FromHours(1));

    private readonly TemporaryFolder _folder = new();
    private readonly StationDatabase _database;

    public StationDatabaseTests() => _database = Reopen();

    public void Dispose() => _folder.Dispose();

    private StationDatabase Reopen() => new(_folder["station.db"]);

    private Guid AddDocument(int sheets = 1, DateTimeOffset? at = null)
    {
        var id = Guid.NewGuid();
        for (var i = 0; i < sheets; i++) _database.AddSheet(id, "Scan", at ?? Now, Guid.NewGuid(), Guid.NewGuid());
        return id;
    }

    [Fact]
    public void Sheets_keep_their_order_with_the_front_first()
    {
        var id = AddDocument(sheets: 3);

        var document = Reopen().GetDocument(id)!;

        Assert.Equal([(1, true), (1, false), (2, true), (2, false), (3, true), (3, false)],
            document.Pages.Select(p => (p.Sheet, p.Front)));
        Assert.Equal(("Scan", DocumentState.Open, Now), (document.Name, document.State, document.CreatedAt));
    }

    [Fact]
    public void A_sheet_is_added_completely_or_not_at_all()
    {
        var id = AddDocument();
        var used = _database.GetDocument(id)!.Pages[0].Id;

        // The second side fails, because its id exists already.
        Assert.Throws<SqliteException>(() => _database.AddSheet(id, "", Now, Guid.NewGuid(), used));
        Assert.Throws<SqliteException>(() => _database.AddSheet(Guid.NewGuid(), "New", Now, Guid.NewGuid(), used));

        Assert.Equal(2, Assert.Single(_database.GetDocuments()).Pages.Count);
    }

    [Fact]
    public void Closed_document_accepts_no_sheets()
    {
        var id = AddDocument();
        Assert.True(_database.CloseDocument(id, Now, Now.AddDays(30)));

        Assert.Throws<InvalidOperationException>(() => _database.AddSheet(id, "", Now, Guid.NewGuid(), Guid.NewGuid()));
        Assert.False(_database.CloseDocument(id, Now.AddDays(1), null));

        var document = _database.GetDocument(id)!;
        Assert.Equal((DocumentState.Processing, Now, Now.AddDays(30)), (document.State, document.ClosedAt, document.RemoveAt));
    }

    [Fact]
    public void Documents_are_listed_newest_first()
    {
        var old = AddDocument(at: Now.AddDays(-1));
        var recent = AddDocument();

        Assert.Equal([recent, old], _database.GetDocuments().Select(d => d.Id));
    }

    [Fact]
    public void Retry_processes_every_page_again()
    {
        var id = AddDocument();
        _database.CloseDocument(id, Now, null);
        _database.SetPageState(_database.GetDocument(id)!.Pages[0].Id, PageState.Blank);
        Assert.False(_database.RetryDocument(id));

        _database.FailDocument(id);
        Assert.True(_database.RetryDocument(id));

        var document = _database.GetDocument(id)!;
        Assert.Equal(DocumentState.Processing, document.State);
        Assert.All(document.Pages, p => Assert.Equal(PageState.Pending, p.State));
    }

    [Fact]
    public void Document_being_deleted_cannot_come_back()
    {
        var id = AddDocument();
        _database.CloseDocument(id, Now, Now);
        _database.MarkDeleting(id);

        Assert.False(_database.FinishDocument(id, false));
        Assert.False(_database.RenameDocument(id, "Neu"));
        Assert.False(_database.SetKeep(id, true, null));
        Assert.Equal(DocumentState.Deleting, _database.GetDocument(id)!.State);
    }

    [Fact]
    public void Deleting_removes_the_pages_too()
    {
        var id = AddDocument();
        var page = _database.GetDocument(id)!.Pages[0].Id;

        Assert.True(_database.DeleteDocument(id));

        Assert.Null(_database.GetDocument(id));
        Assert.False(_database.SetPageState(page, PageState.Processed));
    }

    [Fact]
    public void Name_keep_and_settings_survive_a_restart()
    {
        var id = AddDocument();
        _database.RenameDocument(id, "Vertrag 1/2 'März'");
        _database.SetKeep(id, true, null);
        _database.SetSetting("paused", "false");
        _database.SetSetting("paused", "true");

        var reopened = Reopen();

        var document = reopened.GetDocument(id)!;
        Assert.Equal(("Vertrag 1/2 'März'", true), (document.Name, document.Keep));
        Assert.Equal("true", reopened.GetSetting("paused"));
        Assert.Null(reopened.GetSetting("unknown"));
    }
}
