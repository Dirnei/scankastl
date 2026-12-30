using System.Diagnostics;
using ImageMagick;
using Scankastl.Processing;
using Scankastl.Simulator;
using Scankastl.Storage;

namespace Scankastl.Tests;

/// <summary>
/// Uses the real Tesseract, qpdf and pdftotext. Skipped where they are missing, unless REQUIRE_PDF_TOOLS is set,
/// which build containers do.
/// </summary>
public sealed class PageProcessorTests : IDisposable
{
    private readonly TemporaryFolder _folder = new();
    private readonly FileStore _files;
    private readonly PageProcessor _processor;
    private readonly Guid _document = Guid.NewGuid();

    public PageProcessorTests()
    {
        Assert.SkipUnless(ToolsInstalled() || Environment.GetEnvironmentVariable("REQUIRE_PDF_TOOLS") is not null,
            "Tesseract, qpdf or pdftotext is not installed.");
        _files = new FileStore(_folder.Path);
        _processor = new PageProcessor(_files, "deu+eng");
    }

    public void Dispose() => _folder.Dispose();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static bool ToolsInstalled() => new[] { "tesseract", "qpdf", "pdftotext" }.All(tool =>
        Environment.GetEnvironmentVariable("PATH")!.Split(Path.PathSeparator)
            .Any(folder => File.Exists(Path.Combine(folder, tool)) || File.Exists(Path.Combine(folder, tool + ".exe"))));

    private async Task<Page> AddPageAsync(int sheet, byte[] scan)
    {
        var page = new Page(Guid.NewGuid(), _document, sheet, true, PageState.Pending);
        await _files.WriteAsync(_files.PagePath(page, PageFile.Original), scan, Ct);
        return page;
    }

    private static async Task<string> TextOfAsync(string pdf, int page)
    {
        var start = new ProcessStartInfo("pdftotext", ["-f", $"{page}", "-l", $"{page}", pdf, "-"]) { RedirectStandardOutput = true };
        using var process = Process.Start(start)!;
        var text = await process.StandardOutput.ReadToEndAsync(Ct);
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)); // Line breaks do not matter.
    }

    [Fact]
    public async Task Creates_a_searchable_pdf_in_page_order()
    {
        var letter = await AddPageAsync(1, SamplePage.Create("Sehr geehrte Damen und Herren,", "hiermit bestätigen wir den Eingang Ihrer Kündigung."));
        var second = await AddPageAsync(2, SamplePage.Create("Mit freundlichen Grüßen", "Erika Mustermann"));

        await _processor.ProcessAsync(second, Ct);
        await _processor.ProcessAsync(letter, Ct);
        await _processor.CreatePdfAsync(_document, [letter, second], Ct);

        var pdf = _files.PdfPath(_document);
        Assert.Contains("bestätigen wir den Eingang Ihrer Kündigung", await TextOfAsync(pdf, 1));
        Assert.Contains("Grüßen", await TextOfAsync(pdf, 2)); // The order of words within so little text may vary.
        Assert.DoesNotContain(Directory.GetFiles(_folder.Path, "*", SearchOption.AllDirectories), f => f.Contains(".tmp"));
        using var preview = new MagickImage(_files.PagePath(letter, PageFile.Preview));
        Assert.Equal(1000u, preview.Width);
    }

    [Fact]
    public async Task Empty_side_becomes_a_page_too()
    {
        var blank = await AddPageAsync(1, SamplePage.Create());

        await _processor.ProcessAsync(blank, Ct);
        await _processor.CreatePdfAsync(_document, [blank], Ct);

        Assert.True(File.Exists(_files.PdfPath(_document)));
    }

    [Fact]
    public async Task Original_image_can_be_mixed_with_processed_pages()
    {
        var good = await AddPageAsync(1, SamplePage.Create("Erste Seite"));
        var original = await AddPageAsync(2, SamplePage.Create("Zweite Seite"));
        await _processor.ProcessAsync(good, Ct);
        await _processor.UseOriginalAsync(original, Ct);

        await _processor.CreatePdfAsync(_document, [good, original], Ct);

        Assert.Contains("Erste Seite", await TextOfAsync(_files.PdfPath(_document), 1));
        Assert.DoesNotContain("Zweite", await TextOfAsync(_files.PdfPath(_document), 2)); // An image without a text layer.
    }

    [Fact]
    public async Task Unknown_language_is_an_error_that_names_the_tool()
    {
        var page = await AddPageAsync(1, SamplePage.Create("Text"));
        var error = await Assert.ThrowsAsync<ToolException>(() => new PageProcessor(_files, "xyz").ProcessAsync(page, Ct));
        Assert.Contains("tesseract", error.Message);
    }
}
