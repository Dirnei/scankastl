namespace ScanStation.Storage;

public enum DocumentState
{
    /// <summary>Sheets can still be added.</summary>
    Open,
    Processing,
    Ready,
    Failed,
    /// <summary>Removal has started and must be finished.</summary>
    Deleting
}

public enum PageState
{
    Pending,
    Processed,
    /// <summary>Judged blank and left out of the PDF.</summary>
    Blank,
    /// <summary>Processing failed, so the PDF contains the original image.</summary>
    Original
}

public sealed record Document(
    Guid Id,
    string Name,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ClosedAt,
    DocumentState State,
    bool PartlyProcessed,
    bool Keep,
    DateTimeOffset? RemoveAt,
    IReadOnlyList<Page> Pages);

/// <param name="Sheet">Position of the sheet in the document, starting at 1.</param>
public sealed record Page(Guid Id, Guid DocumentId, int Sheet, bool Front, PageState State);
