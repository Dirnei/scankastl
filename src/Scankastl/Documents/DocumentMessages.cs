using Scankastl.Storage;

namespace Scankastl.Documents;

/// <summary>A message for one document. The parent actor routes it by id.</summary>
public interface IDocumentMessage
{
    Guid DocumentId { get; }
}

/// <summary>Answered with <see cref="SheetStored"/> or <see cref="SheetNotStored"/>.</summary>
public sealed record AddSheet(Guid DocumentId, byte[] Front, byte[] Back) : IDocumentMessage;

public sealed record SheetStored(Guid DocumentId);

public sealed record SheetNotStored(Guid DocumentId, string Reason);

public sealed record CloseDocument(Guid DocumentId) : IDocumentMessage;

// The following are requests from people, answered with a DocumentAnswer.
public sealed record RenameDocument(Guid DocumentId, string Name) : IDocumentMessage;

public sealed record RetryDocument(Guid DocumentId) : IDocumentMessage;

public sealed record DeleteDocument(Guid DocumentId) : IDocumentMessage;

public enum DocumentAnswer
{
    Done,
    NotFound,
    /// <summary>The document's state does not allow this.</summary>
    NotPossible
}

/// <summary>Payload of the reminder that removes an expired document.</summary>
public sealed record RemoveExpired(Guid DocumentId);

/// <summary>Published on the event stream after every change.</summary>
public sealed record DocumentChanged(Document Document);

public sealed record DocumentRemoved(Guid Id);
