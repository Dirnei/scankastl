using ScanStation.Storage;

namespace ScanStation.Tests;

public sealed class FileStoreTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();
    private readonly FileStore _files;

    public FileStoreTests() => _files = new FileStore(_folder["documents"]);

    public void Dispose() => _folder.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Document Document(params Guid[] pages)
    {
        var id = Guid.NewGuid();
        return new Document(id, "Scan", default, null, DocumentState.Open, false, false, null,
            pages.Select((page, i) => new Page(page, id, i + 1, true, PageState.Pending)).ToList());
    }

    [Fact]
    public async Task Replaces_a_file_and_leaves_no_temporary_file()
    {
        var path = _files.PdfPath(Guid.NewGuid());
        await _files.WriteAsync(path, new byte[] { 1, 2, 3 }, Ct);
        await _files.WriteAsync(path, new byte[] { 4 }, Ct);

        Assert.Equal([4], await File.ReadAllBytesAsync(path, Ct));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }

    [Fact]
    public async Task Interrupted_write_leaves_the_previous_file_untouched()
    {
        var path = _files.PdfPath(Guid.NewGuid());
        await _files.WriteAsync(path, new byte[] { 1 }, Ct);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => _files.WriteAsync(path, new byte[] { 2 }, new CancellationToken(canceled: true)));

        Assert.Equal([1], await File.ReadAllBytesAsync(path, Ct));
    }

    [Fact]
    public async Task Startup_removes_only_what_has_no_row()
    {
        var kept = Document(Guid.NewGuid());
        var keptPage = _files.PagePath(kept.Pages[0], PageFile.Original);
        var orphanPage = _files.PagePath(kept.Id, Guid.NewGuid(), PageFile.Original);
        var halfWritten = _files.PagePath(kept.Pages[0], PageFile.Processed) + ".tmp";
        var orphanDocument = _files.PagePath(Guid.NewGuid(), Guid.NewGuid(), PageFile.Original);
        var foreign = Path.Combine(_folder["documents"], "notes", "readme.txt");
        foreach (var path in new[] { keptPage, orphanPage, halfWritten, orphanDocument, foreign, _files.PdfPath(kept.Id) })
            await _files.WriteAsync(path, new byte[] { 1 }, Ct);

        _files.RemoveLeftovers([kept]);

        Assert.True(File.Exists(keptPage));
        Assert.True(File.Exists(_files.PdfPath(kept.Id)));
        Assert.True(File.Exists(foreign));
        Assert.False(File.Exists(orphanPage));
        Assert.False(File.Exists(halfWritten));
        Assert.False(Directory.Exists(Path.GetDirectoryName(Path.GetDirectoryName(orphanDocument))));
    }

    [Fact]
    public async Task Deleting_a_document_twice_is_fine()
    {
        var id = Guid.NewGuid();
        await _files.WriteAsync(_files.PdfPath(id), new byte[] { 1 }, Ct);

        _files.DeleteDocument(id);
        _files.DeleteDocument(id);

        Assert.False(File.Exists(_files.PdfPath(id)));
    }

    [Fact]
    public void Leftover_check_works_before_the_first_scan() => _files.RemoveLeftovers([]);
}
