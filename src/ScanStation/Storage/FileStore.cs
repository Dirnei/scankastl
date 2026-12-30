namespace ScanStation.Storage;

public enum PageFile
{
    Original,
    Processed,
    Preview
}

/// <summary>Files of all documents. Names come from ids only, never from anything a person entered.</summary>
public sealed class FileStore(string root)
{
    private const string TemporaryExtension = ".tmp";
    private readonly string _root = Path.GetFullPath(root);

    public string PagePath(Page page, PageFile kind) => PagePath(page.DocumentId, page.Id, kind);

    public string PagePath(Guid documentId, Guid pageId, PageFile kind) =>
        Path.Combine(DocumentPath(documentId), kind.ToString().ToLowerInvariant(), $"{pageId:D}.jpg");

    public string PdfPath(Guid documentId) => Path.Combine(DocumentPath(documentId), "document.pdf");

    /// <summary>Writes a file so that after a crash it is either complete or not there.</summary>
    public async Task WriteAsync(string path, ReadOnlyMemory<byte> content, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = path + TemporaryExtension;
        await using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            await file.WriteAsync(content, ct);
            file.Flush(flushToDisk: true);
        }
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>Removes all files of a document. Files that are already gone are fine.</summary>
    public void DeleteDocument(Guid documentId)
    {
        try
        {
            Directory.Delete(DocumentPath(documentId), recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // Already removed.
        }
    }

    /// <summary>
    /// Removes what an interrupted write left behind: temporary files, and pages or documents without a database row.
    /// Must run before scanning starts. Anything the station did not name itself is left alone.
    /// </summary>
    public void RemoveLeftovers(IEnumerable<Document> documents)
    {
        if (!Directory.Exists(_root)) return;
        var known = documents.ToDictionary(d => d.Id, d => d.Pages.Select(p => p.Id).ToHashSet());
        foreach (var directory in Directory.GetDirectories(_root))
        {
            if (!Guid.TryParseExact(Path.GetFileName(directory), "D", out var documentId)) continue;
            if (!known.TryGetValue(documentId, out var pages))
            {
                Directory.Delete(directory, recursive: true);
                continue;
            }
            foreach (var file in Directory.GetFiles(directory, "*", SearchOption.AllDirectories))
            {
                var orphan = Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "D", out var pageId) && !pages.Contains(pageId);
                if (orphan || Path.GetExtension(file) == TemporaryExtension) File.Delete(file);
            }
        }
    }

    public long FreeBytes() => new DriveInfo(_root).AvailableFreeSpace;

    private string DocumentPath(Guid documentId) => Path.Combine(_root, documentId.ToString("D"));
}
