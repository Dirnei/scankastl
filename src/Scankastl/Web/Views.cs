using Scankastl.Documents;
using Scankastl.Scanning;
using Scankastl.Storage;

namespace Scankastl.Web;

public sealed record StationView(string Mode, bool Paused, string Problem, string? Detail)
{
    public static StationView From(StationStatus s) => new(s.Mode.ToString(), s.Paused, s.Problem.ToString(), s.Detail);
}

/// <param name="Pages">Ids of the pages in order. Pages without a preview yet are missing.</param>
public sealed record DocumentView(Guid Id, string Name, DateTimeOffset CreatedAt, string State, bool PartlyProcessed,
    DateTimeOffset? RemoveAt, int Sheets, IReadOnlyList<Guid> Pages)
{
    public static DocumentView From(Document d) => new(d.Id, d.Name, d.CreatedAt, d.State.ToString(), d.PartlyProcessed,
        d.RemoveAt, d.Pages.Count / 2, d.Pages.Where(p => p.State != PageState.Pending).Select(p => p.Id).ToList());
}

/// <param name="Now">The station's clock, because the one of a phone may be wrong.</param>
/// <param name="GroupingSeconds">How long the open document waits for another sheet.</param>
public sealed record StateView(StationView Station, OpenDocument Open, IReadOnlyList<DocumentView> Documents, DateTimeOffset Now,
    double GroupingSeconds);

public sealed record RenameRequest(string? Name);

public sealed record PauseRequest(bool Paused);

public sealed record ErrorView(string Error);
